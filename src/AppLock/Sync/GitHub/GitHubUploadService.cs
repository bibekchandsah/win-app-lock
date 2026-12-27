using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Models;
using AppLock.Sync.Backend;

namespace AppLock.Sync.GitHub;

/// <summary>The GitHub part of sync.config.json, in the form the uploader uses.</summary>
public sealed class GitHubUploadOptions
{
    public string Token { get; init; } = string.Empty;
    public string BackendUrl { get; init; } = string.Empty;
    public string RepoName { get; init; } = string.Empty;
    public bool IsPrivate { get; init; } = true;
    public string UploadRoot { get; init; } = string.Empty;

    /// <summary>True when the calls go through the AppLock backend instead of api.github.com.</summary>
    public bool UsesBackend => BackendUrl.Length > 0;

    public bool IsConfigured =>
        (Token.Length > 0 || UsesBackend) &&
        !string.IsNullOrWhiteSpace(RepoName) &&
        !string.IsNullOrWhiteSpace(UploadRoot);

    public static GitHubUploadOptions FromConfig(SyncConfig? config)
    {
        if (config is null) return new GitHubUploadOptions();

        return new GitHubUploadOptions
        {
            Token = (config.GitHubToken ?? string.Empty).Trim(),
            BackendUrl = SyncBackend.IsConfigured(config) ? SyncBackend.Trim(config.BackendUrl) : string.Empty,
            RepoName = (config.GitHubRepoName ?? string.Empty).Trim(),
            IsPrivate = !string.Equals((config.GitHubRepoVisibility ?? string.Empty).Trim(), "public",
                StringComparison.OrdinalIgnoreCase),
            UploadRoot = GitHubUploadPaths.NormalizeRoot(config.GitHubRepoUpload, config.GitHubRepoName),
        };
    }
}

/// <summary>
/// Builds the path of one uploaded file inside the repository:
/// uploads/activity/{uid}/{deviceFolder}/{file} and
/// uploads/screenshots/{uid}/{deviceFolder}/{week folder}/{file}.
/// The device folder is the device name plus the PC user name, for example
/// DESKTOP-F4VUH9K_bibek, so a reader can tell which PC and which person it is.
/// The uploaded file name also carries the device folder, for example
/// 2026_12_26.txt becomes 2026_12_26_DESKTOP-F4VUH9K_bibek.txt. The file on the PC keeps its own name.
/// </summary>
public static class GitHubUploadPaths
{
    /// <summary>Cleans the upload root. A leading repository name is removed, so the repo name is not repeated.</summary>
    public static string NormalizeRoot(string? root, string? repoName = null)
    {
        var value = (root ?? string.Empty).Trim().Replace('\\', '/').Trim('/');
        var repo = (repoName ?? string.Empty).Trim().Trim('/');

        if (repo.Length > 0)
        {
            if (value.Equals(repo, StringComparison.OrdinalIgnoreCase)) return "uploads";

            var prefix = repo + "/";
            if (value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                value = value[prefix.Length..].Trim('/');
            }
        }

        return value;
    }

    /// <summary>Makes the uploaded file name: 2026_12_26.txt becomes 2026_12_26_DESKTOP-F4VUH9K_bibek.txt.</summary>
    public static string UploadFileName(string localFileName, string deviceFolder)
    {
        var name = Path.GetFileName(localFileName ?? string.Empty);
        var folder = (deviceFolder ?? string.Empty).Trim();
        if (name.Length == 0 || folder.Length == 0) return name;

        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        return $"{stem}_{folder}{extension}";
    }

