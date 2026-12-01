using AppLock.Models;

namespace AppLock.Sync.Auth;

/// <summary>
/// The PC's Firebase session. It keeps the ID token in memory, persists only the refresh token
/// through <see cref="SyncTokenStore"/> (DPAPI), refreshes a few minutes before expiry, and raises
/// <see cref="StateChanged"/> so the Others card and the Sync page stay in step.
/// </summary>
public sealed class SyncAuthService
{
    private static readonly TimeSpan s_refreshMargin = TimeSpan.FromMinutes(5);

    private readonly SyncConfig _config;
    private readonly IdentityToolkitClient _client;
    private readonly SyncTokenStore _store;
    private readonly Action<bool, string, string>? _persistDisplay;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private string? _idToken;
    private DateTimeOffset _idTokenExpiresAt = DateTimeOffset.MinValue;
    private string? _refreshToken;

    public SyncAuthService(
        SyncConfig config,
        SyncTokenStore? store = null,
        IdentityToolkitClient? client = null,
        Action<bool, string, string>? persistDisplay = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _store = store ?? new SyncTokenStore();
        _client = client ?? new IdentityToolkitClient(config);
        _persistDisplay = persistDisplay;

        LoadStoredSession();
    }

    public SyncConfig Config => _config;

    /// <summary>Null when signed out.</summary>
    public SyncAccountInfo? Account { get; private set; }

    public bool IsSignedIn => Account is not null;

    public bool NeedsEmailVerification => Account is { EmailVerified: false };

    /// <summary>True once the email is verified; nothing remote is allowed before that.</summary>
    public bool CanSync => Account is { EmailVerified: true };

    /// <summary>Last non-fatal problem (offline refresh, popup closed, ...), for the page to show.</summary>
    public string LastError { get; private set; } = string.Empty;

    public event EventHandler? StateChanged;

    /// <summary>
    /// Reads the DPAPI blob synchronously so the card can show the stored account before any
    /// network call. Never throws.
    /// </summary>
    public void LoadStoredSession()
    {
        var stored = _store.Load();
        if (stored is null) return;

        _refreshToken = stored.RefreshToken;
        Account = new SyncAccountInfo(stored.Uid, stored.Email, stored.EmailVerified);
    }

    public async Task SignInAsync(string email, string password, CancellationToken ct = default)
    {
        var tokens = await _client.SignInWithPasswordAsync(email.Trim(), password, ct).ConfigureAwait(false);
        ApplySession(tokens);
    }

    public async Task CreateAccountAsync(string email, string password, CancellationToken ct = default)
    {
        var policy = SyncPasswordPolicy.Check(password);
        if (!policy.IsAcceptable)
        {
            throw new SyncAuthException("LOCAL_WEAK_PASSWORD", policy.Message);
        }

        var tokens = await _client.SignUpAsync(email.Trim(), password, ct).ConfigureAwait(false);
        ApplySession(tokens);
    }

    public async Task SignInWithGoogleAsync(CancellationToken ct = default)
    {
        var google = new GoogleLoopbackAuth();
        var authorization = await google.AuthorizeAsync(_config, ct).ConfigureAwait(false);
        if (!authorization.Ok)
        {
            throw new SyncAuthException("GOOGLE_SIGN_IN_FAILED", authorization.Error);
        }

        var tokens = await _client.SignInWithIdpAsync(authorization.IdToken, ct).ConfigureAwait(false);
        ApplySession(tokens);
    }

