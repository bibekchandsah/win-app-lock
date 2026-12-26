using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace AppLock.Services.Activity;

/// <summary>One saved screenshot on disk.</summary>
public sealed record ActivityScreenshot(string FileName, string FullPath, DateTime CapturedLocal);

/// <summary>
/// All file access for the activity log (log.md section 7). Files live under
/// %LOCALAPPDATA%\AppLock\Logs: activity\yyyy-MM-dd.jsonl (raw entries),
/// activity\yyyy_MM_dd.txt (one readable log for all categories, rolled to a new file
/// when it reaches 10 MB and renamed to yyyy_MM_dd-yyyy_MM_dd.txt on roll) and
/// screenshots\yyyy_MM_dd-yyyy_MM_dd\name.png (one folder per week). A single writer gate
/// keeps concurrent appends safe, and every delete checks that the target stays inside
/// the log folder.
/// </summary>
public sealed class ActivityLogStore
{
    private const int MaxRecent = 2000;
    private const long MaxReadableFileBytes = 10L * 1024 * 1024;
    private const string ReadableDateFormat = "yyyy_MM_dd";

    public string RootDirectory { get; }
    public string ActivityDirectory => Path.Combine(RootDirectory, "activity");
    public string ScreenshotsDirectory => Path.Combine(RootDirectory, "screenshots");
    public string ExportDirectory => Path.Combine(RootDirectory, "export");

    // Old folder from earlier builds that kept typed text apart. It is only cleaned up now.
    private string LegacyTypedTextDirectory => Path.Combine(RootDirectory, "typed-text");

    private string _readableHeaderPath = string.Empty;
    private string _readableHeaderSignature = string.Empty;
    // Char index just after the header of the top window block in the readable file.
    private int _readableTopHeaderLength;

    private readonly SemaphoreSlim _writeGate = new(1, 1);
    private readonly object _recentLock = new();
    private readonly List<ActivityLogEntry> _recent = new();

    /// <summary>The folder used when no custom folder is set: %LOCALAPPDATA%\AppLock\Logs.</summary>
    public static string DefaultRootDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AppLock", "Logs");

