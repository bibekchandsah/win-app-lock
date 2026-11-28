using System.Net;
using System.Text;
using System.Text.Json;
using AppLock.Models;

namespace AppLock.Sync.Auth;

/// <summary>An auth failure with a code from Identity Toolkit and a message fit for the UI.</summary>
public sealed class SyncAuthException : Exception
{
    public string Code { get; }

    public SyncAuthException(string code, string message) : base(message) => Code = code;
}

/// <summary>Who is signed in. <see cref="EmailVerified"/> gates remote control and syncing.</summary>
public sealed record SyncAccountInfo(string Uid, string Email, bool EmailVerified);

/// <summary>What Identity Toolkit / securetoken hand back after a successful sign-in.</summary>
public sealed record IdentityTokens(
    string IdToken,
    string RefreshToken,
    string Uid,
    string Email,
    bool EmailVerified,
    DateTimeOffset ExpiresAtUtc);

/// <summary>
/// Thin REST client for Firebase Authentication (Identity Toolkit). It speaks the public
/// Identity Toolkit API with the project's public web API key, exactly like a signed-in web
/// page, so no Admin SDK or service account is involved. Tokens are returned to the caller and
/// never logged.
/// </summary>
public sealed class IdentityToolkitClient : IDisposable
{
    private readonly SyncConfig _config;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public IdentityToolkitClient(SyncConfig config, HttpClient? http = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _ownsHttp = http is null;
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
    }

    /// <summary>The emulator accepts any key; a local placeholder keeps requests well-formed.</summary>
    private string Key => string.IsNullOrWhiteSpace(_config.ApiKey) ? "demo-applock" : _config.ApiKey;

    public async Task<IdentityTokens> SignUpAsync(string email, string password, CancellationToken ct = default)
    {
        var root = await PostAsync("accounts:signUp", new
        {
            email,
            password,
            returnSecureToken = true,
        }, ct).ConfigureAwait(false);

        return ReadTokens(root, email, emailVerified: false);
    }

    public async Task<IdentityTokens> SignInWithPasswordAsync(string email, string password, CancellationToken ct = default)
    {
        var root = await PostAsync("accounts:signInWithPassword", new
        {
            email,
            password,
            returnSecureToken = true,
        }, ct).ConfigureAwait(false);

        return ReadTokens(root, email, emailVerified: ReadBool(root, "emailVerified"));
    }

    /// <summary>Exchanges a Google ID token for a Firebase session (providerId=google.com).</summary>
    public async Task<IdentityTokens> SignInWithIdpAsync(string googleIdToken, CancellationToken ct = default)
    {
        var postBody = $"id_token={Uri.EscapeDataString(googleIdToken)}&providerId=google.com";
        var root = await PostAsync("accounts:signInWithIdp", new
        {
            postBody,
            requestUri = "http://localhost",
            returnSecureToken = true,
        }, ct).ConfigureAwait(false);

        return ReadTokens(root, ReadString(root, "email"), emailVerified: true);
    }

    public async Task<SyncAccountInfo> LookupAsync(string idToken, CancellationToken ct = default)
    {
        var root = await PostAsync("accounts:lookup", new { idToken }, ct).ConfigureAwait(false);

        if (!root.TryGetProperty("users", out var users) ||
            users.ValueKind != JsonValueKind.Array ||
            users.GetArrayLength() == 0)
        {
            throw new SyncAuthException("USER_NOT_FOUND", "This account no longer exists. Sign in again or create a new account.");
        }

        var user = users[0];
        return new SyncAccountInfo(
            ReadString(user, "localId"),
            ReadString(user, "email"),
            ReadBool(user, "emailVerified"));
    }

    public Task SendVerificationEmailAsync(string idToken, CancellationToken ct = default)
        => PostAsync("accounts:sendOobCode", new { requestType = "VERIFY_EMAIL", idToken }, ct);

    public Task SendPasswordResetAsync(string email, CancellationToken ct = default)
        => PostAsync("accounts:sendOobCode", new { requestType = "PASSWORD_RESET", email }, ct);

    public Task DeleteAccountAsync(string idToken, CancellationToken ct = default)
        => PostAsync("accounts:delete", new { idToken }, ct);

