using System.Net;
using System.Text;
using System.Text.Json;
using AppLock.Models;
using AppLock.Sync.Auth;

namespace AppLock.Tests.Sync;

/// <summary>
/// Tests for the milestone-1 auth core: password policy, Identity Toolkit request/response
/// handling, DPAPI token storage (with a fake protector), PKCE, the OAuth redirect checks and the
/// Google ID-token checks. No network is used; the emulator test lives in its own file.
/// </summary>
public sealed class SyncAuthCoreTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "applock-sync-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Temp cleanup is best effort.
        }
    }

    private static SyncConfig EmulatorConfig() => new()
    {
        ProjectId = "demo-applock",
        ApiKey = "test-key",
        UseEmulator = true,
        EmulatorHost = "127.0.0.1",
        AuthEmulatorPort = 9099,
    };

    private static HttpResponseMessage Json(HttpStatusCode status, string body)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    // ---------------------------------------------------------------- password policy

    [Theory]
    [InlineData("short")]
    [InlineData("123456789")]
    public void Password_policy_rejects_short_passwords(string password)
    {
        var result = SyncPasswordPolicy.Check(password);
        Assert.False(result.IsAcceptable);
        Assert.Contains("10", result.Message);
    }

    [Fact]
    public void Password_policy_asks_for_a_password_when_empty()
    {
        var result = SyncPasswordPolicy.Check(string.Empty);
        Assert.False(result.IsAcceptable);
        Assert.Contains("Enter a password", result.Message);
    }

    [Theory]
    [InlineData("password123")]
    [InlineData("PASSWORD123")]
    [InlineData("aaaaaaaaaaaa")]
    public void Password_policy_rejects_common_or_repeated_passwords(string password)
    {
        var result = SyncPasswordPolicy.Check(password);
        Assert.False(result.IsAcceptable);
        Assert.Contains("common", result.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Password_policy_accepts_a_long_mixed_password_and_scores_it()
    {
        const string password = "Tr0ub4dor&3xyz";

        var result = SyncPasswordPolicy.Check(password);
        Assert.True(result.IsAcceptable);
        Assert.Equal(string.Empty, result.Message);
        Assert.InRange(result.Strength, 3, 4);
        Assert.True(SyncPasswordPolicy.Strength(password) > SyncPasswordPolicy.Strength("abcdefghij"));
    }

    // ---------------------------------------------------------------- error mapping

    [Theory]
    [InlineData("EMAIL_EXISTS", "already exists")]
    [InlineData("INVALID_LOGIN_CREDENTIALS", "Wrong email or password")]
    [InlineData("INVALID_PASSWORD", "Wrong email or password")]
    [InlineData("TOO_MANY_ATTEMPTS_TRY_LATER", "Too many attempts")]
    [InlineData("USER_DISABLED", "disabled")]
    [InlineData("TOKEN_EXPIRED", "expired")]
    public void Identity_errors_map_to_friendly_text(string code, string expectedFragment)
    {
        var message = IdentityToolkitClient.DescribeError(code, HttpStatusCode.BadRequest);
        Assert.Contains(expectedFragment, message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(code, message);
    }

    [Fact]
    public void Weak_password_code_with_a_suffix_still_maps()
    {
        var message = IdentityToolkitClient.DescribeError(
            "WEAK_PASSWORD : Password should be at least 6 characters",
            HttpStatusCode.BadRequest);

        Assert.Contains("stronger password", message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Unknown_codes_keep_the_code_so_it_can_be_reported()
    {
        var message = IdentityToolkitClient.DescribeError("SOMETHING_NEW", HttpStatusCode.BadRequest);
        Assert.Contains("SOMETHING_NEW", message);
    }

    [Fact]
    public void Network_style_failure_without_a_code_mentions_the_connection()
    {
        var message = IdentityToolkitClient.DescribeError(string.Empty, HttpStatusCode.ServiceUnavailable);
        Assert.Contains("connection", message, StringComparison.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- Identity Toolkit wire format

    [Fact]
    public async Task Sign_in_posts_the_documented_payload_and_parses_the_session()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, """
            {
              "idToken": "id-token",
              "refreshToken": "refresh-token",
              "expiresIn": "3600",
              "localId": "uid-1",
              "email": "user@example.com",
              "registered": true
            }
            """));

        using var client = new IdentityToolkitClient(EmulatorConfig(), new HttpClient(handler));
        var tokens = await client.SignInWithPasswordAsync("user@example.com", "correct horse battery staple");

        Assert.Equal("id-token", tokens.IdToken);
        Assert.Equal("refresh-token", tokens.RefreshToken);
        Assert.Equal("uid-1", tokens.Uid);
        Assert.Equal("user@example.com", tokens.Email);
        Assert.False(tokens.EmailVerified);
        Assert.True(tokens.ExpiresAtUtc > DateTimeOffset.UtcNow.AddMinutes(50));

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Contains("/identitytoolkit.googleapis.com/v1/accounts:signInWithPassword", request.RequestUri!.ToString());
        Assert.Contains("key=test-key", request.RequestUri.Query);

        using var body = JsonDocument.Parse(handler.Bodies[0]);
        Assert.Equal("user@example.com", body.RootElement.GetProperty("email").GetString());
        Assert.True(body.RootElement.GetProperty("returnSecureToken").GetBoolean());
    }

    [Fact]
    public async Task Error_responses_become_SyncAuthException_with_the_server_code()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.BadRequest, """
            { "error": { "code": 400, "message": "EMAIL_EXISTS", "status": "INVALID_ARGUMENT" } }
            """));

        using var client = new IdentityToolkitClient(EmulatorConfig(), new HttpClient(handler));
        var exception = await Assert.ThrowsAsync<SyncAuthException>(
            () => client.SignUpAsync("user@example.com", "a-long-password-1"));

        Assert.Equal("EMAIL_EXISTS", exception.Code);
        Assert.Contains("already exists", exception.Message);
    }

    [Fact]
    public async Task Lookup_reads_the_verified_flag()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, """
            { "users": [ { "localId": "uid-1", "email": "user@example.com", "emailVerified": false } ] }
            """));

        using var client = new IdentityToolkitClient(EmulatorConfig(), new HttpClient(handler));
        var account = await client.LookupAsync("id-token");

        Assert.Equal("uid-1", account.Uid);
        Assert.False(account.EmailVerified);

        using var body = JsonDocument.Parse(handler.Bodies[0]);
        Assert.Equal("id-token", body.RootElement.GetProperty("idToken").GetString());
    }

    [Fact]
    public async Task Lookup_without_users_is_a_user_not_found_error()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, """{ "users": [] }"""));
        using var client = new IdentityToolkitClient(EmulatorConfig(), new HttpClient(handler));

        var exception = await Assert.ThrowsAsync<SyncAuthException>(() => client.LookupAsync("id-token"));
        Assert.Equal("USER_NOT_FOUND", exception.Code);
    }

    [Fact]
    public async Task Refresh_uses_the_securetoken_grant_and_keeps_a_rotated_token()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, """
            { "id_token": "new-id", "refresh_token": "rotated", "expires_in": "3600", "user_id": "uid-1" }
            """));

        using var client = new IdentityToolkitClient(EmulatorConfig(), new HttpClient(handler));
        var tokens = await client.RefreshAsync("old-refresh", "user@example.com", knownVerified: true);

        Assert.Equal("new-id", tokens.IdToken);
        Assert.Equal("rotated", tokens.RefreshToken);
        Assert.Equal("user@example.com", tokens.Email);
        Assert.True(tokens.EmailVerified);
        Assert.Contains("/securetoken.googleapis.com/v1/token", handler.Requests[0].RequestUri!.ToString());
        Assert.Contains("grant_type=refresh_token", handler.Bodies[0]);
    }

    // ---------------------------------------------------------------- token store

    [Fact]
    public void Token_store_round_trips_and_clears()
    {
        var store = new SyncTokenStore(_tempDir, new XorProtector());
        store.Save(new SyncStoredSession
        {
            Uid = "uid-1",
            Email = "user@example.com",
            EmailVerified = true,
            RefreshToken = "refresh-token",
        });

        var loaded = store.Load();
        Assert.NotNull(loaded);
        Assert.Equal("refresh-token", loaded!.RefreshToken);
        Assert.True(loaded.EmailVerified);

        // The blob must not contain the token in plain text.
        var raw = File.ReadAllBytes(store.FilePath);
        Assert.True(raw.AsSpan().IndexOf(Encoding.UTF8.GetBytes("refresh-token")) < 0,
            "the protected blob must not contain the refresh token in plain text");

        store.Clear();
        Assert.Null(store.Load());
        Assert.False(File.Exists(store.FilePath));
    }

    [Fact]
    public void Tampered_token_blob_reads_as_signed_out()
    {
        var store = new SyncTokenStore(_tempDir, new XorProtector());
        store.Save(new SyncStoredSession { Uid = "uid-1", Email = "a@b.c", RefreshToken = "t" });

        File.WriteAllBytes(store.FilePath, new byte[] { 1, 2, 3, 4, 5 });
        Assert.Null(store.Load());
    }

    [Fact]
    public void Token_store_without_anyfile_is_null()
    {
        var store = new SyncTokenStore(Path.Combine(_tempDir, "empty"), new XorProtector());
        Assert.Null(store.Load());
    }

    // ---------------------------------------------------------------- PKCE / OAuth helpers

    [Fact]
    public void Pkce_challenge_matches_the_RFC_7636_vector()
    {
        const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        const string expectedChallenge = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";

        Assert.Equal(expectedChallenge, GooglePkce.CreateCodeChallenge(verifier));
    }

    [Fact]
    public void Pkce_verifiers_are_random_and_url_safe()
    {
        var first = GooglePkce.CreateCodeVerifier();
        var second = GooglePkce.CreateCodeVerifier();

        Assert.NotEqual(first, second);
        Assert.InRange(first.Length, 43, 128);
        Assert.DoesNotContain('+', first);
        Assert.DoesNotContain('/', first);
        Assert.DoesNotContain('=', first);
    }

    [Fact]
    public void Redirect_accepts_a_matching_state_and_code()
    {
        var (code, error) = GoogleRedirect.ReadResult("?code=abc&state=xyz", "xyz");
        Assert.Null(error);
        Assert.Equal("abc", code);
    }

    [Fact]
    public void Redirect_rejects_a_mismatched_state()
    {
        var (code, error) = GoogleRedirect.ReadResult("?code=abc&state=other", "xyz");
        Assert.Null(code);
        Assert.Contains("state", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Redirect_surfaces_google_errors_and_cancellation()
    {
        var (_, denied) = GoogleRedirect.ReadResult("?error=access_denied&state=xyz", "xyz");
        Assert.Contains("cancelled", denied, StringComparison.OrdinalIgnoreCase);

        var (_, failed) = GoogleRedirect.ReadResult("?error=invalid_scope&error_description=Bad&state=xyz", "xyz");
        Assert.Contains("invalid_scope", failed);
    }

    [Fact]
    public void Redirect_rejects_a_missing_code()
    {
        var (code, error) = GoogleRedirect.ReadResult("?state=xyz", "xyz");
        Assert.Null(code);
        Assert.NotNull(error);
    }

    // ---------------------------------------------------------------- Google ID token checks

    [Fact]
    public void Google_id_token_must_carry_our_nonce_audience_and_issuer()
    {
        var now = DateTimeOffset.UtcNow;
        var good = FakeJwt(new
        {
            nonce = "nonce-1",
            aud = "client-id.apps.googleusercontent.com",
            iss = "https://accounts.google.com",
            exp = now.AddMinutes(5).ToUnixTimeSeconds(),
        });

        Assert.Null(GoogleIdTokenInspector.Validate(good, "nonce-1", "client-id.apps.googleusercontent.com", now));
        Assert.Contains("not requested", GoogleIdTokenInspector.Validate(good, "other", "client-id.apps.googleusercontent.com", now));
        Assert.Contains("different application", GoogleIdTokenInspector.Validate(good, "nonce-1", "someone-else", now));
    }

    [Fact]
    public void Google_id_token_expiry_and_shape_are_checked()
    {
        var now = DateTimeOffset.UtcNow;
        var expired = FakeJwt(new
        {
            nonce = "n",
            aud = "cid",
            iss = "accounts.google.com",
            exp = now.AddMinutes(-1).ToUnixTimeSeconds(),
        });

        Assert.Contains("expired", GoogleIdTokenInspector.Validate(expired, "n", "cid", now));
        Assert.Contains("malformed", GoogleIdTokenInspector.Validate("not-a-jwt", "n", "cid", now));
        Assert.Contains("did not return", GoogleIdTokenInspector.Validate(null, "n", "cid", now));
    }

    [Fact]
    public void Google_id_token_audience_may_be_an_array()
    {
        var now = DateTimeOffset.UtcNow;
        var token = FakeJwt(new
        {
            nonce = "n",
            aud = new[] { "other-client", "cid" },
            iss = "accounts.google.com",
            exp = now.AddMinutes(5).ToUnixTimeSeconds(),
        });

        Assert.Null(GoogleIdTokenInspector.Validate(token, "n", "cid", now));
    }

    // ---------------------------------------------------------------- SyncAuthService session handling

    [Fact]
    public async Task Signing_in_persists_the_refresh_token_and_raises_state_changes()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, """
            {
              "idToken": "id-token",
              "refreshToken": "refresh-token",
              "expiresIn": "3600",
              "localId": "uid-1",
              "email": "user@example.com"
            }
            """));

        var store = new SyncTokenStore(_tempDir, new XorProtector());
        var auth = new SyncAuthService(
            EmulatorConfig(),
            store,
            new IdentityToolkitClient(EmulatorConfig(), new HttpClient(handler)));

        int changes = 0;
        auth.StateChanged += (_, _) => changes++;

        await auth.SignInAsync("user@example.com", "a-long-password-1");

        Assert.True(auth.IsSignedIn);
        Assert.Equal("user@example.com", auth.Account!.Email);
        // A password sign-in starts unverified; nothing remote is allowed until the email is confirmed.
        Assert.True(auth.NeedsEmailVerification);
        Assert.False(auth.CanSync);
        Assert.Equal(1, changes);
        Assert.Equal("refresh-token", store.Load()!.RefreshToken);
    }

    [Fact]
    public async Task Signing_out_wipes_the_token_and_the_account()
    {
        var handler = new StubHandler(_ => Json(HttpStatusCode.OK, """
            { "idToken": "id-token", "refreshToken": "refresh-token", "expiresIn": "3600",
              "localId": "uid-1", "email": "user@example.com" }
            """));

        var store = new SyncTokenStore(_tempDir, new XorProtector());
        var auth = new SyncAuthService(
            EmulatorConfig(),
            store,
            new IdentityToolkitClient(EmulatorConfig(), new HttpClient(handler)));

        await auth.SignInAsync("user@example.com", "a-long-password-1");
        await auth.SignOutAsync();

        Assert.False(auth.IsSignedIn);
        Assert.Null(auth.Account);
        Assert.Null(store.Load());
        Assert.False(File.Exists(store.FilePath));
    }

    [Fact]
    public void A_restart_offers_the_saved_account_before_any_network_call()
    {
        var store = new SyncTokenStore(_tempDir, new XorProtector());
        store.Save(new SyncStoredSession
        {
            Uid = "uid-1",
            Email = "user@example.com",
            EmailVerified = true,
            RefreshToken = "refresh-token",
        });

        // A client whose handler throws proves the constructor does not touch the network.
        var auth = new SyncAuthService(
            EmulatorConfig(),
            store,
            new IdentityToolkitClient(EmulatorConfig(), new HttpClient(new ThrowingHandler())));

        Assert.True(auth.IsSignedIn);
        Assert.Equal("user@example.com", auth.Account!.Email);
    }

    [Fact]
    public async Task Deleting_the_account_clears_the_session_after_the_server_confirms()
    {
        var requests = new List<string>();
        var handler = new StubHandler(request =>
        {
            requests.Add(request.RequestUri!.ToString());
            return request.RequestUri!.ToString().Contains("accounts:delete")
                ? Json(HttpStatusCode.OK, "{}")
                : Json(HttpStatusCode.OK, """
                    { "idToken": "id-token", "refreshToken": "refresh-token", "expiresIn": "3600",
                      "localId": "uid-1", "email": "user@example.com", "emailVerified": true }
                    """);
        });

        var store = new SyncTokenStore(_tempDir, new XorProtector());
        var auth = new SyncAuthService(
            EmulatorConfig(),
            store,
            new IdentityToolkitClient(EmulatorConfig(), new HttpClient(handler)));

        await auth.SignInAsync("user@example.com", "a-long-password-1");
        await auth.DeleteAccountAsync();

        Assert.Contains(requests, uri => uri.Contains("accounts:delete"));
        Assert.False(auth.IsSignedIn);
        Assert.Null(store.Load());
    }

    // ---------------------------------------------------------------- helpers

    private static string FakeJwt(object payload)
    {
        string Encode(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var header = Encode("""{"alg":"RS256","typ":"JWT"}""");
        var body = Encode(JsonSerializer.Serialize(payload));
        return $"{header}.{body}.signature";
    }

    private sealed class XorProtector : ISecretProtector
    {
        public byte[] Protect(byte[] plain) => plain.Select(b => (byte)(b ^ 0x5A)).ToArray();
        public byte[] Unprotect(byte[] protectedBytes) => protectedBytes.Select(b => (byte)(b ^ 0x5A)).ToArray();
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;

        public List<HttpRequestMessage> Requests { get; } = new();
        public List<string> Bodies { get; } = new();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            Bodies.Add(request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken));
            return _responder(request);
        }
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => throw new InvalidOperationException("The constructor must not use the network.");
    }
}
