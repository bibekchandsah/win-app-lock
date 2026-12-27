using System.Net;
using System.Text;
using System.Text.Json;
using AppLock.Models;
using AppLock.Sync.GitHub;

namespace AppLock.Tests.Sync;

public sealed class GitHubUploadTests
{
    private const string RepoName = "applockSync";

    private static SyncConfig Config() => new()
    {
        GitHubToken = "ghp_test_token",
        GitHubRepoName = RepoName,
        GitHubRepoVisibility = "private",
        GitHubRepoUpload = "applockSync/uploads",
    };

    [Fact]
    public void Paths_MatchTheRequestedLayout()
    {
        Assert.Equal(
            "applockSync/uploads/activity/user-uuid/DESKTOP-F4VUH9K_bibek/2026_12_26.txt",
            GitHubUploadPaths.ActivityRemotePath("applockSync/uploads", "user-uuid", "DESKTOP-F4VUH9K_bibek", "2026_12_26.txt"));

        Assert.Equal(
            "applockSync/uploads/screenshots/user-uuid/DESKTOP-F4VUH9K_bibek/2026_12_07-2026_12_13/2026-12-07_21-49-22-802.png",
            GitHubUploadPaths.ScreenshotRemotePath("applockSync/uploads", "user-uuid", "DESKTOP-F4VUH9K_bibek",
                @"2026_12_07-2026_12_13\2026-12-07_21-49-22-802.png"));

        // A leading slash or a trailing slash in the config must not change the path.
        Assert.Equal(
            "applockSync/uploads/activity/u/d/2026_12_26.txt",
            GitHubUploadPaths.ActivityRemotePath(" /applockSync/uploads/ ", "u", "d", "2026_12_26.txt"));

        // The uploaded file name carries the device folder; the name on the PC does not.
        Assert.Equal("2026_12_26_DESKTOP-F4VUH9K_bibek.txt",
            GitHubUploadPaths.UploadFileName("2026_12_26.txt", "DESKTOP-F4VUH9K_bibek"));
        Assert.Equal("2026-12-23_08-30-03-030_DESKTOP-F4VUH9K_bibek.png",
            GitHubUploadPaths.UploadFileName("2026-12-23_08-30-03-030.png", "DESKTOP-F4VUH9K_bibek"));
        Assert.Equal("2026_12_26.txt", GitHubUploadPaths.UploadFileName("2026_12_26.txt", ""));
    }

    [Fact]
    public void NormalizeRoot_DropsTheRepositoryNameFromTheUploadRoot()
    {
        Assert.Equal("uploads", GitHubUploadPaths.NormalizeRoot("applockSync/uploads", "applockSync"));
        Assert.Equal("uploads", GitHubUploadPaths.NormalizeRoot(" uploads ", "applockSync"));
        Assert.Equal("uploads", GitHubUploadPaths.NormalizeRoot("applockSync", "applockSync"));
        Assert.Equal("logs/uploads", GitHubUploadPaths.NormalizeRoot("logs/uploads", "applockSync"));
    }

    [Fact]
    public void CommitMessage_NamesTheDevicePlaceAndFilesOrCounts()
    {
        // The place from ipinfo.io sits after the device folder, then the file name.
        Assert.Equal("Updating DESKTOP-F4VUH9K_bibek-Kathmandu 2026_12_26_DESKTOP-F4VUH9K_bibek.txt",
            GitHubUploadPaths.CommitMessage(
                new[] { "uploads/activity/u/DESKTOP-F4VUH9K_bibek/2026_12_26_DESKTOP-F4VUH9K_bibek.txt" },
                "DESKTOP-F4VUH9K_bibek", "Kathmandu"));

        Assert.Equal("Updating bibek-Kathmandu 2026-12-23_08-30-03-030_bibek.png",
            GitHubUploadPaths.CommitMessage(
                new[] { "uploads/screenshots/u/bibek/2026-12-23/2026-12-23_08-30-03-030_bibek.png" },
                "bibek", "Kathmandu"));

        Assert.Equal("Updating DESKTOP-F4VUH9K_bibek 2 activity logs and 1 screenshot",
            GitHubUploadPaths.CommitMessage(new[]
            {
                "uploads/activity/u/DESKTOP-F4VUH9K_bibek/a.txt",
                "uploads/activity/u/DESKTOP-F4VUH9K_bibek/b.txt",
                "uploads/screenshots/u/DESKTOP-F4VUH9K_bibek/2026-12-23/c.png",
            }, "DESKTOP-F4VUH9K_bibek", "  "));

        Assert.Equal("Updating DESKTOP-F4VUH9K_bibek-Kathmandu 2 activity logs and 1 screenshot",
            GitHubUploadPaths.CommitMessage(new[]
            {
                "uploads/activity/u/DESKTOP-F4VUH9K_bibek/a.txt",
                "uploads/activity/u/DESKTOP-F4VUH9K_bibek/b.txt",
                "uploads/screenshots/u/DESKTOP-F4VUH9K_bibek/2026-12-23/c.png",
            }, "DESKTOP-F4VUH9K_bibek", "Kathmandu"));
    }