    /// <summary>
    /// Makes the commit message for one batch of uploaded files, for example
    /// "Updating DESKTOP-F4VUH9K_bibek-Kathmandu 2026_12_26_DESKTOP-F4VUH9K_bibek.txt".
    /// The place comes from the last ipinfo.io answer and is left out when it is not known yet.
    /// </summary>
    public static string CommitMessage(IReadOnlyList<string> remotePaths, string deviceFolder, string? place = null)
    {
        if (remotePaths.Count == 0) return "Upload files from AppLock";

        static string FileName(string path)
        {
            var index = path.LastIndexOf('/');
            return index >= 0 ? path[(index + 1)..] : path;
        }

        var folder = (deviceFolder ?? string.Empty).Trim();
        var where = (place ?? string.Empty).Trim();
        if (where.Length > 48) where = where[..48];
        var prefix = folder.Length == 0 ? where : where.Length == 0 ? folder : $"{folder}-{where}";
        var lead = prefix.Length == 0 ? "Updating" : $"Updating {prefix}";

        if (remotePaths.Count == 1)
        {
            return $"{lead} {FileName(remotePaths[0])}";
        }

        var screenshots = remotePaths.Count(path => path.Contains("/screenshots/", StringComparison.OrdinalIgnoreCase));
        var activity = remotePaths.Count - screenshots;
        var parts = new List<string>();
        if (activity > 0) parts.Add(activity == 1 ? "1 activity log" : $"{activity} activity logs");
        if (screenshots > 0) parts.Add(screenshots == 1 ? "1 screenshot" : $"{screenshots} screenshots");

        return $"{lead} {string.Join(" and ", parts)}";
    }

    /// <summary>Makes one folder name the device name and the PC user name, separated by "_".</summary>
    public static string DeviceFolder(string? deviceName, string? pcName)
    {
        var device = SanitizeName(deviceName);
        var pc = SanitizeName(pcName);

        if (device.Length == 0) return pc;
        if (pc.Length == 0) return device;
        return $"{device}_{pc}";
    }

    private static string SanitizeName(string? value)
    {
        var source = (value ?? string.Empty).Trim();
        if (source.Length == 0) return string.Empty;

        var builder = new StringBuilder(source.Length);
        foreach (var ch in source)
        {
            if (ch is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*') builder.Append('-');
            else if (char.IsWhiteSpace(ch) || char.IsControl(ch)) builder.Append('_');
            else builder.Append(ch);
        }

        var cleaned = builder.ToString().Trim('_', '-', '.');
        return cleaned.Length > 64 ? cleaned[..64] : cleaned;
    }

    public static string ActivityRemotePath(string uploadRoot, string uid, string deviceFolder, string fileName)
        => $"{NormalizeRoot(uploadRoot)}/activity/{uid}/{deviceFolder}/{fileName}";

    public static string ScreenshotRemotePath(string uploadRoot, string uid, string deviceFolder, string relativePath)
        => $"{NormalizeRoot(uploadRoot)}/screenshots/{uid}/{deviceFolder}/{relativePath.Replace('\\', '/').Trim('/')}";
}

/// <summary>
/// Uploads the readable activity logs and the screenshots to the GitHub repository named in
/// sync.config.json. Each change is one commit, built with the Git Data API, so a file larger
/// than 1 MB (a full 10 MB readable log) works too. A small local ledger remembers the content
/// hash of every uploaded file, so a file goes up again only after it changes.
/// </summary>
public sealed class GitHubUploadService : IAsyncDisposable
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(2);

    /// <summary>The active readable log changes with almost every key press, so it is sent less often.</summary>
    public static readonly TimeSpan ActiveReadableMinGap = TimeSpan.FromMinutes(5);

    private const string ApiRoot = "https://api.github.com";
    private const long MaxBlobBytes = 50L * 1024 * 1024;

    private sealed class LedgerEntry
    {
        public string Hash { get; set; } = string.Empty;
        public DateTimeOffset UploadedAtUtc { get; set; }
    }

    private sealed record PendingFile(string LocalPath, string RemotePath, string Hash, bool IsActiveReadable, long Length);

    // One commit holds at most this many files and bytes. Small commits keep each GitHub call
    // quick, and a failed batch never loses the files that went up before it.
    private const int MaxBatchFiles = 40;
    private const long MaxBatchBytes = 20L * 1024 * 1024;

    /// <summary>
    /// Largest raw file part sent through the Vercel backend in one request. The Vercel body limit is
    /// 4.5 MB, so a larger file is split into parts and joined on the backend.
    /// </summary>
    public const int BackendPartBytes = 3 * 1024 * 1024;

    private readonly Func<SyncConfig> _configProvider;
    private readonly Func<string> _activityRootProvider;
    private readonly Func<string?>? _placeProvider;
    private readonly Func<CancellationToken, Task<string>>? _tokenProvider;
    private readonly HttpClient _http;
    private readonly string _ledgerPath;
    private readonly TimeSpan _interval;
    private readonly Func<DateTimeOffset> _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, LedgerEntry> _ledger = new(StringComparer.Ordinal);