    /// <summary>securetoken grant; the refresh response carries a new id and refresh token.</summary>
    public async Task<IdentityTokens> RefreshAsync(
        string refreshToken,
        string knownEmail,
        bool knownVerified,
        CancellationToken ct = default)
    {
        var url = $"{_config.SecureTokenBaseUrl}/token?key={Uri.EscapeDataString(Key)}";
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = refreshToken,
        });

        var body = await SendAsync(url, content, ct).ConfigureAwait(false);
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;

        var expiresIn = ReadInt(root, "expires_in", 3600);
        return new IdentityTokens(
            ReadString(root, "id_token"),
            ReadString(root, "refresh_token") is { Length: > 0 } rotated ? rotated : refreshToken,
            ReadString(root, "user_id"),
            knownEmail,
            knownVerified,
            DateTimeOffset.UtcNow.AddSeconds(expiresIn));
    }

    private async Task<JsonElement> PostAsync(string path, object payload, CancellationToken ct)
    {
        var url = $"{_config.IdentityToolkitBaseUrl}/{path}?key={Uri.EscapeDataString(Key)}";
        using var content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json");
        var body = await SendAsync(url, content, ct).ConfigureAwait(false);

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.Clone();
    }

    private async Task<string> SendAsync(string url, HttpContent content, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct)
            .ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw BuildException(body, response.StatusCode);
        }

        return body;
    }

    private static SyncAuthException BuildException(string body, HttpStatusCode status)
    {
        var code = string.Empty;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var error))
            {
                if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var message))
                {
                    code = message.GetString() ?? string.Empty;
                }
                else if (error.ValueKind == JsonValueKind.String)
                {
                    code = error.GetString() ?? string.Empty;
                }
            }
        }
        catch (JsonException)
        {
            // Non-JSON error pages (proxy, emulator restart) fall through to the status text.
        }

        return new SyncAuthException(code, DescribeError(code, status));
    }

    /// <summary>Friendly text for the error codes Identity Toolkit documents.</summary>
    public static string DescribeError(string code, HttpStatusCode status)
    {
        // Codes occasionally arrive decorated ("WEAK_PASSWORD : Password should be at least 6 ...").
        var head = code.Split(' ', 2)[0];

        return head switch
        {
            "EMAIL_EXISTS" => "An account with this email already exists. Sign in instead, or use the method you signed up with first.",
            "EMAIL_NOT_FOUND" => "No account uses this email address.",
            "INVALID_PASSWORD" or "INVALID_LOGIN_CREDENTIALS" => "Wrong email or password.",
            "INVALID_EMAIL" => "That email address is not valid.",
            "MISSING_PASSWORD" => "Enter your password.",
            "WEAK_PASSWORD" => "Choose a stronger password (at least 10 characters, not a common one).",
            "TOO_MANY_ATTEMPTS_TRY_LATER" => "Too many attempts. Wait a few minutes and try again.",
            "USER_DISABLED" => "This account has been disabled.",
            "OPERATION_NOT_ALLOWED" => "Email/password sign-in is not enabled for this Firebase project.",
            "INVALID_ID_TOKEN" or "INVALID_IDP_RESPONSE" => "The sign-in session is no longer valid. Sign in again.",
            "INVALID_REFRESH_TOKEN" or "TOKEN_EXPIRED" => "The saved session expired. Sign in again.",
            "CREDENTIAL_TOO_OLD_LOGIN_AGAIN" => "For security, sign in again before deleting the account.",
            "API_KEY_INVALID" or "API key not valid. Please pass a valid API key." => "The Firebase API key in sync.config.json is not valid.",
            "FEDERATED_USER_ID_ALREADY_LINKED" or "EMAIL_EXISTS_OTHER_PROVIDER" =>
                "This email is registered with a different sign-in method. Sign in with the method you used first.",
            _ => status switch
            {
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => "Firebase refused the request. Check the API key and that the sign-in method is enabled.",
                HttpStatusCode.TooManyRequests => "Too many requests. Wait a moment and try again.",
                _ when !string.IsNullOrEmpty(code) => $"Sign-in failed ({code}).",
                _ => "Could not reach Firebase. Check your internet connection and try again.",
            },
        };
    }

    private static IdentityTokens ReadTokens(JsonElement root, string fallbackEmail, bool emailVerified)
    {
        var expiresIn = ReadInt(root, "expiresIn", 3600);
        return new IdentityTokens(
            ReadString(root, "idToken"),
            ReadString(root, "refreshToken"),
            ReadString(root, "localId"),
            ReadString(root, "email") is { Length: > 0 } email ? email : fallbackEmail,
            emailVerified || ReadBool(root, "emailVerified"),
            DateTimeOffset.UtcNow.AddSeconds(expiresIn));
    }

    private static string ReadString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static bool ReadBool(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) &&
           (value.ValueKind == JsonValueKind.True || (value.ValueKind == JsonValueKind.String && bool.TryParse(value.GetString(), out var parsed) && parsed));

    private static int ReadInt(JsonElement element, string name, int fallback)
    {
        if (!element.TryGetProperty(name, out var value)) return fallback;
        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt32(out var number) => number,
            JsonValueKind.String when int.TryParse(value.GetString(), out var parsed) => parsed,
            _ => fallback,
        };
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }
}