    [Fact]
    public void DeviceFolder_JoinsTheDeviceNameAndThePcUserName()
    {
        Assert.Equal("DESKTOP-F4VUH9K_bibek", GitHubUploadPaths.DeviceFolder("DESKTOP-F4VUH9K", "bibek"));
        Assert.Equal("DESKTOP-F4VUH9K", GitHubUploadPaths.DeviceFolder("DESKTOP-F4VUH9K", ""));
        Assert.Equal("bibek", GitHubUploadPaths.DeviceFolder("  ", "bibek"));
        Assert.Equal("My_PC_bibek", GitHubUploadPaths.DeviceFolder("My PC", "bibek"));
        // Path characters cannot reach the repository path.
        Assert.Equal("a-b_bibek", GitHubUploadPaths.DeviceFolder("a/b", "bibek"));
    }

    [Fact]
    public void Options_ReadTheGitHubFieldsFromTheConfig()
    {
        var options = GitHubUploadOptions.FromConfig(Config());
        Assert.True(options.IsConfigured);
        Assert.True(options.IsPrivate);
        // The config repeats the repo name; the upload root must not repeat it in the repo path.
        Assert.Equal("uploads", options.UploadRoot);

        var publicOptions = GitHubUploadOptions.FromConfig(new SyncConfig
        {
            GitHubToken = "t",
            GitHubRepoName = "r",
            GitHubRepoVisibility = "public",
            GitHubRepoUpload = "r/uploads",
        });
        Assert.False(publicOptions.IsPrivate);

        Assert.False(GitHubUploadOptions.FromConfig(new SyncConfig()).IsConfigured);
    }

    [Fact]
    public async Task Run_CreatesTheRepo_AndUploadsLogsAndScreenshots()
    {
        using var temp = new TempFolder();
        temp.Write("activity/2026_12_26.txt", "typed text row");
        temp.Write("screenshots/2026_12_07-2026_12_13/2026-12-07_21-49-22-802.png", "png bytes");

        var handler = new FakeGitHubHandler();
        var service = new GitHubUploadService(
            () => Config(), () => temp.Path, new HttpClient(handler), temp.File("ledger.json"));

        Assert.True(await service.RunOnceAsync("user-uuid", "DESKTOP-F4VUH9K_bibek"));

        Assert.True(handler.RepoCreated);
        Assert.Contains("\"private\":true", handler.CreatedRepoBody);
        Assert.Equal(1, handler.CommitMessages.Count);
        Assert.Contains(
            "uploads/activity/user-uuid/DESKTOP-F4VUH9K_bibek/2026_12_26_DESKTOP-F4VUH9K_bibek.txt",
            handler.CreatedPaths);
        Assert.Contains(
            "uploads/screenshots/user-uuid/DESKTOP-F4VUH9K_bibek/2026_12_07-2026_12_13/2026-12-07_21-49-22-802_DESKTOP-F4VUH9K_bibek.png",
            handler.CreatedPaths);
        Assert.DoesNotContain(handler.CreatedPaths,
            path => path.StartsWith("applockSync/", StringComparison.Ordinal));
        Assert.Equal("Updating DESKTOP-F4VUH9K_bibek 1 activity log and 1 screenshot",
            handler.CommitMessages[0]);

        // Nothing changed: no second commit.
        Assert.True(await service.RunOnceAsync("user-uuid", "DESKTOP-F4VUH9K_bibek"));
        Assert.Equal(1, handler.CommitMessages.Count);
    }