    /// <summary>Refreshes on demand and re-reads the account (this is also how verification is polled).</summary>
    public async Task<SyncAccountInfo?> RefreshAccountAsync(CancellationToken ct = default)
    {
        if (!IsSignedIn) return null;

        var account = await _client.LookupAsync(await GetIdTokenAsync(ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        Account = account;
        PersistSession(account);
        RaiseStateChanged();
        return account;
    }

    public async Task ResendVerificationEmailAsync(CancellationToken ct = default)
    {
        if (Account is null) throw new SyncAuthException("NOT_SIGNED_IN", "Sign in first.");
        if (Account.EmailVerified) return;

        await _client.SendVerificationEmailAsync(await GetIdTokenAsync(ct).ConfigureAwait(false), ct)
            .ConfigureAwait(false);
    }

    public Task SendPasswordResetAsync(string email, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(email))
        {
            throw new SyncAuthException("MISSING_EMAIL", "Enter your email address first.");
        }

        return _client.SendPasswordResetAsync(email.Trim(), ct);
    }

    /// <summary>
    /// Signs out locally. This only removes access, so the spec deliberately lets it happen
    /// without an AppLock password.
    /// </summary>
    public Task SignOutAsync()
    {
        _idToken = null;
        _idTokenExpiresAt = DateTimeOffset.MinValue;
        _refreshToken = null;
        Account = null;
        LastError = string.Empty;

        _store.Clear();
        PersistDisplayName(string.Empty, string.Empty, signedIn: false);
        RaiseStateChanged();

        return Task.CompletedTask;
    }

    /// <summary>
    /// Deletes the Firebase account itself (`accounts:delete`). Cloud data removal is part of the
    /// later milestones; this milestone removes the session and the account.
    /// </summary>
    public async Task DeleteAccountAsync(CancellationToken ct = default)
    {
        if (Account is null)
        {
            await SignOutAsync().ConfigureAwait(false);
            return;
        }

        var token = await GetIdTokenAsync(ct).ConfigureAwait(false);
        await _client.DeleteAccountAsync(token, ct).ConfigureAwait(false);
        await SignOutAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// A valid ID token for REST calls. Refreshes when it is missing, close to expiry, or when the
    /// server rejects the old one (callers retry once on INVALID_ID_TOKEN).
    /// </summary>
    public async Task<string> GetIdTokenAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_idToken is not null && _idTokenExpiresAt - s_refreshMargin > DateTimeOffset.UtcNow)
            {
                return _idToken;
            }

            if (string.IsNullOrEmpty(_refreshToken))
            {
                throw new SyncAuthException("NOT_SIGNED_IN", "Sign in to your account first.");
            }

            try
            {
                var tokens = await _client.RefreshAsync(
                    _refreshToken,
                    Account?.Email ?? string.Empty,
                    Account?.EmailVerified ?? false,
                    ct).ConfigureAwait(false);

                _idToken = tokens.IdToken;
                _idTokenExpiresAt = tokens.ExpiresAtUtc;
                _refreshToken = tokens.RefreshToken;
                return _idToken;
            }
            catch (SyncAuthException ex) when (ex.Code is "INVALID_REFRESH_TOKEN" or "TOKEN_EXPIRED" or "USER_NOT_FOUND")
            {
                // The session is genuinely gone: stop pretending we are signed in.
                await SignOutAsync().ConfigureAwait(false);
                LastError = ex.Message;
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Forces a refresh after Firebase rejected a token that still looked valid locally: a revoked
    /// session, an early expiry, or a clock that drifted far enough to age the token early. The plan
    /// was that callers retry once on INVALID_ID_TOKEN; this is the half that makes that possible.
    /// </summary>
    public async Task RefreshIdTokenAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _idToken = null;
            _idTokenExpiresAt = DateTimeOffset.MinValue;
        }
        finally
        {
            _gate.Release();
        }

        await GetIdTokenAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Best effort after startup: refresh and re-read the account without blocking the UI.</summary>
    public async Task<bool> TryRestoreSessionAsync(CancellationToken ct = default)
    {
        if (!IsSignedIn)
        {
            LoadStoredSession();
            if (!IsSignedIn) return false;
        }

        try
        {
            await GetIdTokenAsync(ct).ConfigureAwait(false);
            await RefreshAccountAsync(ct).ConfigureAwait(false);
            LastError = string.Empty;
            return true;
        }
        catch (SyncAuthException ex)
        {
            LastError = ex.Message;
            RaiseStateChanged();
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            LastError = "Could not reach Firebase. The saved account is shown, but Sync needs a connection.";
            RaiseStateChanged();
            return false;
        }
    }

    private void ApplySession(IdentityTokens tokens)
    {
        _idToken = tokens.IdToken;
        _idTokenExpiresAt = tokens.ExpiresAtUtc;
        _refreshToken = tokens.RefreshToken;

        var account = new SyncAccountInfo(tokens.Uid, tokens.Email, tokens.EmailVerified);
        Account = account;
        LastError = string.Empty;

        PersistSession(account);
        RaiseStateChanged();
    }

    private void PersistSession(SyncAccountInfo account)
    {
        if (!string.IsNullOrEmpty(_refreshToken))
        {
            _store.Save(new SyncStoredSession
            {
                Uid = account.Uid,
                Email = account.Email,
                EmailVerified = account.EmailVerified,
                RefreshToken = _refreshToken,
            });
        }

        PersistDisplayName(account.Email, account.Uid, signedIn: true);
    }

    private void PersistDisplayName(string email, string uid, bool signedIn)
    {
        try
        {
            _persistDisplay?.Invoke(signedIn, email, uid);
        }
        catch
        {
            // The DPAPI store is authoritative; the settings copy is only a display cache.
        }
    }

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);
}
