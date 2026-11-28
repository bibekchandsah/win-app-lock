using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AppLock.Models;

namespace AppLock.Sync.Auth;

/// <summary>PKCE (RFC 7636) helpers; S256 only.</summary>
public static class GooglePkce
{
    public static string CreateCodeVerifier()
        => Base64Url.Encode(RandomNumberGenerator.GetBytes(32));

    /// <summary>S256 challenge. The RFC's own test vector is covered by the unit tests.</summary>
    public static string CreateCodeChallenge(string verifier)
        => Base64Url.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));

    public static string CreateRandomToken(int bytes = 16)
        => Base64Url.Encode(RandomNumberGenerator.GetBytes(bytes));
}

/// <summary>Decodes and validates the query the loopback listener receives.</summary>
public static class GoogleRedirect
{
    public static Dictionary<string, string> ParseQuery(string? query)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrEmpty(query)) return result;

        foreach (var pair in query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=');
            var name = separator < 0 ? pair : pair[..separator];
            var value = separator < 0 ? string.Empty : pair[(separator + 1)..];
            result[Uri.UnescapeDataString(name.Replace('+', ' '))] =
                Uri.UnescapeDataString(value.Replace('+', ' '));
        }

        return result;
    }

    /// <summary>Returns the authorization code, or an error message. State must match exactly.</summary>
    public static (string? Code, string? Error) ReadResult(string? query, string expectedState)
    {
        var values = ParseQuery(query);

        if (values.TryGetValue("error", out var error))
        {
            var description = values.TryGetValue("error_description", out var d) ? $" ({d})" : string.Empty;
            return (null, error == "access_denied"
                ? "Google sign-in was cancelled."
                : $"Google sign-in failed: {error}{description}");
        }

        if (!values.TryGetValue("state", out var state) || state != expectedState)
        {
            return (null, "Google sign-in was rejected because the state did not match. Try again.");
        }

        return values.TryGetValue("code", out var code) && !string.IsNullOrEmpty(code)
            ? (code, null)
            : (null, "Google did not return an authorization code. Try again.");
    }
}

/// <summary>
/// Checks the Google ID token that the token endpoint returned. Its signature does not need
/// separate verification here: it arrived over TLS directly from Google in exchange for our
/// one-time code and PKCE verifier. The nonce/audience/issuer/expiry checks are what stop a
/// token meant for someone else from being accepted.
/// </summary>
public static class GoogleIdTokenInspector
{
    public static string? Validate(string? idToken, string expectedNonce, string expectedAudience, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(idToken)) return "Google did not return an ID token.";

        var parts = idToken.Split('.');
        if (parts.Length != 3) return "Google returned a malformed ID token.";

        JsonElement payload;
        try
        {
            payload = JsonSerializer.Deserialize<JsonElement>(Base64Url.DecodeToString(parts[1]));
        }
        catch (Exception)
        {
            return "Google returned a malformed ID token.";
        }

        var nonce = payload.TryGetProperty("nonce", out var n) ? n.GetString() : null;
        if (!string.Equals(nonce, expectedNonce, StringComparison.Ordinal))
        {
            return "Google returned a token that was not requested by this sign-in. Try again.";
        }

        if (!AudienceMatches(payload, expectedAudience))
        {
            return "Google returned a token for a different application.";
        }

        var issuer = payload.TryGetProperty("iss", out var iss) ? iss.GetString() : null;
        if (issuer is not ("accounts.google.com" or "https://accounts.google.com"))
        {
            return "Google returned a token from an unexpected issuer.";
        }

        var expiry = payload.TryGetProperty("exp", out var exp) && exp.TryGetInt64(out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : DateTimeOffset.MinValue;

        if (expiry <= now)
        {
            return "Google returned an expired token. Try again.";
        }

        return null;
    }

    private static bool AudienceMatches(JsonElement payload, string expectedAudience)
    {
        if (!payload.TryGetProperty("aud", out var audience)) return false;

        if (audience.ValueKind == JsonValueKind.String)
        {
            return audience.GetString() == expectedAudience;
        }

        if (audience.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in audience.EnumerateArray())
            {
                if (item.GetString() == expectedAudience) return true;
            }
        }

