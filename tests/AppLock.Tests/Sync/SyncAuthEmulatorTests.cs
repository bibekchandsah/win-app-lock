using AppLock.Models;
using AppLock.Sync.Auth;

namespace AppLock.Tests.Sync;

/// <summary>
/// Runs the Identity Toolkit client against the Firebase Auth emulator. It is skipped (passes
/// without doing anything) unless APPLOCK_SYNC_AUTH_EMULATOR="host:port" is set, which the
/// documented command does:
///
///   cd firebase
///   npx firebase --config firebase.json emulators:exec --only auth --project demo-applock \
///     "APPLOCK_SYNC_AUTH_EMULATOR=127.0.0.1:9099 dotnet test ../tests/AppLock.Tests --filter FullyQualifiedName~SyncAuthEmulator"
/// </summary>
public sealed class SyncAuthEmulatorTests
{
    private static SyncConfig? EmulatorConfig()
    {
        var host = Environment.GetEnvironmentVariable("APPLOCK_SYNC_AUTH_EMULATOR");
        if (string.IsNullOrWhiteSpace(host)) return null;

        var parts = host.Split(':', 2, StringSplitOptions.TrimEntries);
        if (parts.Length != 2 || !int.TryParse(parts[1], out var port)) return null;

        return new SyncConfig
        {
            ProjectId = "demo-applock",
            ApiKey = "demo-applock",
            UseEmulator = true,
            EmulatorHost = parts[0],
            AuthEmulatorPort = port,
        };
    }

    [Fact]
    public async Task Sign_up_lookup_verification_request_and_delete_work_against_the_emulator()
    {
        var config = EmulatorConfig();
        if (config is null) return;

        using var client = new IdentityToolkitClient(config);

        var email = $"sync-test-{Guid.NewGuid():N}@example.com";
        const string password = "Str0ng-Sync-Pass-9";

        var signUp = await client.SignUpAsync(email, password);
        Assert.False(string.IsNullOrEmpty(signUp.IdToken));
        Assert.False(string.IsNullOrEmpty(signUp.RefreshToken));
        Assert.Equal(email, signUp.Email);

        var account = await client.LookupAsync(signUp.IdToken);
        Assert.Equal(email, account.Email);
        Assert.False(account.EmailVerified);

        // The emulator accepts the VERIFY_EMAIL request; the page polls the verified flag.
        await client.SendVerificationEmailAsync(signUp.IdToken);

        var signIn = await client.SignInWithPasswordAsync(email, password);
        Assert.Equal(account.Uid, signIn.Uid);

        var refreshed = await client.RefreshAsync(signIn.RefreshToken, email, account.EmailVerified);
        Assert.False(string.IsNullOrEmpty(refreshed.IdToken));

        await client.DeleteAccountAsync(signIn.IdToken);
        await Assert.ThrowsAsync<SyncAuthException>(() => client.LookupAsync(signIn.IdToken));
    }

    [Fact]
    public async Task Wrong_password_is_rejected_by_the_emulator()
    {
        var config = EmulatorConfig();
        if (config is null) return;

        using var client = new IdentityToolkitClient(config);
        var email = $"sync-test-{Guid.NewGuid():N}@example.com";

        await client.SignUpAsync(email, "Str0ng-Sync-Pass-9");

        var exception = await Assert.ThrowsAsync<SyncAuthException>(
            () => client.SignInWithPasswordAsync(email, "Wr0ng-Sync-Pass-9"));
        Assert.Contains(exception.Code, new[] { "INVALID_LOGIN_CREDENTIALS", "INVALID_PASSWORD", "EMAIL_NOT_FOUND" });
    }
}
