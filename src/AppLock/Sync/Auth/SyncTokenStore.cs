using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppLock.Sync.Auth;

/// <summary>Indirection over DPAPI so the store can be tested without touching real user keys.</summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] plain);
    byte[] Unprotect(byte[] protectedBytes);
}

/// <summary>DPAPI (CurrentUser) protection, the same primitive AppLock already uses elsewhere.</summary>
public sealed class DpapiSecretProtector : ISecretProtector
{
    // A fixed, non-secret label separates these blobs from other AppLock DPAPI data.
    private static readonly byte[] s_entropy = Encoding.UTF8.GetBytes("AppLock.Sync.v1");

    public byte[] Protect(byte[] plain)
        => ProtectedData.Protect(plain, s_entropy, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(byte[] protectedBytes)
        => ProtectedData.Unprotect(protectedBytes, s_entropy, DataProtectionScope.CurrentUser);
}

/// <summary>The signed-in session that survives an app restart. The ID token is not stored.</summary>
public sealed class SyncStoredSession
{
    public string Uid { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public bool EmailVerified { get; set; }
    public string RefreshToken { get; set; } = string.Empty;
}

/// <summary>
/// Stores the Firebase refresh token (and the display fields needed before the network answers)
/// as a DPAPI-protected blob under %APPDATA%\AppLock\sync.secrets. A corrupt or tampered blob is
/// treated as "signed out" rather than crashing or wiping settings.
/// </summary>
public sealed class SyncTokenStore
{
    private const string FileName = "sync.secrets";
    private readonly string _directory;
    private readonly ISecretProtector _protector;

    public SyncTokenStore(string? directory = null, ISecretProtector? protector = null)
    {
        _directory = directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "AppLock");
        _protector = protector ?? new DpapiSecretProtector();
    }

    public string FilePath => Path.Combine(_directory, FileName);

    public SyncStoredSession? Load()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;

            var protectedBytes = File.ReadAllBytes(FilePath);
            if (protectedBytes.Length == 0) return null;

            var json = _protector.Unprotect(protectedBytes);
            var session = JsonSerializer.Deserialize<SyncStoredSession>(json);
            if (session is null || string.IsNullOrWhiteSpace(session.RefreshToken)) return null;

            return session;
        }
        catch
        {
            // Wrong Windows user or a tampered blob: behave as signed out.
            return null;
        }
    }

    public void Save(SyncStoredSession session)
    {
        Directory.CreateDirectory(_directory);
        var plain = JsonSerializer.SerializeToUtf8Bytes(session);
        var protectedBytes = _protector.Protect(plain);
        Array.Clear(plain);

        var tempPath = FilePath + ".tmp";
        File.WriteAllBytes(tempPath, protectedBytes);
        Array.Clear(protectedBytes);

        // Atomic replace so a crash never leaves a half-written token file behind.
        if (File.Exists(FilePath))
        {
            File.Replace(tempPath, FilePath, null, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(tempPath, FilePath, overwrite: true);
        }
    }

    /// <summary>Signs out locally. The previous blob is overwritten before deletion.</summary>
    public void Clear()
    {
        try
        {
            if (!File.Exists(FilePath)) return;

            var length = new FileInfo(FilePath).Length;
            using (var stream = new FileStream(FilePath, FileMode.Open, FileAccess.Write, FileShare.None))
            {
                stream.Write(new byte[Math.Max(1, (int)Math.Min(length, 8192))]);
                stream.Flush(true);
            }

            File.Delete(FilePath);
        }
        catch
        {
            // Best effort: a locked file is retried on the next sign-out.
        }
    }
}