    [Fact]
    public async Task Run_SendsChangedFiles_AndWaitsBeforeSendingTheActiveLogAgain()
    {
        using var temp = new TempFolder();
        temp.Write("activity/2026_12_26.txt", "one");
        temp.Write("activity/2026_12_20-2026_12_26.txt", "rolled log");

        var handler = new FakeGitHubHandler();
        var now = new DateTimeOffset(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);
        var service = new GitHubUploadService(
            () => Config(), () => temp.Path, new HttpClient(handler), temp.File("ledger.json"),
            clock: () => now);

        Assert.True(await service.RunOnceAsync("u", "d"));
        Assert.Equal(1, handler.CommitMessages.Count);
        Assert.Equal(2, handler.CreatedPaths.Count);
        Assert.Contains("uploads/activity/u/d/2026_12_20-2026_12_26_d.txt", handler.CreatedPaths);

        // The active log changes right away: it must wait for the gap.
        temp.Write("activity/2026_12_26.txt", "one two");
        Assert.True(await service.RunOnceAsync("u", "d"));
        Assert.Equal(1, handler.CommitMessages.Count);

        // After the gap the same file goes up again.
        now = now.AddMinutes(6);
        Assert.True(await service.RunOnceAsync("u", "d"));
        Assert.Equal(2, handler.CommitMessages.Count);

        // A new screenshot goes up at once, also while the active log is inside its gap.
        temp.Write("activity/2026_12_26.txt", "one two three");
        temp.Write("screenshots/2026_12_07-2026_12_13/2026-12-07_21-49-22-802.png", "png");
        Assert.True(await service.RunOnceAsync("u", "d"));
        Assert.Equal(3, handler.CommitMessages.Count);
        Assert.Contains(
            "uploads/screenshots/u/d/2026_12_07-2026_12_13/2026-12-07_21-49-22-802_d.png",
            handler.CreatedPaths);
    }

    [Fact]
    public async Task Run_ReportsABadToken_InLastError()
    {
        using var temp = new TempFolder();
        temp.Write("activity/2026_12_26.txt", "row");
        var handler = new FakeGitHubHandler { FailUnauthorized = true };
        var service = new GitHubUploadService(
            () => Config(), () => temp.Path, new HttpClient(handler), temp.File("ledger.json"));

        Assert.False(await service.RunOnceAsync("u", "d"));
        Assert.Contains("token", service.LastError, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(handler.CommitMessages);
    }

    [Fact]
    public async Task Run_DoesNothing_WhenTheConfigIsIncomplete()
    {
        using var temp = new TempFolder();
        temp.Write("activity/2026_12_26.txt", "row");
        var handler = new FakeGitHubHandler();
        var service = new GitHubUploadService(
            () => new SyncConfig { GitHubToken = "", GitHubRepoName = RepoName, GitHubRepoUpload = "applockSync/uploads" },
            () => temp.Path, new HttpClient(handler), temp.File("ledger.json"));

        Assert.False(await service.RunOnceAsync("u", "d"));
        Assert.Empty(handler.CommitMessages);
        Assert.False(handler.RepoCreated);
    }

    [Fact]
    public void ActiveReadableName_DistinguishesRolledFiles()
    {
        Assert.True(GitHubUploadService.IsActiveReadableName("2026_12_26.txt"));
        Assert.False(GitHubUploadService.IsActiveReadableName("2026_12_20-2026_12_26.txt"));
        Assert.False(GitHubUploadService.IsActiveReadableName("2026-12-26.txt"));
    }

    [Fact]
    public async Task Run_UsesTheBackend_WithoutAGitHubToken()
    {
        using var temp = new TempFolder();
        temp.Write("activity/2026_12_26.txt", "typed text row");
        temp.Write("screenshots/2026_12_07-2026_12_13/2026-12-07_21-49-22-802.png", "png bytes");

        var handler = new FakeBackendHandler();
        var config = new SyncConfig
        {
            BackendUrl = "https://applock.example.vercel.app",
            GitHubRepoName = RepoName,
            GitHubRepoUpload = "uploads",
        };
        var service = new GitHubUploadService(
            () => config, () => temp.Path, new HttpClient(handler), temp.File("ledger.json"),
            tokenProvider: _ => Task.FromResult("id-token"));

        Assert.True(await service.RunOnceAsync("user-uuid", "d"));

        // Every call goes to the backend with the Firebase ID token, never to api.github.com.
        Assert.NotEmpty(handler.Requests);
        Assert.All(handler.Requests, r => Assert.StartsWith("https://applock.example.vercel.app/", r.Uri));
        Assert.All(handler.Requests, r => Assert.Equal("Bearer id-token", r.Authorization));
        Assert.Equal(2, handler.BlobParts.Count);
        Assert.Empty(handler.JoinParts);
        Assert.Equal(1, handler.CommitMessages.Count);
        Assert.Contains("uploads/activity/user-uuid/d/2026_12_26_d.txt", handler.CreatedPaths);
        Assert.Contains(
            "uploads/screenshots/user-uuid/d/2026_12_07-2026_12_13/2026-12-07_21-49-22-802_d.png",
            handler.CreatedPaths);
    }

    [Fact]
    public async Task Run_SplitsALargeFileIntoBackendParts_AndJoinsThem()
    {
        using var temp = new TempFolder();
        temp.WriteBytes("activity/2026_12_26.txt", GitHubUploadService.BackendPartBytes + 100);

        var handler = new FakeBackendHandler();
        var config = new SyncConfig
        {
            BackendUrl = "https://applock.example.vercel.app",
            GitHubRepoName = RepoName,
            GitHubRepoUpload = "uploads",
        };
        var service = new GitHubUploadService(
            () => config, () => temp.Path, new HttpClient(handler), temp.File("ledger.json"),
            tokenProvider: _ => Task.FromResult("id-token"));

        Assert.True(await service.RunOnceAsync("u", "d"));

        Assert.Equal(2, handler.BlobParts.Count);
        Assert.Equal(GitHubUploadService.BackendPartBytes, handler.BlobParts[0]);
        Assert.Equal(100, handler.BlobParts[1]);
        Assert.Equal(2, Assert.Single(handler.JoinParts).Count);
        Assert.Equal(1, handler.CommitMessages.Count);
    }

    [Fact]
    public async Task Run_BackendNeedsASignIn()
    {
        using var temp = new TempFolder();
        temp.Write("activity/2026_12_26.txt", "row");
        var handler = new FakeBackendHandler();
        var config = new SyncConfig
        {
            BackendUrl = "https://applock.example.vercel.app",
            GitHubRepoName = RepoName,
            GitHubRepoUpload = "uploads",
        };
        var service = new GitHubUploadService(
            () => config, () => temp.Path, new HttpClient(handler), temp.File("ledger.json"),
            tokenProvider: _ => Task.FromResult(string.Empty));

        Assert.False(await service.RunOnceAsync("u", "d"));
        Assert.Empty(handler.CommitMessages);
        Assert.Contains("Sign in", service.LastError);
    }

    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "applock-gh-" + Guid.NewGuid().ToString("N"));