    /// <summary>
    /// Accepts only an absolute folder path that is not a drive root and not inside the Windows
    /// folder. This keeps the retention cleanup inside a folder the user really chose.
    /// </summary>
    public static bool TryNormalizeRoot(string? path, out string fullPath)
    {
        fullPath = string.Empty;
        if (string.IsNullOrWhiteSpace(path)) return false;

        try
        {
            string trimmedInput = path.Trim();
            if (!Path.IsPathFullyQualified(trimmedInput)) return false;

            string full = Path.GetFullPath(trimmedInput);
            string? root = Path.GetPathRoot(full);
            if (string.IsNullOrEmpty(root)) return false;

            string trimmed = full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string trimmedRoot = root!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (trimmed.Length == 0 || trimmed.Equals(trimmedRoot, StringComparison.OrdinalIgnoreCase)) return false;

            string windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!string.IsNullOrEmpty(windows) &&
                (full.Equals(windows, StringComparison.OrdinalIgnoreCase) ||
                 full.StartsWith(windows + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            fullPath = full;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public ActivityLogStore(string? rootOverride = null)
    {
        RootDirectory = rootOverride ?? DefaultRootDirectory;
    }

    private static string DayKey(DateTimeOffset timestampUtc)
        => timestampUtc.ToLocalTime().ToString("yyyy-MM-dd");

    private string DayFilePath(DateTimeOffset timestampUtc)
        => Path.Combine(ActivityDirectory, DayKey(timestampUtc) + ".jsonl");

    private static string Serialize(ActivityLogEntry entry) => JsonSerializer.Serialize(entry, ActivityLogJson.Options);

    /// <summary>True only when the path is inside the configured log folder.</summary>
    private bool IsInsideRoot(string fullPath)
    {
        string root = Path.GetFullPath(RootDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string target = Path.GetFullPath(fullPath);
        return target.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ recent cache

    public async Task LoadRecentAsync()
    {
        var entries = new List<ActivityLogEntry>();

        try
        {
            if (Directory.Exists(ActivityDirectory))
            {
                foreach (string file in Directory.EnumerateFiles(ActivityDirectory, "*.jsonl")
                             .OrderByDescending(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    entries.AddRange(await ReadFileAsync(file).ConfigureAwait(false));
                    if (entries.Count >= MaxRecent) break;
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ActivityLog] load failed: {ex.Message}");
        }

        entries.Sort((a, b) => b.TimestampUtc.CompareTo(a.TimestampUtc));

        lock (_recentLock)
        {
            _recent.Clear();
            _recent.AddRange(entries.Take(MaxRecent));
        }
    }

    private static async Task<List<ActivityLogEntry>> ReadFileAsync(string file)
    {
        var list = new List<ActivityLogEntry>();
        string[] lines;

        try
        {
            lines = await File.ReadAllLinesAsync(file, Encoding.UTF8).ConfigureAwait(false);
        }
        catch
        {
            return list;
        }

        foreach (string line in lines)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var entry = JsonSerializer.Deserialize<ActivityLogEntry>(line, ActivityLogJson.Options);
                // A broken or half-written final line is skipped; the file keeps working.
                if (entry is not null && entry.TimestampUtc != default) list.Add(entry);
            }
            catch
            {
                // Skip corrupt line.
            }
        }

        return list;
    }

    public IReadOnlyList<ActivityLogEntry> GetRecent()
    {
        lock (_recentLock) return _recent.ToList();
    }

    private void AddRecent(ActivityLogEntry entry)
    {
        lock (_recentLock)
        {
            _recent.Insert(0, entry);
            if (_recent.Count > MaxRecent) _recent.RemoveRange(MaxRecent, _recent.Count - MaxRecent);
        }
    }

    // ------------------------------------------------------------------ writing

    public async Task AppendAsync(ActivityLogEntry entry)
    {
        if (!ActivityKeyAllowList.IsValid(entry)) return;

        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            Directory.CreateDirectory(ActivityDirectory);
            string path = DayFilePath(entry.TimestampUtc);
            string line = Serialize(entry) + "\n";
            await File.AppendAllTextAsync(path, line, Encoding.UTF8).ConfigureAwait(false);
            AppendReadableLocked(entry, entry.TimestampUtc);
            AddRecent(entry);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ActivityLog] write failed: {ex.Message}");
        }
        finally
        {
            _writeGate.Release();
        }
    }

    /// <summary>Synchronous append for application shutdown, when async work may not finish in time.</summary>
    public void AppendSync(ActivityLogEntry entry)
    {
        if (!ActivityKeyAllowList.IsValid(entry)) return;

        _writeGate.Wait();
        try
        {
            Directory.CreateDirectory(ActivityDirectory);
            string path = DayFilePath(entry.TimestampUtc);
            File.AppendAllText(path, Serialize(entry) + "\n", Encoding.UTF8);
            AppendReadableLocked(entry, entry.TimestampUtc);
            AddRecent(entry);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ActivityLog] sync write failed: {ex.Message}");
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static string ReadableDateKey(DateTimeOffset timestampUtc)
        => timestampUtc.ToLocalTime().ToString(ReadableDateFormat, CultureInfo.InvariantCulture);

    private static bool TryParseReadableDate(string text, out DateTime day)
        => DateTime.TryParseExact(text, ReadableDateFormat, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out day);

    // The readable file that is still open, named yyyy_MM_dd.txt. There is at most one.
    private string? FindActiveReadableFile()
    {
        try
        {
            if (!Directory.Exists(ActivityDirectory)) return null;

            string? best = null;
            DateTime bestDay = DateTime.MinValue;
            foreach (string file in Directory.EnumerateFiles(ActivityDirectory, "*.txt"))
            {
                string name = Path.GetFileNameWithoutExtension(file);
                if (!TryParseReadableDate(name, out DateTime day)) continue;
                if (best is null || day >= bestDay)
                {
                    best = file;
                    bestDay = day;
                }
            }
            return best;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// The readable log file in use: activity\yyyy_MM_dd.txt, named after the day the file
    /// started. Active window changes, special keys, shortcuts, typed text, screenshots and
    /// session rows all go in this one file until it reaches 10 MB.
    /// </summary>
    public string ReadableLogFilePath(DateTimeOffset timestampUtc)
        => FindActiveReadableFile() ?? Path.Combine(ActivityDirectory, ReadableDateKey(timestampUtc) + ".txt");

    // Caller holds _writeGate. Renames the full file to start-end.txt and returns that path.
    // The end date is the day the next file starts on.
    private string? RollReadableFileLocked(string activePath, DateTimeOffset timestampUtc)
    {
        string startKey = Path.GetFileNameWithoutExtension(activePath);
        string endKey = ReadableDateKey(timestampUtc);
        string target = Path.Combine(ActivityDirectory, $"{startKey}-{endKey}.txt");
        int suffix = 2;
        while (File.Exists(target))
        {
            target = Path.Combine(ActivityDirectory, $"{startKey}-{endKey}-{suffix++}.txt");
        }
        if (!IsInsideRoot(target)) return null;

        File.Move(activePath, target);
        return target;
    }

    private static bool TryGetWindowHeader(ActivityLogEntry entry, out string signature, out string title)
    {
        signature = string.Empty;
        title = string.Empty;

        // Rows that carry their own app and window start (or join) that window's block.
        if (entry.EventType != ActivityEventType.ActiveWindowChanged &&
            entry.EventType != ActivityEventType.TypedText &&
            entry.EventType != ActivityEventType.SpecialKey &&
            entry.EventType != ActivityEventType.Shortcut)
        {
            return false;
        }

        title = !string.IsNullOrWhiteSpace(entry.WindowTitle) ? entry.WindowTitle! : entry.Application ?? string.Empty;
        if (title.Length == 0) return false;
        signature = (entry.Application ?? string.Empty) + "\u001F" + title;
        return true;
    }

    private static string? FormatReadableLine(ActivityLogEntry entry, string local)
    {
        return entry.EventType switch
        {
            ActivityEventType.TypedText =>
                string.IsNullOrWhiteSpace(entry.Text) ? null : $"{local}: {entry.Text}",
            ActivityEventType.SpecialKey =>
                string.IsNullOrWhiteSpace(entry.Key) ? null : $"{local}: [{entry.Key}]",
            ActivityEventType.Shortcut =>
                string.IsNullOrWhiteSpace(entry.Shortcut) ? null : $"{local}: [{entry.Shortcut}]",
            ActivityEventType.ScreenshotSaved =>
                string.IsNullOrWhiteSpace(entry.FileName) ? null : $"{local}: Screenshot saved: {entry.FileName}",
            ActivityEventType.SessionStarted => $"{local}: Session started",
            ActivityEventType.SessionPaused => $"{local}: Session paused",
            ActivityEventType.SessionResumed => $"{local}: Session resumed",
            ActivityEventType.SessionStopped => $"{local}: Session stopped",
            _ => null
        };
    }

    // Caller holds _writeGate. Adds one row to the readable day file for the user.
    // The file is newest first: a new window block goes on top, and rows for the
    // top block go directly under its header. The user sees recent activity at the
    // top of the file without a scroll.
    private void AppendReadableLocked(ActivityLogEntry entry, DateTimeOffset timestampUtc)
    {
        string local = timestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        bool hasHeader = TryGetWindowHeader(entry, out string signature, out string title);
        string? line = FormatReadableLine(entry, local);
        if (!hasHeader && line is null) return;

        try
        {
            Directory.CreateDirectory(ActivityDirectory);
            string path = ReadableLogFilePath(timestampUtc);
            if (!IsInsideRoot(path)) return;

            // The open file is full: rename it to start-end.txt and continue in a new file.
            if (File.Exists(path) && new FileInfo(path).Length >= MaxReadableFileBytes)
            {
                if (RollReadableFileLocked(path, timestampUtc) is null) return;
                path = Path.Combine(ActivityDirectory, ReadableDateKey(timestampUtc) + ".txt");
            }

            if (!string.Equals(path, _readableHeaderPath, StringComparison.OrdinalIgnoreCase))
            {
                // First write for this day file, or the first write after an app restart.
                // Start a new block at the top, above any old text in the file.
                _readableHeaderPath = path;
                _readableHeaderSignature = string.Empty;
                _readableTopHeaderLength = 0;
            }

            bool newBlock = hasHeader && !string.Equals(signature, _readableHeaderSignature, StringComparison.Ordinal);

            var block = new StringBuilder();
            if (newBlock)
            {
                block.Append('[').Append(local).Append("] - Active Window: ").Append(title).Append('\n');
                block.Append("----------------\n");
            }
            if (line is not null) block.Append(line).Append('\n');
            if (block.Length == 0) return;

            string existing = File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : string.Empty;
            string updated;

            if (newBlock || _readableHeaderSignature.Length == 0)
            {
                // New window block, or a lone row with no window: put it at the top.
                if (newBlock)
                {
                    _readableHeaderSignature = signature;
                    _readableTopHeaderLength = block.Length - (line is not null ? line.Length + 1 : 0);
                }

                updated = existing.Length == 0 ? block.ToString() : block + "\n" + existing;
            }
            else
            {
                // Same window: add the row directly under the header of the top block.
                int index = Math.Min(_readableTopHeaderLength, existing.Length);
                updated = existing.Insert(index, block.ToString());
            }

            File.WriteAllText(path, updated, Encoding.UTF8);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ActivityLog] readable log write failed: {ex.Message}");
        }
    }

    /// <summary>Removes one entry from its day file. Returns true when the entry was found.</summary>
    public async Task<bool> DeleteEntryAsync(ActivityLogEntry target)
    {
        await _writeGate.WaitAsync().ConfigureAwait(false);
        bool removed = false;

        try
        {
            string path = DayFilePath(target.TimestampUtc);
            if (!IsInsideRoot(path) || !File.Exists(path)) return false;

            string[] lines = await File.ReadAllLinesAsync(path, Encoding.UTF8).ConfigureAwait(false);
            var kept = new List<string>(lines.Length);

            foreach (string line in lines)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;

                bool match = false;
                if (!removed)
                {
                    try
                    {
                        var entry = JsonSerializer.Deserialize<ActivityLogEntry>(line, ActivityLogJson.Options);
                        match = entry is not null && SameEntry(entry, target);
                    }
                    catch
                    {
                        match = false;
                    }
                }

                if (match) removed = true;
                else kept.Add(line);
            }

            if (removed)
            {
                await File.WriteAllLinesAsync(path, kept, Encoding.UTF8).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ActivityLog] delete entry failed: {ex.Message}");
        }
        finally
        {
            _writeGate.Release();
        }

        if (removed)
        {
            lock (_recentLock) _recent.Remove(target);
        }

        return removed;
    }

    private static bool SameEntry(ActivityLogEntry a, ActivityLogEntry b)
        => a.TimestampUtc == b.TimestampUtc &&
           a.EventType == b.EventType &&
           a.Application == b.Application &&
           a.WindowTitle == b.WindowTitle &&
           a.Key == b.Key &&
           a.Shortcut == b.Shortcut &&
           a.FileName == b.FileName &&
           a.Text == b.Text;

    // ------------------------------------------------------------------ screenshots

    /// <summary>Folder name for one week of screenshots, Monday to Sunday: yyyy_MM_dd-yyyy_MM_dd.</summary>
    public static string ScreenshotFolderName(DateTime day)
    {
        DateTime date = day.Date;
        int offset = ((int)date.DayOfWeek + 6) % 7; // Monday = 0
        DateTime start = date.AddDays(-offset);
        DateTime end = start.AddDays(6);
        return $"{start.ToString(ReadableDateFormat, CultureInfo.InvariantCulture)}-{end.ToString(ReadableDateFormat, CultureInfo.InvariantCulture)}";
    }

    /// <summary>Saves a captured bitmap as PNG and returns the file name (not the full path).</summary>
    public string SaveScreenshotImage(Bitmap bitmap, DateTimeOffset capturedLocalTime)
    {
        string weekFolder = Path.Combine(ScreenshotsDirectory, ScreenshotFolderName(capturedLocalTime.Date));
        Directory.CreateDirectory(weekFolder);

        string baseName = capturedLocalTime.ToString("yyyy-MM-dd_HH-mm-ss-fff");
        string name = baseName + ".png";
        int suffix = 1;

        while (File.Exists(Path.Combine(weekFolder, name)))
        {
            name = $"{baseName}-{suffix++}.png";
        }

        string fullPath = Path.Combine(weekFolder, name);
        if (!IsInsideRoot(fullPath)) throw new InvalidOperationException("Screenshot path leaves the log folder.");

        bitmap.Save(fullPath, ImageFormat.Png);
        return name;
    }

    public IReadOnlyList<ActivityScreenshot> GetScreenshots()
    {
        var list = new List<ActivityScreenshot>();

        try
        {
            if (Directory.Exists(ScreenshotsDirectory))
            {
                foreach (string file in Directory.EnumerateFiles(ScreenshotsDirectory, "*.png", SearchOption.AllDirectories))
                {
                    if (!IsInsideRoot(file)) continue;
                    list.Add(new ActivityScreenshot(
                        Path.GetFileName(file),
                        file,
                        File.GetLastWriteTime(file)));
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ActivityLog] list screenshots failed: {ex.Message}");
        }

        list.Sort((a, b) => b.CapturedLocal.CompareTo(a.CapturedLocal));
        return list;
    }

    // New folder: yyyy_MM_dd-yyyy_MM_dd (a week). Older day folder: yyyy-MM-dd.
    private static bool TryGetScreenshotFolderRange(string folderName, out DateTime start, out DateTime end)
    {
        if (folderName.Length == 21 && folderName[10] == '-' &&
            TryParseReadableDate(folderName[..10], out start) &&
            TryParseReadableDate(folderName[11..], out end))
        {
            return true;
        }

        if (DateTime.TryParseExact(folderName, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out start))
        {
            end = start;
            return true;
        }

        start = default;
        end = default;
        return false;
    }

    /// <summary>
    /// Lists the screenshots captured at or after the given local time, newest first. Only week
    /// folders for recent weeks are read, so the gallery stays fast on large log folders.
    /// </summary>
    public IReadOnlyList<ActivityScreenshot> GetScreenshotsSince(DateTime cutoffLocal)
    {
        var list = new List<ActivityScreenshot>();
        DateTime cutoffDay = cutoffLocal.Date;

        try
        {
            if (Directory.Exists(ScreenshotsDirectory))
            {
                foreach (string folder in Directory.EnumerateDirectories(ScreenshotsDirectory))
                {
                    string dayName = Path.GetFileName(folder);
                    if (!TryGetScreenshotFolderRange(dayName, out _, out DateTime folderEnd) || folderEnd < cutoffDay)
                    {
                        continue;
                    }

                    foreach (string file in Directory.EnumerateFiles(folder, "*.png"))
                    {
                        if (!IsInsideRoot(file)) continue;
                        DateTime written = File.GetLastWriteTime(file);
                        if (written < cutoffLocal) continue;

                        list.Add(new ActivityScreenshot(Path.GetFileName(file), file, written));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ActivityLog] list recent screenshots failed: {ex.Message}");
        }

        list.Sort((a, b) => b.CapturedLocal.CompareTo(a.CapturedLocal));
        return list;
    }

    public Task<bool> DeleteScreenshotAsync(string fileName)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(fileName) ||
                fileName.IndexOfAny(new[] { '/', '\\' }) >= 0 ||
                !fileName.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult(false);
            }

            string day = fileName.Length >= 10 ? fileName[..10] : string.Empty;
            if (!DateTime.TryParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out DateTime capturedDay))
            {
                return Task.FromResult(false);
            }

            // The week folder is the normal place. A day folder is from older builds.
            string[] candidates =
            {
                Path.Combine(ScreenshotsDirectory, ScreenshotFolderName(capturedDay), fileName),
                Path.Combine(ScreenshotsDirectory, day, fileName)
            };

            foreach (string candidate in candidates)
            {
                string fullPath = Path.GetFullPath(candidate);
                if (!IsInsideRoot(fullPath) || !File.Exists(fullPath)) continue;

                File.Delete(fullPath);
                return Task.FromResult(true);
            }

            return Task.FromResult(false);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ActivityLog] delete screenshot failed: {ex.Message}");
            return Task.FromResult(false);
        }
    }

    // ------------------------------------------------------------------ cleanup and clear

    private static bool IsActiveReadableName(string nameWithoutExtension)
        => nameWithoutExtension.Length == 10 && TryParseReadableDate(nameWithoutExtension, out _);

    private static bool TryGetRolledReadableEndDay(string nameWithoutExtension, out DateTime endDay)
    {
        endDay = default;
        int dash = nameWithoutExtension.IndexOf('-');
        if (dash != 10) return false;

        string rest = nameWithoutExtension[(dash + 1)..];
        if (rest.Length < 10) return false;

        return TryParseReadableDate(rest[..10], out endDay);
    }

    /// <summary>Deletes activity files and screenshots older than the retention period. Returns files removed.</summary>
    public Task<int> RunRetentionCleanupAsync(int retentionDays)
    {
        if (retentionDays <= 0) return Task.FromResult(0);

        return Task.Run(() =>
        {
            int removed = 0;
            DateTime cutoff = DateTime.Today.AddDays(-retentionDays);

            try
            {
                if (Directory.Exists(ActivityDirectory))
                {
                    string? activeReadable = FindActiveReadableFile();
                    foreach (string file in Directory.EnumerateFiles(ActivityDirectory))
                    {
                        string ext = Path.GetExtension(file);
                        bool isJsonl = ext.Equals(".jsonl", StringComparison.OrdinalIgnoreCase);
                        bool isReadable = ext.Equals(".txt", StringComparison.OrdinalIgnoreCase);
                        if (!isJsonl && !isReadable) continue;

                        string name = Path.GetFileNameWithoutExtension(file);
                        DateTime day;
                        bool expired;

                        if (isJsonl)
                        {
                            // Raw files: one file per day.
                            expired = DateTime.TryParseExact(name, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                                          DateTimeStyles.None, out day) && day < cutoff;
                        }
                        else if (DateTime.TryParseExact(name, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                                     DateTimeStyles.None, out day))
                        {
                            // Readable files from older builds: one file per day.
                            expired = day < cutoff;
                        }
                        else if (IsActiveReadableName(name))
                        {
                            // The file in use is never removed. It rolls to a new file at 10 MB.
                            // An unused file with the same name shape is removed when it is old.
                            expired = !string.Equals(file, activeReadable, StringComparison.OrdinalIgnoreCase) &&
                                      TryParseReadableDate(name, out day) && day < cutoff;
                        }
                        else
                        {
                            // Rolled file: start-end.txt, or start-end-N.txt. The end day is the newest day in it.
                            expired = TryGetRolledReadableEndDay(name, out day) && day < cutoff;
                        }

                        if (expired && IsInsideRoot(file))
                        {
                            try { File.Delete(file); removed++; } catch { }
                        }
                    }
                }

                if (Directory.Exists(LegacyTypedTextDirectory))
                {
                    foreach (string file in Directory.EnumerateFiles(LegacyTypedTextDirectory, "*.txt"))
                    {
                        string name = Path.GetFileNameWithoutExtension(file);
                        if (DateTime.TryParseExact(name, "yyyy-MM-dd", null,
                                System.Globalization.DateTimeStyles.None, out DateTime oldDay) &&
                            oldDay < cutoff && IsInsideRoot(file))
                        {
                            try { File.Delete(file); removed++; } catch { }
                        }
                    }

                    try
                    {
                        if (IsInsideRoot(LegacyTypedTextDirectory) &&
                            !Directory.EnumerateFileSystemEntries(LegacyTypedTextDirectory).Any())
                        {
                            Directory.Delete(LegacyTypedTextDirectory);
                        }
                    }
                    catch { }
                }

                if (Directory.Exists(ScreenshotsDirectory))
                {
                    foreach (string file in Directory.EnumerateFiles(ScreenshotsDirectory, "*.png", SearchOption.AllDirectories))
                    {
                        if (!IsInsideRoot(file)) continue;
                        try
                        {
                            if (File.GetLastWriteTime(file) < cutoff)
                            {
                                File.Delete(file);
                                removed++;
                            }
                        }
                        catch { }
                    }

                    foreach (string folder in Directory.EnumerateDirectories(ScreenshotsDirectory))
                    {
                        try
                        {
                            if (IsInsideRoot(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                            {
                                Directory.Delete(folder);
                            }
                        }
                        catch { }
                    }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ActivityLog] cleanup failed: {ex.Message}");
            }

            return removed;
        });
    }

    public async Task ClearActivityAsync()
    {
        await _writeGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Directory.Exists(ActivityDirectory))
            {
                foreach (string file in Directory.EnumerateFiles(ActivityDirectory))
                {
                    string ext = Path.GetExtension(file);
                    if (!ext.Equals(".jsonl", StringComparison.OrdinalIgnoreCase) &&
                        !ext.Equals(".txt", StringComparison.OrdinalIgnoreCase)) continue;
                    if (IsInsideRoot(file)) { try { File.Delete(file); } catch { } }
                }
            }

            if (Directory.Exists(LegacyTypedTextDirectory))
            {
                foreach (string file in Directory.EnumerateFiles(LegacyTypedTextDirectory, "*.txt"))
                {
                    if (IsInsideRoot(file)) { try { File.Delete(file); } catch { } }
                }

                try
                {
                    if (IsInsideRoot(LegacyTypedTextDirectory) &&
                        !Directory.EnumerateFileSystemEntries(LegacyTypedTextDirectory).Any())
                    {
                        Directory.Delete(LegacyTypedTextDirectory);
                    }
                }
                catch { }
            }

            _readableHeaderPath = string.Empty;
            _readableHeaderSignature = string.Empty;
            _readableTopHeaderLength = 0;

            lock (_recentLock) _recent.Clear();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ActivityLog] clear activity failed: {ex.Message}");
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public Task ClearScreenshotsAsync()
    {
        return Task.Run(() =>
        {
            try
            {
                if (!Directory.Exists(ScreenshotsDirectory)) return;

                foreach (string file in Directory.EnumerateFiles(ScreenshotsDirectory, "*.png", SearchOption.AllDirectories))
                {
                    if (IsInsideRoot(file)) { try { File.Delete(file); } catch { } }
                }

                foreach (string folder in Directory.EnumerateDirectories(ScreenshotsDirectory))
                {
                    try
                    {
                        if (IsInsideRoot(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                            Directory.Delete(folder);
                    }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[ActivityLog] clear screenshots failed: {ex.Message}");
            }
        });
    }

    // ------------------------------------------------------------------ export

    public Task<string?> ExportAsync(IReadOnlyList<ActivityLogEntry> entries)
        => ExportToAsync(Path.Combine(ExportDirectory, $"activity-{DateTime.Now:yyyyMMdd-HHmmss}.jsonl"), entries);

    /// <summary>
    /// Writes the selected entries as readable text grouped by app window (log.md sample format):
    /// [time] - Active Window: title, a dashed line, then "time: row" lines for typed text,
    /// special keys, shortcuts, screenshots and session events.
    /// </summary>
    public async Task<string?> ExportReadableToAsync(string path, IReadOnlyList<ActivityLogEntry> entries)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        try
        {
            string? folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);

            var builder = new StringBuilder();
            string lastWindow = string.Empty;

            foreach (var entry in entries.OrderBy(e => e.TimestampUtc))
            {
                string local = entry.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
                bool hasHeader = TryGetWindowHeader(entry, out string signature, out string title);

                if (hasHeader && !string.Equals(signature, lastWindow, StringComparison.Ordinal))
                {
                    if (builder.Length > 0) builder.AppendLine();
                    builder.Append('[').Append(local).Append("] - Active Window: ").AppendLine(title);
                    builder.AppendLine("----------------");
                    lastWindow = signature;
                }

                string? line = FormatReadableLine(entry, local);
                if (line is not null) builder.AppendLine(line);
            }

            if (builder.Length == 0) builder.AppendLine("No activity entries in this selection.");

            await File.WriteAllTextAsync(path, builder.ToString(), Encoding.UTF8).ConfigureAwait(false);
            return path;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ActivityLog] export failed: {ex.Message}");
            return null;
        }
    }

    /// <summary>Writes the entries as JSON Lines to the path the user chose in the save dialog.</summary>
    public async Task<string?> ExportToAsync(string path, IReadOnlyList<ActivityLogEntry> entries)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;

        try
        {
            string? folder = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);

            var builder = new StringBuilder();
            foreach (var entry in entries)
            {
                builder.AppendLine(Serialize(entry));
            }

            await File.WriteAllTextAsync(path, builder.ToString(), Encoding.UTF8).ConfigureAwait(false);
            return path;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[ActivityLog] export failed: {ex.Message}");
            return null;
        }
    }
}