    private CancellationTokenSource? _cts;
    private Task? _loop;
    private string _uid = string.Empty;
    private string _deviceFolder = string.Empty;
    private string _owner = string.Empty;

    public string LastError { get; private set; } = string.Empty;

    public DateTimeOffset? LastSuccessUtc { get; private set; }

    /// <summary>A small text log next to the ledger, so a failed upload can be read from disk.</summary>
    public string LogPath => Path.ChangeExtension(_ledgerPath, ".log");

    public bool IsRunning => _loop is { IsCompleted: false };

    public GitHubUploadService(
        Func<SyncConfig> configProvider,
        Func<string> activityRootProvider,
        HttpClient? http = null,
        string? ledgerPath = null,
        TimeSpan? interval = null,
        Func<DateTimeOffset>? clock = null,
        Func<string?>? placeProvider = null,
        Func<CancellationToken, Task<string>>? tokenProvider = null)
    {
        _configProvider = configProvider ?? throw new ArgumentNullException(nameof(configProvider));
        _activityRootProvider = activityRootProvider ?? throw new ArgumentNullException(nameof(activityRootProvider));
        _placeProvider = placeProvider;
        _tokenProvider = tokenProvider;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(100) };
        _ledgerPath = ledgerPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "AppLock", "sync", "github-upload-ledger.json");
        _interval = interval ?? DefaultInterval;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        LoadLedger();
    }

    /// <summary>Starts the upload loop for one linked PC. It does nothing until the config is complete.</summary>
    public void Start(string uid, string deviceFolder)
    {
        if (string.IsNullOrWhiteSpace(uid) || string.IsNullOrWhiteSpace(deviceFolder)) return;
        if (IsRunning && uid == _uid && deviceFolder == _deviceFolder) return;

        Stop();
        _uid = uid;
        _deviceFolder = deviceFolder;
        Log($"started for {deviceFolder}");
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        var loopUid = uid;
        var loopDevice = deviceFolder;

        _loop = Task.Run(async () =>
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await RunOnceAsync(loopUid, loopDevice, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    Log("loop error: " + ex.Message);
                    Debug.WriteLine($"[GitHub] upload failed: {ex.Message}");
                }

                try
                {
                    await Task.Delay(_interval, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, token);
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        _cts?.Dispose();
        _cts = null;
        _loop = null;
    }

    public ValueTask DisposeAsync()
    {
        Stop();
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// One upload pass: finds the changed logs and screenshots, makes sure the repository and the
    /// branch exist, and writes all changed files in one commit. Returns true when nothing failed.
    /// </summary>
    public async Task<bool> RunOnceAsync(string uid, string deviceFolder, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var options = GitHubUploadOptions.FromConfig(_configProvider());
            if (!options.IsConfigured) { LastError = string.Empty; return false; }
            if (string.IsNullOrWhiteSpace(uid) || string.IsNullOrWhiteSpace(deviceFolder)) return false;

            var pending = CollectPending(options, uid, deviceFolder, ct);
            Log($"pass: {pending.Count} changed file(s)");

            // Skip the active readable log when it went up less than the gap ago. New screenshots
            // and rolled logs in the same pass still go up.
            var now = _clock();
            pending.RemoveAll(file => file.IsActiveReadable &&
                _ledger.TryGetValue(file.RemotePath, out var entry) &&
                now - entry.UploadedAtUtc < ActiveReadableMinGap);

            if (pending.Count == 0)
            {
                LastError = string.Empty;
                return true;
            }

            var owner = await EnsureOwnerAsync(options, ct).ConfigureAwait(false);
            var branch = await EnsureRepoAsync(options, owner, ct).ConfigureAwait(false);

            var uploadedTotal = 0;
            foreach (var batch in Batches(pending))
            {
                var entries = new List<(string Path, string Sha)>();
                var uploaded = new List<PendingFile>();
                foreach (var file in batch)
                {
                    byte[] bytes;
                    try
                    {
                        bytes = await File.ReadAllBytesAsync(file.LocalPath, ct).ConfigureAwait(false);
                    }
                    catch
                    {
                        // The file vanished or is locked right now; the next pass tries again.
                        continue;
                    }

                    if (bytes.LongLength == 0 || bytes.LongLength > MaxBlobBytes) continue;

                    var sha = await UploadBlobAsync(options, owner, bytes, ct).ConfigureAwait(false);
                    entries.Add((file.RemotePath, sha));
                    uploaded.Add(file);
                }

                if (entries.Count == 0) continue;

                await CreateCommitAsync(options, owner, branch, entries, deviceFolder, _placeProvider?.Invoke(), ct).ConfigureAwait(false);

                now = _clock();
                foreach (var file in uploaded)
                {
                    _ledger[file.RemotePath] = new LedgerEntry { Hash = file.Hash, UploadedAtUtc = now };
                }

                SaveLedger();
                uploadedTotal += uploaded.Count;
            }

            LastSuccessUtc = now;
            LastError = string.Empty;
            Log($"uploaded {uploadedTotal} file(s)");
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            Log("failed: " + ex.Message);
            Debug.WriteLine($"[GitHub] upload failed: {ex.Message}");
            return false;
        }
        finally
        {
            _gate.Release();
        }
    }

    // ------------------------------------------------------------------ local files

    private List<PendingFile> CollectPending(GitHubUploadOptions options, string uid, string deviceFolder, CancellationToken ct)
    {
        var pending = new List<PendingFile>();
        string root;
        try
        {
            root = _activityRootProvider();
        }
        catch
        {
            return pending;
        }

        if (string.IsNullOrWhiteSpace(root)) return pending;

        var activityDir = Path.Combine(root, "activity");
        if (Directory.Exists(activityDir))
        {
            foreach (var path in SafeEnumerateFiles(activityDir, "*.txt", SearchOption.TopDirectoryOnly))
            {
                var name = Path.GetFileName(path);
                var remoteName = GitHubUploadPaths.UploadFileName(name, deviceFolder);
                var remote = GitHubUploadPaths.ActivityRemotePath(options.UploadRoot, uid, deviceFolder, remoteName);
                Consider(path, remote, IsActiveReadableName(name), pending, ct);
            }
        }

        var shotsDir = Path.Combine(root, "screenshots");
        if (Directory.Exists(shotsDir))
        {
            foreach (var path in SafeEnumerateFiles(shotsDir, "*.png", SearchOption.AllDirectories))
            {
                var relative = Path.GetRelativePath(shotsDir, path);
                var parts = relative.Replace('\\', '/').Split('/');
                parts[^1] = GitHubUploadPaths.UploadFileName(parts[^1], deviceFolder);
                var remote = GitHubUploadPaths.ScreenshotRemotePath(options.UploadRoot, uid, deviceFolder,
                    string.Join('/', parts));
                Consider(path, remote, isActiveReadable: false, pending, ct);
            }
        }

        pending.Sort((a, b) => string.CompareOrdinal(a.RemotePath, b.RemotePath));
        return pending;
    }

    /// <summary>True for the active readable log (yyyy_MM_dd.txt), false for a rolled one (start-end.txt).</summary>
    public static bool IsActiveReadableName(string fileName)
    {
        if (fileName.Length != 14 || !fileName.EndsWith(".txt", StringComparison.OrdinalIgnoreCase)) return false;

        return fileName[4] == '_' && fileName[7] == '_' &&
               fileName.Take(4).All(char.IsAsciiDigit) &&
               fileName.Skip(5).Take(2).All(char.IsAsciiDigit) &&
               fileName.Skip(8).Take(2).All(char.IsAsciiDigit);
    }

    private void Consider(string localPath, string remotePath, bool isActiveReadable,
        List<PendingFile> pending, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        try
        {
            var info = new FileInfo(localPath);
            if (!info.Exists || info.Length == 0 || info.Length > MaxBlobBytes) return;

            var hash = HashFile(localPath);
            if (hash.Length == 0) return;

            if (_ledger.TryGetValue(remotePath, out var entry) &&
                string.Equals(entry.Hash, hash, StringComparison.Ordinal))
            {
                return;
            }

            pending.Add(new PendingFile(localPath, remotePath, hash, isActiveReadable, info.Length));
        }
        catch
        {
            // Busy or locked file: the next pass tries again.
        }
    }

    private static IEnumerable<string> SafeEnumerateFiles(string folder, string pattern, SearchOption option)
    {
        try
        {
            return Directory.EnumerateFiles(folder, pattern, option).ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    private static string HashFile(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(stream));
        }
        catch
        {
            return string.Empty;
        }
    }

    private void Log(string message)
    {
        try
        {
            var dir = Path.GetDirectoryName(LogPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.AppendAllText(LogPath, $"[{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
        }
    }

    private static IEnumerable<List<PendingFile>> Batches(List<PendingFile> files)
    {
        var batch = new List<PendingFile>();
        long bytes = 0;

        foreach (var file in files)
        {
            if (batch.Count > 0 && (batch.Count >= MaxBatchFiles || bytes + file.Length > MaxBatchBytes))
            {
                yield return batch;
                batch = new List<PendingFile>();
                bytes = 0;
            }

            batch.Add(file);
            bytes += file.Length;
        }

        if (batch.Count > 0) yield return batch;
    }

    // ------------------------------------------------------------------ ledger

    private void LoadLedger()
    {
        try
        {
            if (!File.Exists(_ledgerPath)) return;
            var json = File.ReadAllText(_ledgerPath);
            var stored = JsonSerializer.Deserialize<Dictionary<string, LedgerEntry>>(json);
            if (stored is null) return;

            foreach (var pair in stored) _ledger[pair.Key] = pair.Value;
        }
        catch
        {
            // A broken ledger only means files are sent again.
        }
    }

    private void SaveLedger()
    {
        try
        {
            var dir = Path.GetDirectoryName(_ledgerPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var temp = _ledgerPath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_ledger));
            File.Move(temp, _ledgerPath, overwrite: true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[GitHub] ledger save failed: {ex.Message}");
        }
    }

    // ------------------------------------------------------------------ GitHub API

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(
        HttpMethod method, string path, GitHubUploadOptions options, object? payload, CancellationToken ct)
    {
        var url = options.UsesBackend
            ? SyncBackend.Endpoint(options.BackendUrl, "api/github" + path).ToString()
            : ApiRoot + path;

        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await GetAuthTokenAsync(options, ct).ConfigureAwait(false));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.UserAgent.ParseAdd("AppLock");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");

        if (payload is not null)
        {
            var json = JsonSerializer.Serialize(payload);
            request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        }

        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return (response.StatusCode, body);
    }

    /// <summary>
    /// The token for one call: the GitHub token in direct mode, or the Firebase ID token of the
    /// signed-in user when the call goes through the backend.
    /// </summary>
    private async Task<string> GetAuthTokenAsync(GitHubUploadOptions options, CancellationToken ct)
    {
        if (!options.UsesBackend) return options.Token;
        if (_tokenProvider is null) throw new InvalidOperationException("Sign in to upload files.");

        string token;
        try
        {
            token = ((await _tokenProvider(ct).ConfigureAwait(false)) ?? string.Empty).Trim();
        }
        catch
        {
            token = string.Empty;
        }

        if (token.Length == 0) throw new InvalidOperationException("Sign in to upload files.");
        return token;
    }

    private static InvalidOperationException Error(string what, HttpStatusCode status, string body)
    {
        var message = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("message", out var value)) message = value.GetString() ?? string.Empty;
        }
        catch
        {
            if (body.Length > 0) message = body.Length > 200 ? body[..200] : body;
        }

        return new InvalidOperationException(
            string.IsNullOrWhiteSpace(message) ? $"{what} (HTTP {(int)status})." : $"{what}: {message}");
    }

    private async Task<string> EnsureOwnerAsync(GitHubUploadOptions options, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(_owner)) return _owner;

        var (status, body) = await SendAsync(HttpMethod.Get, "/user", options, null, ct).ConfigureAwait(false);
        if (status != HttpStatusCode.OK) throw Error("The GitHub token was refused", status, body);

        using var doc = JsonDocument.Parse(body);
        _owner = doc.RootElement.TryGetProperty("login", out var login) ? login.GetString() ?? string.Empty : string.Empty;
        if (_owner.Length == 0) throw new InvalidOperationException("GitHub returned no user name for the token.");
        return _owner;
    }

    private async Task<string> EnsureRepoAsync(GitHubUploadOptions options, string owner, CancellationToken ct)
    {
        var repo = Uri.EscapeDataString(options.RepoName);
        var (status, body) = await SendAsync(HttpMethod.Get, $"/repos/{owner}/{repo}", options, null, ct)
            .ConfigureAwait(false);

        if (status == HttpStatusCode.NotFound)
        {
            var payload = new Dictionary<string, object>
            {
                ["name"] = options.RepoName,
                ["private"] = options.IsPrivate,
                ["auto_init"] = true,
                ["description"] = "AppLock activity logs and screenshots",
            };

            (status, body) = await SendAsync(HttpMethod.Post, "/user/repos", options, payload, ct)
                .ConfigureAwait(false);

            if (status == HttpStatusCode.UnprocessableEntity)
            {
                // The repository name is already taken for this user: read it instead.
                (status, body) = await SendAsync(HttpMethod.Get, $"/repos/{owner}/{repo}", options, null, ct)
                    .ConfigureAwait(false);
            }
        }

        if (status != HttpStatusCode.OK && status != HttpStatusCode.Created)
        {
            throw Error("The GitHub repository is not available", status, body);
        }

        using var doc = JsonDocument.Parse(body);
        var branch = doc.RootElement.TryGetProperty("default_branch", out var value) ? value.GetString() : null;
        return string.IsNullOrWhiteSpace(branch) ? "main" : branch!;
    }

    private async Task<string> UploadBlobAsync(GitHubUploadOptions options, string owner, byte[] bytes, CancellationToken ct)
    {
        if (options.UsesBackend)
        {
            if (bytes.Length <= BackendPartBytes) return await UploadRawBlobAsync(options, bytes, ct).ConfigureAwait(false);

            var parts = new List<string>();
            for (var offset = 0; offset < bytes.Length; offset += BackendPartBytes)
            {
                var count = Math.Min(BackendPartBytes, bytes.Length - offset);
                var part = new byte[count];
                Buffer.BlockCopy(bytes, offset, part, 0, count);
                parts.Add(await UploadRawBlobAsync(options, part, ct).ConfigureAwait(false));
            }

            var (joinStatus, joinBody) = await SendBackendJsonAsync(options, "api/github-blob-join",
                new Dictionary<string, object> { ["parts"] = parts }, ct).ConfigureAwait(false);
            if (joinStatus != HttpStatusCode.Created) throw Error("A file could not be uploaded", joinStatus, joinBody);

            using var joinDoc = JsonDocument.Parse(joinBody);
            return joinDoc.RootElement.GetProperty("sha").GetString()
                   ?? throw new InvalidOperationException("The backend returned no file SHA.");
        }

        var repo = Uri.EscapeDataString(options.RepoName);
        var payload = new Dictionary<string, object>
        {
            ["content"] = Convert.ToBase64String(bytes),
            ["encoding"] = "base64",
        };

        var (status, body) = await SendAsync(HttpMethod.Post, $"/repos/{owner}/{repo}/git/blobs",
            options, payload, ct).ConfigureAwait(false);
        if (status != HttpStatusCode.Created) throw Error("A file could not be uploaded", status, body);

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("sha").GetString()
               ?? throw new InvalidOperationException("GitHub returned no file SHA.");
    }

    /// <summary>Sends raw file bytes to the backend, which creates one GitHub blob.</summary>
    private async Task<string> UploadRawBlobAsync(GitHubUploadOptions options, byte[] bytes, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, SyncBackend.Endpoint(options.BackendUrl, "api/github-blob"));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await GetAuthTokenAsync(options, ct).ConfigureAwait(false));
        request.Headers.UserAgent.ParseAdd("AppLock");
        request.Content = new ByteArrayContent(bytes);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.Created) throw Error("A file could not be uploaded", response.StatusCode, body);

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("sha").GetString()
               ?? throw new InvalidOperationException("The backend returned no file SHA.");
    }

    /// <summary>Posts a small JSON body to one backend route (used for the large file join).</summary>
    private async Task<(HttpStatusCode Status, string Body)> SendBackendJsonAsync(
        GitHubUploadOptions options, string path, object payload, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, SyncBackend.Endpoint(options.BackendUrl, path));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await GetAuthTokenAsync(options, ct).ConfigureAwait(false));
        request.Headers.UserAgent.ParseAdd("AppLock");
        request.Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");

        using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return (response.StatusCode, body);
    }

    private async Task CreateCommitAsync(GitHubUploadOptions options, string owner, string branch,
        IReadOnlyList<(string Path, string Sha)> entries, string deviceFolder, string? place, CancellationToken ct)
    {
        var repoPath = $"/repos/{owner}/{Uri.EscapeDataString(options.RepoName)}";
        var escapedBranch = string.Join("/", branch.Split('/').Select(Uri.EscapeDataString));

        string? parentSha = null;
        string? baseTreeSha = null;

        var (refStatus, refBody) = await SendAsync(HttpMethod.Get, $"{repoPath}/git/ref/heads/{escapedBranch}",
            options, null, ct).ConfigureAwait(false);

        if (refStatus == HttpStatusCode.OK)
        {
            using var doc = JsonDocument.Parse(refBody);
            if (doc.RootElement.TryGetProperty("object", out var target))
            {
                parentSha = target.GetProperty("sha").GetString();
            }

            if (!string.IsNullOrEmpty(parentSha))
            {
                var (commitStatus, commitBody) = await SendAsync(HttpMethod.Get, $"{repoPath}/git/commits/{parentSha}",
                    options, null, ct).ConfigureAwait(false);
                if (commitStatus == HttpStatusCode.OK)
                {
                    using var commitDoc = JsonDocument.Parse(commitBody);
                    baseTreeSha = commitDoc.RootElement.GetProperty("tree").GetProperty("sha").GetString();
                }
            }
        }
        else if (refStatus != HttpStatusCode.Conflict && refStatus != HttpStatusCode.NotFound)
        {
            throw Error("The GitHub branch could not be read", refStatus, refBody);
        }
        // 409 / 404 on the ref means the repository is still empty: the commit below starts the branch.

        var treePayload = new Dictionary<string, object?>
        {
            ["tree"] = entries.Select(entry => new Dictionary<string, string>
            {
                ["path"] = entry.Path,
                ["mode"] = "100644",
                ["type"] = "blob",
                ["sha"] = entry.Sha,
            }).ToArray(),
        };
        if (!string.IsNullOrEmpty(baseTreeSha)) treePayload["base_tree"] = baseTreeSha;

        var (treeStatus, treeBody) = await SendAsync(HttpMethod.Post, $"{repoPath}/git/trees",
            options, treePayload, ct).ConfigureAwait(false);
        if (treeStatus != HttpStatusCode.Created) throw Error("The GitHub tree could not be created", treeStatus, treeBody);

        string treeSha;
        using (var doc = JsonDocument.Parse(treeBody)) treeSha = doc.RootElement.GetProperty("sha").GetString()!;

        var message = GitHubUploadPaths.CommitMessage(entries.Select(entry => entry.Path).ToArray(), deviceFolder, place);

        var commitPayload = new Dictionary<string, object?>
        {
            ["message"] = message,
            ["tree"] = treeSha,
            ["parents"] = string.IsNullOrEmpty(parentSha) ? Array.Empty<string>() : new[] { parentSha },
        };

        var (commitResult, commitResultBody) = await SendAsync(HttpMethod.Post, $"{repoPath}/git/commits",
            options, commitPayload, ct).ConfigureAwait(false);
        if (commitResult != HttpStatusCode.Created)
        {
            throw Error("The GitHub commit could not be created", commitResult, commitResultBody);
        }

        string commitSha;
        using (var doc = JsonDocument.Parse(commitResultBody))
        {
            commitSha = doc.RootElement.GetProperty("sha").GetString()!;
        }

        if (string.IsNullOrEmpty(parentSha))
        {
            var createRef = new Dictionary<string, object>
            {
                ["ref"] = $"refs/heads/{branch}",
                ["sha"] = commitSha,
            };
            var (createStatus, createBody) = await SendAsync(HttpMethod.Post, $"{repoPath}/git/refs",
                options, createRef, ct).ConfigureAwait(false);
            if (createStatus != HttpStatusCode.Created)
            {
                throw Error("The GitHub branch could not be created", createStatus, createBody);
            }
        }
        else
        {
            var updateRef = new Dictionary<string, object>
            {
                ["sha"] = commitSha,
                ["force"] = false,
            };
            var (updateStatus, updateBody) = await SendAsync(HttpMethod.Patch, $"{repoPath}/git/refs/heads/{escapedBranch}",
                options, updateRef, ct).ConfigureAwait(false);
            if (updateStatus != HttpStatusCode.OK)
            {
                throw Error("The GitHub branch could not be updated", updateStatus, updateBody);
            }
        }
    }
}
