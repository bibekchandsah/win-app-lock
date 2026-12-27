using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppLock.Models;

/// <summary>
/// Public Firebase client configuration. Nothing here is a secret: the API key and project
/// ids ship in every Firebase web app by design. Security comes from Auth, rules and E2EE.
/// The desktop OAuth client secret is also public in an installed app (Google documents it),
/// so it lives here rather than in the DPAPI store.
/// </summary>
public sealed class SyncConfig
{
    public string ProjectId { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public string DatabaseUrl { get; set; } = string.Empty;
    public string GoogleClientId { get; set; } = string.Empty;
    public string GoogleClientSecret { get; set; } = string.Empty;

    /// <summary>
    /// Address of the AppLock backend (Vercel) that holds the private API keys, for example
    /// https://applock-backend.vercel.app. It is not a secret. With it set, the PC needs no
    /// GitHub token, ipinfo token or iplocate key in this file.
    /// </summary>
    public string BackendUrl { get; set; } = string.Empty;

    /// <summary>GitHub token used to upload the activity logs and screenshots. Keep it private. Not needed when BackendUrl is set.</summary>
    public string GitHubToken { get; set; } = string.Empty;

    /// <summary>Repository that holds the uploads. It is created under the token's user when missing.</summary>
    public string GitHubRepoName { get; set; } = string.Empty;

    /// <summary>"private" creates a private repository; "public" creates a public one.</summary>
    public string GitHubRepoVisibility { get; set; } = "private";

    /// <summary>Folder inside the repository that receives the uploads, for example applockSync/uploads.</summary>
    public string GitHubRepoUpload { get; set; } = string.Empty;

    /// <summary>ipinfo.io token. Only for local development; with BackendUrl set the backend holds it.</summary>
    [JsonPropertyName("ipinfoAPI")]
    public string IpInfoApiKey { get; set; } = string.Empty;

    /// <summary>iplocate.io token. Only for local development; with BackendUrl set the backend holds it.</summary>
    [JsonPropertyName("iplocateAPI")]
    public string IplocateApiKey { get; set; } = string.Empty;

    /// <summary>Local development against the Firebase Emulator Suite instead of the cloud.</summary>
    public bool UseEmulator { get; set; }
    public string EmulatorHost { get; set; } = "127.0.0.1";
    public int AuthEmulatorPort { get; set; } = 9099;
    public int DatabaseEmulatorPort { get; set; } = 9000;

    [JsonIgnore]
    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(ApiKey) &&
        (UseEmulator || !string.IsNullOrWhiteSpace(ProjectId));

    [JsonIgnore]
    public bool GitHubUploadAvailable =>
        (!string.IsNullOrWhiteSpace(GitHubToken) ||
         Sync.Backend.SyncBackend.IsConfigured(this)) &&
        !string.IsNullOrWhiteSpace(GitHubRepoName) &&
        !string.IsNullOrWhiteSpace(GitHubRepoUpload);

    [JsonIgnore]
    public bool GoogleSignInAvailable =>
        !string.IsNullOrWhiteSpace(GoogleClientId) && !string.IsNullOrWhiteSpace(GoogleClientSecret);

    /// <summary>Identity Toolkit root. The emulator serves the same paths on its own host.</summary>
    [JsonIgnore]
    public string IdentityToolkitBaseUrl => UseEmulator
        ? $"http://{EmulatorHost}:{AuthEmulatorPort}/identitytoolkit.googleapis.com/v1"
        : "https://identitytoolkit.googleapis.com/v1";

    /// <summary>
    /// The Realtime Database REST base. The emulator needs the <c>ns</c> query; production must be an
    /// absolute HTTPS URL, otherwise Sync stays unconfigured instead of talking to something else.
    /// </summary>
    [JsonIgnore]
    public Uri? DatabaseRestUri
    {
        get
        {
            if (UseEmulator)
            {
                var project = string.IsNullOrWhiteSpace(ProjectId) ? "demo-applock" : ProjectId.Trim();
                var host = string.IsNullOrWhiteSpace(EmulatorHost) ? "127.0.0.1" : EmulatorHost.Trim();
                return new Uri($"http://{host}:{DatabaseEmulatorPort}/?ns={Uri.EscapeDataString(project)}");
            }

            return Uri.TryCreate(DatabaseUrl, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps
                ? uri
                : null;
        }
    }

    [JsonIgnore]
    public string SecureTokenBaseUrl => UseEmulator
        ? $"http://{EmulatorHost}:{AuthEmulatorPort}/securetoken.googleapis.com/v1"
        : "https://securetoken.googleapis.com/v1";
}

/// <summary>
/// Loads <see cref="SyncConfig"/> from <c>sync.config.json</c> (the app folder), from
/// <c>%APPDATA%\AppLock\sync.config.json</c> (wins over the app folder), or from
/// APPLOCK_SYNC_* environment variables (development). Missing config is not an error: the
/// Sync page then explains that the developer has not connected a Firebase project yet.
/// </summary>
public static class SyncConfigStore
{
    public const string FileName = "sync.config.json";

    private static readonly JsonSerializerOptions s_jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static SyncConfig Load()
    {
        var config = ReadFile(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AppLock",
            FileName));

        config ??= ReadFile(Path.Combine(AppContext.BaseDirectory, FileName));
        config ??= new SyncConfig();

        ApplyEnvironmentOverrides(config);
        return config;
    }

    private static SyncConfig? ReadFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json)) return null;
            return JsonSerializer.Deserialize<SyncConfig>(json, s_jsonOptions);
        }
        catch
        {
            // A broken config file must never take the app down; the Sync page reports it instead.
            return null;
        }
    }

    /// <summary>
    /// Environment overrides keep test/emulator runs out of the shipped json:
    /// APPLOCK_SYNC_PROJECT_ID, APPLOCK_SYNC_API_KEY, APPLOCK_SYNC_DATABASE_URL,
    /// APPLOCK_SYNC_GOOGLE_CLIENT_ID, APPLOCK_SYNC_GOOGLE_CLIENT_SECRET,
    /// APPLOCK_SYNC_EMULATOR ("1"), APPLOCK_SYNC_EMULATOR_HOST ("127.0.0.1:9099").
    /// </summary>
    private static void ApplyEnvironmentOverrides(SyncConfig config)
    {
        SetIfPresent("APPLOCK_SYNC_PROJECT_ID", v => config.ProjectId = v);
        SetIfPresent("APPLOCK_SYNC_API_KEY", v => config.ApiKey = v);
        SetIfPresent("APPLOCK_SYNC_DATABASE_URL", v => config.DatabaseUrl = v);
        SetIfPresent("APPLOCK_SYNC_GOOGLE_CLIENT_ID", v => config.GoogleClientId = v);
        SetIfPresent("APPLOCK_SYNC_GOOGLE_CLIENT_SECRET", v => config.GoogleClientSecret = v);
        SetIfPresent("APPLOCK_SYNC_BACKEND_URL", v => config.BackendUrl = v);
        SetIfPresent("APPLOCK_SYNC_IPINFO_API", v => config.IpInfoApiKey = v);
        SetIfPresent("APPLOCK_SYNC_IPLOCATE_API", v => config.IplocateApiKey = v);

        var emulator = Environment.GetEnvironmentVariable("APPLOCK_SYNC_EMULATOR");
        if (emulator is "1" or "true")
        {
            config.UseEmulator = true;
        }

        var host = Environment.GetEnvironmentVariable("APPLOCK_SYNC_EMULATOR_HOST");
        if (!string.IsNullOrWhiteSpace(host))
        {
            config.UseEmulator = true;
            var parts = host.Split(':', 2, StringSplitOptions.TrimEntries);
            config.EmulatorHost = parts[0];
            if (parts.Length == 2 && int.TryParse(parts[1], out var port))
            {
                config.AuthEmulatorPort = port;
            }
        }
    }

    private static void SetIfPresent(string name, Action<string> apply)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (!string.IsNullOrWhiteSpace(value)) apply(value);
    }
}