        public TempFolder() => Directory.CreateDirectory(Path);

        public string File(string relative) => System.IO.Path.Combine(Path, relative);

        public void Write(string relative, string text)
        {
            var full = File(relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            System.IO.File.WriteAllText(full, text, Encoding.UTF8);
        }

        public void WriteBytes(string relative, int length)
        {
            var full = File(relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            System.IO.File.WriteAllBytes(full, new byte[length]);
        }

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }

    /// <summary>A small in-memory AppLock backend: raw blob parts, join, and the GitHub proxy answers.</summary>
    private sealed class FakeBackendHandler : HttpMessageHandler
    {
        private const string Login = "bibek";
        private int _counter;

        public List<(string Uri, string Authorization)> Requests { get; } = new();
        public List<int> BlobParts { get; } = new();
        public List<List<string>> JoinParts { get; } = new();
        public List<string> CreatedPaths { get; } = new();
        public List<string> CommitMessages { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var uri = request.RequestUri!.ToString();
            Requests.Add((uri, request.Headers.Authorization?.ToString() ?? string.Empty));

            var method = request.Method.Method;
            var path = request.RequestUri.AbsolutePath;

            if (method == "GET" && path == "/api/github/user")
                return Json(HttpStatusCode.OK, $"{{\"login\":\"{Login}\"}}");

            if (method == "GET" && path == $"/api/github/repos/{Login}/{RepoName}")
                return Json(HttpStatusCode.OK, "{\"default_branch\":\"main\"}");

            if (method == "POST" && path == "/api/github-blob")
            {
                var bytes = request.Content is null
                    ? Array.Empty<byte>()
                    : await request.Content.ReadAsByteArrayAsync(ct);
                BlobParts.Add(bytes.Length);
                return Json(HttpStatusCode.Created, $"{{\"sha\":\"part{++_counter}\"}}");
            }

            if (method == "POST" && path == "/api/github-blob-join")
            {
                var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(body);
                var parts = doc.RootElement.GetProperty("parts").EnumerateArray()
                    .Select(part => part.GetString() ?? string.Empty).ToList();
                JoinParts.Add(parts);
                return Json(HttpStatusCode.Created, $"{{\"sha\":\"joined{++_counter}\"}}");
            }

            if (method == "GET" && path.EndsWith("/git/ref/heads/main"))
                return Json(HttpStatusCode.Conflict, "{\"message\":\"Git Repository is empty.\"}");

            if (method == "POST" && path.EndsWith("/git/trees"))
            {
                var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(body);
                foreach (var item in doc.RootElement.GetProperty("tree").EnumerateArray())
                    CreatedPaths.Add(item.GetProperty("path").GetString() ?? string.Empty);
                return Json(HttpStatusCode.Created, $"{{\"sha\":\"tree{++_counter}\"}}");
            }

            if (method == "POST" && path.EndsWith("/git/commits"))
            {
                var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(ct);
                using var doc = JsonDocument.Parse(body);
                CommitMessages.Add(doc.RootElement.GetProperty("message").GetString() ?? string.Empty);
                return Json(HttpStatusCode.Created, $"{{\"sha\":\"commit{++_counter}\"}}");
            }

            if (method == "POST" && path.EndsWith("/git/refs"))
                return Json(HttpStatusCode.Created, "{}");

            return Json(HttpStatusCode.NotFound, "{\"message\":\"Not Found\"}");
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string json)
            => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }

    /// <summary>A small in-memory GitHub API: enough for repo creation, blobs, trees and commits.</summary>
    private sealed class FakeGitHubHandler : HttpMessageHandler
    {
        private const string Login = "bibek";
        private readonly Dictionary<string, string> _blobContents = new();
        private string? _headSha;
        private string? _treeSha;
        private int _counter;

        public bool RepoCreated { get; private set; }
        public bool FailUnauthorized { get; set; }
        public string CreatedRepoBody { get; private set; } = string.Empty;
        public List<string> CreatedPaths { get; } = new();
        public List<string> CommitMessages { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var path = request.RequestUri!.AbsolutePath;
            var method = request.Method.Method;
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(ct);

            if (FailUnauthorized) return Json(HttpStatusCode.Unauthorized, "{\"message\":\"Bad credentials\"}");

            if (method == "GET" && path == "/user")
                return Json(HttpStatusCode.OK, $"{{\"login\":\"{Login}\"}}");

            if (method == "GET" && path == $"/repos/{Login}/{RepoName}")
                return RepoCreated
                    ? Json(HttpStatusCode.OK, $"{{\"default_branch\":\"main\"}}")
                    : Json(HttpStatusCode.NotFound, "{\"message\":\"Not Found\"}");

            if (method == "POST" && path == "/user/repos")
            {
                RepoCreated = true;
                CreatedRepoBody = body;
                return Json(HttpStatusCode.Created, $"{{\"default_branch\":\"main\"}}");
            }

            if (method == "POST" && path.EndsWith("/git/blobs"))
            {
                using var doc = JsonDocument.Parse(body);
                var content = doc.RootElement.GetProperty("content").GetString() ?? string.Empty;
                var sha = $"blob{++_counter}";
                _blobContents[sha] = content;
                return Json(HttpStatusCode.Created, $"{{\"sha\":\"{sha}\"}}");
            }

            if (method == "GET" && path.EndsWith("/git/ref/heads/main"))
                return _headSha is null
                    ? Json(HttpStatusCode.Conflict, "{\"message\":\"Git Repository is empty.\"}")
                    : Json(HttpStatusCode.OK, $"{{\"object\":{{\"sha\":\"{_headSha}\"}}}}");

            if (method == "GET" && path.Contains("/git/commits/"))
                return Json(HttpStatusCode.OK, $"{{\"tree\":{{\"sha\":\"{_treeSha}\"}}}}");

            if (method == "POST" && path.EndsWith("/git/trees"))
            {
                using var doc = JsonDocument.Parse(body);
                foreach (var item in doc.RootElement.GetProperty("tree").EnumerateArray())
                {
                    CreatedPaths.Add(item.GetProperty("path").GetString() ?? string.Empty);
                }

                _treeSha = $"tree{++_counter}";
                return Json(HttpStatusCode.Created, $"{{\"sha\":\"{_treeSha}\"}}");
            }

            if (method == "POST" && path.EndsWith("/git/commits"))
            {
                using var doc = JsonDocument.Parse(body);
                CommitMessages.Add(doc.RootElement.GetProperty("message").GetString() ?? string.Empty);
                _headSha = $"commit{++_counter}";
                return Json(HttpStatusCode.Created, $"{{\"sha\":\"{_headSha}\"}}");
            }

            if ((method == "POST" && path.EndsWith("/git/refs")) ||
                (method == "PATCH" && path.EndsWith("/git/refs/heads/main")))
            {
                return Json(method == "POST" ? HttpStatusCode.Created : HttpStatusCode.OK, "{}");
            }

            return Json(HttpStatusCode.NotFound, "{\"message\":\"Not Found\"}");
        }

        private static HttpResponseMessage Json(HttpStatusCode status, string json)
            => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
    }
}
