using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;

namespace AppLock.WindowIsland.Modules.Notifications;

public sealed class WindowsToastArgs(
    long order,
    string appName,
    string title,
    string detail,
    string primaryId = "",
    string? iconUri = null,
    bool canReply = false,
    string? replyPlaceholder = null) : EventArgs
{
    public long    Order            { get; } = order;
    public string  AppName          { get; } = appName;
    public string  Title            { get; } = title;
    public string  Detail           { get; } = detail;
    public string  PrimaryId        { get; } = primaryId;
    public string? IconUri          { get; } = iconUri;
    public bool    CanReply         { get; } = canReply;
    public string? ReplyPlaceholder { get; } = replyPlaceholder;
}

/// <summary>
/// Watches Windows' local toast notification database (wpndatabase.db) in read-only mode
/// so unpackaged builds can mirror incoming Windows toast notifications into Window Island
/// without requiring MSIX package identity.
/// </summary>
public sealed class WindowsToastDbWatcher : IDisposable
{
    private readonly record struct ToastRowFingerprint(long Order, long ArrivalTime, long DataVersion, string PayloadHash);

    private readonly string _dbPath;
    private readonly string _dbDir;
    private readonly object _gate = new();
    private readonly Dictionary<long, ToastRowFingerprint> _seenById = new();
    private FileSystemWatcher? _watcher;
    private Timer? _pollTimer;
    private Timer? _debounceTimer;
    private bool _seeded;
    private long _lastErrorLogTick;
    private int _scanning;
    private bool _disposed;

    public event EventHandler<WindowsToastArgs>? ToastReceived;

    public static string DefaultDbPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Microsoft", "Windows", "Notifications", "wpndatabase.db");

    public static bool IsAvailable => File.Exists(DefaultDbPath);

    public WindowsToastDbWatcher(string? dbPath = null)
    {
        _dbPath = string.IsNullOrWhiteSpace(dbPath) ? DefaultDbPath : dbPath;
        _dbDir = Path.GetDirectoryName(_dbPath) ?? string.Empty;
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _pollTimer != null) return;
            if (!File.Exists(_dbPath)) return;

            // Seed fingerprints so existing notifications are never replayed at launch.
            TrySeed();

            try
            {
                if (Directory.Exists(_dbDir))
                {
                    _watcher = new FileSystemWatcher(_dbDir)
                    {
                        Filter = "wpndatabase.db*",
                        NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                        IncludeSubdirectories = false,
                        EnableRaisingEvents = true
                    };
                    _watcher.Changed += OnDbFileChanged;
                    _watcher.Created += OnDbFileChanged;
                }
            }
            catch { }