        return false;
    }
}

public sealed record GoogleAuthorizationResult(bool Ok, string IdToken, string Error)
{
    public static GoogleAuthorizationResult Success(string idToken) => new(true, idToken, string.Empty);
    public static GoogleAuthorizationResult Failure(string error) => new(false, string.Empty, error);
}

/// <summary>
/// Google's installed-app flow in the system browser: a loopback listener on 127.0.0.1 only,
/// PKCE S256, random state and nonce, one request, three-minute timeout, then the listener is
/// closed. Never an embedded webview (Google blocks those).
/// </summary>
public sealed class GoogleLoopbackAuth
{
    public const string AuthorizeEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";
    public const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string Scopes = "openid email profile";

    private readonly HttpClient _http;
    private readonly Func<string, bool> _openBrowser;

    public GoogleLoopbackAuth(HttpClient? http = null, Func<string, bool>? openBrowser = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        _openBrowser = openBrowser ?? OpenInSystemBrowser;
    }

    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(3);

    public async Task<GoogleAuthorizationResult> AuthorizeAsync(SyncConfig config, CancellationToken ct = default)
    {
        if (!config.GoogleSignInAvailable)
        {
            return GoogleAuthorizationResult.Failure(
                "Google sign-in is not configured. Add GoogleClientId and GoogleClientSecret to sync.config.json.");
        }

        var verifier = GooglePkce.CreateCodeVerifier();
        var challenge = GooglePkce.CreateCodeChallenge(verifier);
        var state = GooglePkce.CreateRandomToken();
        var nonce = GooglePkce.CreateRandomToken();

        var listener = TryStartListener(out var redirectUri);
        if (listener is null)
        {
            return GoogleAuthorizationResult.Failure("Could not start the local sign-in listener. Try again.");
        }

        using (listener)
        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
        {
            timeout.CancelAfter(Timeout);

            var authorizeUrl =
                $"{AuthorizeEndpoint}?client_id={Uri.EscapeDataString(config.GoogleClientId)}" +
                $"&redirect_uri={Uri.EscapeDataString(redirectUri)}" +
                "&response_type=code" +
                $"&scope={Uri.EscapeDataString(Scopes)}" +
                $"&state={Uri.EscapeDataString(state)}" +
                $"&nonce={Uri.EscapeDataString(nonce)}" +
                $"&code_challenge={Uri.EscapeDataString(challenge)}" +
                "&code_challenge_method=S256" +
                "&access_type=offline" +
                "&prompt=select_account";

            try
            {
                _openBrowser(authorizeUrl);
            }
            catch (Exception ex)
            {
                return GoogleAuthorizationResult.Failure($"Could not open the browser: {ex.Message}");
            }

            HttpListenerContext context;
            try
            {
                var accept = listener.GetContextAsync();
                var completed = await Task.WhenAny(accept, Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, timeout.Token))
                    .ConfigureAwait(false);

                if (completed != accept)
                {
                    return GoogleAuthorizationResult.Failure(
                        "Google sign-in timed out. Start it again from AppLock.");
                }

                timeout.Token.ThrowIfCancellationRequested();
                context = await accept.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return GoogleAuthorizationResult.Failure("Google sign-in timed out. Start it again from AppLock.");
            }
            catch (HttpListenerException)
            {
                return GoogleAuthorizationResult.Failure("The local sign-in listener stopped unexpectedly. Try again.");
            }

            var (code, error) = GoogleRedirect.ReadResult(context.Request.Url?.Query, state);
            WriteBrowserResponse(context.Response, error is null, error);

            if (code is null)
            {
                return GoogleAuthorizationResult.Failure(error ?? "Google sign-in did not complete.");
            }

            return await ExchangeCodeAsync(config, code, verifier, redirectUri, nonce, ct).ConfigureAwait(false);
        }
    }

    private async Task<GoogleAuthorizationResult> ExchangeCodeAsync(
        SyncConfig config,
        string code,
        string verifier,
        string redirectUri,
        string nonce,
        CancellationToken ct)
    {
        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["code"] = code,
                ["client_id"] = config.GoogleClientId,
                ["client_secret"] = config.GoogleClientSecret,
                ["code_verifier"] = verifier,
                ["grant_type"] = "authorization_code",
                ["redirect_uri"] = redirectUri,
            });

            using var response = await _http.PostAsync(TokenEndpoint, content, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return GoogleAuthorizationResult.Failure(
                    "Google refused the sign-in. Check that the Desktop OAuth client is configured for this app.");
            }

            using var doc = JsonDocument.Parse(body);
            var idToken = doc.RootElement.TryGetProperty("id_token", out var value) ? value.GetString() : null;

            var validation = GoogleIdTokenInspector.Validate(idToken, nonce, config.GoogleClientId, DateTimeOffset.UtcNow);
            return validation is null
                ? GoogleAuthorizationResult.Success(idToken!)
                : GoogleAuthorizationResult.Failure(validation);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            return GoogleAuthorizationResult.Failure($"Could not finish Google sign-in: {ex.Message}");
        }
    }

    /// <summary>Binds a loopback-only listener on a free port; retries a few times if the port races.</summary>
    private static HttpListener? TryStartListener(out string redirectUri)
    {
        redirectUri = string.Empty;

        for (int attempt = 0; attempt < 4; attempt++)
        {
            int port;
            try
            {
                var probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                port = ((IPEndPoint)probe.LocalEndpoint).Port;
                probe.Stop();
            }
            catch (SocketException)
            {
                continue;
            }

            var listener = new HttpListener();
            listener.Prefixes.Add($"http://127.0.0.1:{port}/");

            try
            {
                listener.Start();
                redirectUri = $"http://127.0.0.1:{port}/";
                return listener;
            }
            catch (HttpListenerException)
            {
                listener.Close();
            }
        }

        return null;
    }

    private static void WriteBrowserResponse(HttpListenerResponse response, bool success, string? error)
    {
        try
        {
            var title = success ? "AppLock Sync" : "AppLock Sync";
            var message = success
                ? "Signed in. You can close this tab and return to AppLock."
                : WebUtility.HtmlEncode(error ?? "Sign-in did not complete.") + " Return to AppLock and try again.";

            // Plain HTML with no scripts: nothing here is attacker-controlled except the escaped message.
            var html = "<!doctype html><html lang=\"en\"><head><meta charset=\"utf-8\">" +
                       $"<title>{title}</title>" +
                       "<style>body{font-family:Segoe UI,system-ui,sans-serif;background:#111418;color:#f2f4f7;" +
                       "display:grid;place-items:center;height:100vh;margin:0}main{max-width:34ch;text-align:center}" +
                       "h1{font-size:20px;font-weight:600;margin:0 0 8px}p{margin:0;color:#b6bdc7;line-height:1.5}</style>" +
                       $"</head><body><main><h1>{title}</h1><p>{message}</p></main></body></html>";

            var bytes = Encoding.UTF8.GetBytes(html);
            response.StatusCode = 200;
            response.ContentType = "text/html; charset=utf-8";
            response.Headers["Cache-Control"] = "no-store";
            response.Headers["Referrer-Policy"] = "no-referrer";
            response.ContentLength64 = bytes.Length;
            response.OutputStream.Write(bytes);
            response.OutputStream.Close();
        }
        catch
        {
            // The browser may have closed the tab first; nothing to do.
        }
    }

    private static bool OpenInSystemBrowser(string url)
    {
        Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        return true;
    }
}

internal static class Base64Url
{
    public static string Encode(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] Decode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded += (padded.Length % 4) switch
        {
            2 => "==",
            3 => "=",
            _ => string.Empty,
        };
        return Convert.FromBase64String(padded);
    }

    public static string DecodeToString(string value) => Encoding.UTF8.GetString(Decode(value));
}