            // Safety poll in case WAL writes don't raise a timely FileSystemWatcher event.
            _pollTimer = new Timer(_ => CheckForNewToasts(), null,
                dueTime: TimeSpan.FromMilliseconds(600),
                period: TimeSpan.FromMilliseconds(600));
        }
    }

    private void OnDbFileChanged(object sender, FileSystemEventArgs e)
    {
        if (_disposed) return;
        lock (_gate)
        {
            if (_disposed) return;
            _debounceTimer?.Dispose();
            _debounceTimer = new Timer(_ => CheckForNewToasts(), null,
                dueTime: TimeSpan.FromMilliseconds(80),
                period: Timeout.InfiniteTimeSpan);
        }
    }

    private SqliteConnection OpenReadOnly()
    {
        var cs = new SqliteConnectionStringBuilder
        {
            DataSource = _dbPath,
            Mode = SqliteOpenMode.ReadOnly,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
            DefaultTimeout = 2
        }.ToString();

        var conn = new SqliteConnection(cs);
        conn.Open();
        return conn;
    }

    private void LogThrottled(string msg)
    {
        long now = Environment.TickCount64;
        if (now - _lastErrorLogTick < 30_000) return;
        _lastErrorLogTick = now;
        try { AppLock.WindowIsland.Host.WindowIslandHost.Log($"toast-db: {msg}"); } catch { }
    }

    private static string ComputeHash(string payload)
    {
        if (string.IsNullOrEmpty(payload)) return string.Empty;
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(bytes, 0, 8);
    }

    private void TrySeed()
    {
        try
        {
            using var conn = OpenReadOnly();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT n.Id, n.[Order], IFNULL(n.ArrivalTime, 0), IFNULL(n.DataVersion, 0), n.Payload
                FROM Notification n
                WHERE n.Type = 'toast';";

            lock (_seenById)
            {
                _seenById.Clear();
                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    long id = reader.GetInt64(0);
                    long order = reader.GetInt64(1);
                    long arrival = reader.GetInt64(2);
                    long version = reader.GetInt64(3);
                    string payload = ReadPayload(reader, 4);
                    _seenById[id] = new ToastRowFingerprint(order, arrival, version, ComputeHash(payload));
                }
                _seeded = true;
            }
            try { AppLock.WindowIsland.Host.WindowIslandHost.Log($"toast-db: seeded {_seenById.Count} toast(s)"); } catch { }
        }
        catch (Exception ex)
        {
            _seeded = false;
            LogThrottled($"seed failed: {ex.Message}");
        }
    }

    private void CheckForNewToasts()
    {
        if (_disposed) return;
        if (Interlocked.CompareExchange(ref _scanning, 1, 0) != 0) return;

        try
        {
            if (!File.Exists(_dbPath)) return;
            if (!_seeded)
            {
                TrySeed();
                return;
            }

            List<WindowsToastArgs>? pending = null;
            var currentIds = new HashSet<long>();

            using (var conn = OpenReadOnly())
            {
                using var cmd = conn.CreateCommand();
                // Inspect every current toast row so replaced/updated notifications (e.g. frequent
                // WhatsApp messages reusing the same Tag/Id or changing Payload/DataVersion) are caught.
                cmd.CommandText = @"
                    SELECT n.Id, n.[Order], IFNULL(n.ArrivalTime, 0), IFNULL(n.DataVersion, 0), IFNULL(h.PrimaryId, ''), n.Payload
                    FROM Notification n
                    LEFT JOIN NotificationHandler h ON n.HandlerId = h.RecordId
                    WHERE n.Type = 'toast'
                    ORDER BY n.ArrivalTime ASC, n.[Order] ASC;";

                using var reader = cmd.ExecuteReader();
                while (reader.Read())
                {
                    long id = reader.GetInt64(0);
                    long order = reader.GetInt64(1);
                    long arrival = reader.GetInt64(2);
                    long version = reader.GetInt64(3);
                    string primaryId = reader.IsDBNull(4) ? string.Empty : reader.GetString(4);
                    string payload = ReadPayload(reader, 5);
                    string hash = ComputeHash(payload);

                    currentIds.Add(id);

                    bool isNewOrUpdated;
                    lock (_seenById)
                    {
                        if (_seenById.TryGetValue(id, out var prev))
                        {
                            isNewOrUpdated = prev.Order != order
                                || prev.ArrivalTime != arrival
                                || prev.DataVersion != version
                                || !string.Equals(prev.PayloadHash, hash, StringComparison.Ordinal);
                        }
                        else
                        {
                            isNewOrUpdated = true;
                        }
                        _seenById[id] = new ToastRowFingerprint(order, arrival, version, hash);
                    }

                    if (!isNewOrUpdated) continue;

                    // Ignore AppLock's own notifications to prevent echo loops.
                    if (primaryId.Contains("AppLock", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var (title, detail, xmlIconUri, canReply, replyPlaceholder) = ParseToastXml(payload);
                    string appName = FriendlyAppName(primaryId);

                    if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(detail))
                        continue;

                    if (string.IsNullOrWhiteSpace(title))
                    {
                        title = appName.Length > 0 ? appName : "Notification";
                    }
                    else if (string.IsNullOrWhiteSpace(detail) && appName.Length > 0 &&
                             !string.Equals(title, appName, StringComparison.OrdinalIgnoreCase))
                    {
                        detail = appName;
                    }
                    else if (!string.IsNullOrWhiteSpace(detail) && appName.Length > 0 &&
                             !title.Contains(appName, StringComparison.OrdinalIgnoreCase))
                    {
                        detail = $"{appName} · {detail}";
                    }

                    pending ??= new List<WindowsToastArgs>();
                    pending.Add(new WindowsToastArgs(order, appName, title, detail, primaryId, xmlIconUri, canReply, replyPlaceholder));
                }
            }

            // Prune dismissed rows so reused Ids are always treated as fresh.
            lock (_seenById)
            {
                if (_seenById.Count > currentIds.Count)
                {
                    var stale = new List<long>();
                    foreach (var key in _seenById.Keys)
                    {
                        if (!currentIds.Contains(key)) stale.Add(key);
                    }
                    foreach (var key in stale) _seenById.Remove(key);
                }
            }

            if (pending != null)
            {
                foreach (var toast in pending)
                {
                    try { AppLock.WindowIsland.Host.WindowIslandHost.Log($"toast-db: new [{toast.Order}] {toast.Title}"); } catch { }
                    try { ToastReceived?.Invoke(this, toast); } catch { }
                }
            }
        }
        catch (Exception ex)
        {
            LogThrottled($"poll failed: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _scanning, 0);
        }
    }

    private static string ReadPayload(SqliteDataReader reader, int ordinal)
    {
        if (reader.IsDBNull(ordinal)) return string.Empty;
        try
        {
            var type = reader.GetFieldType(ordinal);
            if (type == typeof(byte[]))
            {
                byte[] bytes = (byte[])reader.GetValue(ordinal);
                return Encoding.UTF8.GetString(bytes);
            }
            return reader.GetString(ordinal);
        }
        catch
        {
            return string.Empty;
        }
    }

    private static (string Title, string Detail, string? IconUri, bool CanReply, string? ReplyPlaceholder) ParseToastXml(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return (string.Empty, string.Empty, null, false, null);
        try
        {
            // Strip any leading NULs or BOMs before parsing.
            string cleaned = xml.Trim('\0', '\uFEFF', ' ', '\r', '\n', '\t');
            int start = cleaned.IndexOf('<');
            if (start < 0) return (string.Empty, string.Empty, null, false, null);
            if (start > 0) cleaned = cleaned[start..];

            var doc = XDocument.Parse(cleaned);
            var texts = new List<string>();
            foreach (var el in doc.Descendants())
            {
                if (!string.Equals(el.Name.LocalName, "text", StringComparison.OrdinalIgnoreCase))
                    continue;
                string value = el.Value.Trim();
                if (value.Length > 0) texts.Add(value);
            }

            bool canReply = false;
            string? replyPlaceholder = null;
            foreach (var el in doc.Descendants())
            {
                if (!string.Equals(el.Name.LocalName, "input", StringComparison.OrdinalIgnoreCase))
                    continue;
                string? inputType = el.Attribute("type")?.Value?.Trim();
                if (string.Equals(inputType, "text", StringComparison.OrdinalIgnoreCase))
                {
                    canReply = true;
                    string? ph = el.Attribute("placeHolderContent")?.Value?.Trim();
                    if (!string.IsNullOrWhiteSpace(ph)) replyPlaceholder = ph;
                    break;
                }
            }

            string? iconUri = null;
            string? fallbackImg = null;
            foreach (var img in doc.Descendants())
            {
                if (!string.Equals(img.Name.LocalName, "image", StringComparison.OrdinalIgnoreCase))
                    continue;
                string? src = img.Attribute("src")?.Value?.Trim();
                if (string.IsNullOrWhiteSpace(src)) continue;
                bool isSupported = src.StartsWith("file://", StringComparison.OrdinalIgnoreCase)
                                || src.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                                || src.StartsWith("http://", StringComparison.OrdinalIgnoreCase);
                if (!isSupported) continue;

                string? placement = img.Attribute("placement")?.Value;
                if (string.Equals(placement, "appLogoOverride", StringComparison.OrdinalIgnoreCase))
                {
                    iconUri = src;
                    break;
                }
                fallbackImg ??= src;
            }
            iconUri ??= fallbackImg;

            if (texts.Count == 0) return (string.Empty, string.Empty, iconUri, canReply, replyPlaceholder);
            string title = texts[0];
            string detail = texts.Count > 1 ? string.Join("\n", texts.GetRange(1, texts.Count - 1)) : string.Empty;
            return (title, detail, iconUri, canReply, replyPlaceholder);
        }
        catch
        {
            return (string.Empty, string.Empty, null, false, null);
        }
    }

    private static string FriendlyAppName(string primaryId)
    {
        if (string.IsNullOrWhiteSpace(primaryId)) return string.Empty;

        string id = primaryId.Trim();
        // Skip raw CLSID / GUID handler IDs such as "{7E4FE6F8-...}".
        if (id.StartsWith('{') && id.EndsWith('}')) return string.Empty;

        int bang = id.IndexOf('!');
        if (bang > 0) id = id[..bang];

        // Package family names look like "5319275A.WhatsAppDesktop_cv1g1gvanyjgm".
        int underscore = id.IndexOf('_');
        if (underscore > 0) id = id[..underscore];

        int lastDot = id.LastIndexOf('.');
        if (lastDot >= 0 && lastDot < id.Length - 1)
            id = id[(lastDot + 1)..];

        if (id.Equals("VisualStudioCode", StringComparison.OrdinalIgnoreCase)) return "VS Code";
        if (id.Equals("WhatsAppDesktop", StringComparison.OrdinalIgnoreCase)) return "WhatsApp";
        if (id.EndsWith("Desktop", StringComparison.OrdinalIgnoreCase) && id.Length > 7)
            id = id[..^7];

        return id.Trim();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            try { _watcher?.Dispose(); } catch { }
            _watcher = null;
            try { _debounceTimer?.Dispose(); } catch { }
            _debounceTimer = null;
            try { _pollTimer?.Dispose(); } catch { }
            _pollTimer = null;
        }
    }
}
