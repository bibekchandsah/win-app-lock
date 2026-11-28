using System.Security.Cryptography;
using System.Text;

namespace AppLock.Sync.Crypto;

/// <summary>A crypto precondition failed in a way the UI should report, not crash on.</summary>
public sealed class SyncCryptoException : Exception
{
    public SyncCryptoException(string message) : base(message) { }
    public SyncCryptoException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// The one envelope shape used for every encrypted value (spec section 6):
/// <c>{ "v": 1, "n": base64(12-byte nonce), "c": base64(ciphertext || 16-byte tag) }</c>.
/// AES-256-GCM with a fresh random nonce per encryption and an AAD that binds the ciphertext to
/// its database path, so a value cannot be moved to another node.
/// </summary>
public sealed record SyncEnvelope(int V, string N, string C)
{
    public const int CurrentVersion = 1;
    public const int NonceBytes = 12;
    public const int TagBytes = 16;
}

public static class SyncEnvelopeCipher
{
    /// <summary>Builds the AAD from the database path and schema version, exactly as the web does.</summary>
    public static byte[] BuildAad(string databasePath, int schemaVersion)
        => Encoding.UTF8.GetBytes($"{databasePath}|{schemaVersion}");

    public static SyncEnvelope Encrypt(byte[] key, ReadOnlySpan<byte> plaintext, string databasePath, int schemaVersion)
    {
        RequireKey(key);

        var nonce = RandomNumberGenerator.GetBytes(SyncEnvelope.NonceBytes);
        return EncryptWithNonce(key, plaintext, databasePath, schemaVersion, nonce);
    }

    /// <summary>Deterministic-nonce variant used by the shared test vectors and by callers that already drew a nonce.</summary>
    public static SyncEnvelope EncryptWithNonce(
        byte[] key,
        ReadOnlySpan<byte> plaintext,
        string databasePath,
        int schemaVersion,
        ReadOnlySpan<byte> nonce)
    {
        RequireKey(key);
        if (nonce.Length != SyncEnvelope.NonceBytes)
        {
            throw new SyncCryptoException("The envelope nonce must be 12 bytes.");
        }

        var ciphertext = new byte[plaintext.Length];
        var tag = new byte[SyncEnvelope.TagBytes];

        using (var aes = new AesGcm(key, SyncEnvelope.TagBytes))
        {
            aes.Encrypt(nonce, plaintext, ciphertext, tag, BuildAad(databasePath, schemaVersion));
        }

        var combined = new byte[ciphertext.Length + tag.Length];
        Buffer.BlockCopy(ciphertext, 0, combined, 0, ciphertext.Length);
        Buffer.BlockCopy(tag, 0, combined, ciphertext.Length, tag.Length);

        try
        {
            return new SyncEnvelope(
                SyncEnvelope.CurrentVersion,
                Convert.ToBase64String(nonce),
                Convert.ToBase64String(combined));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(combined);
        }
    }

    public static SyncEnvelope EncryptString(byte[] key, string plaintext, string databasePath, int schemaVersion)
        => Encrypt(key, Encoding.UTF8.GetBytes(plaintext), databasePath, schemaVersion);

    public static byte[] Decrypt(byte[] key, SyncEnvelope envelope, string databasePath, int schemaVersion)
    {
        RequireKey(key);

        if (envelope.V != SyncEnvelope.CurrentVersion)
        {
            throw new SyncCryptoException($"Unsupported envelope version {envelope.V}.");
        }

        byte[] nonce;
        byte[] combined;
        try
        {
            nonce = Convert.FromBase64String(envelope.N);
            combined = Convert.FromBase64String(envelope.C);
        }
        catch (FormatException)
        {
            throw new SyncCryptoException("The envelope is not valid base64.");
        }

        if (nonce.Length != SyncEnvelope.NonceBytes || combined.Length < SyncEnvelope.TagBytes)
        {
            throw new SyncCryptoException("The envelope has an invalid nonce or ciphertext length.");
        }

        var ciphertextLength = combined.Length - SyncEnvelope.TagBytes;
        var plaintext = new byte[ciphertextLength];

        try
        {
            using var aes = new AesGcm(key, SyncEnvelope.TagBytes);
            aes.Decrypt(
                nonce,
                combined.AsSpan(0, ciphertextLength),
                combined.AsSpan(ciphertextLength),
                plaintext,
                BuildAad(databasePath, schemaVersion));
            return plaintext;
        }
        catch (CryptographicException ex)
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw new SyncCryptoException(
                "Could not decrypt: the key is wrong, the data was changed, or it belongs to another node.", ex);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(combined);
        }
    }

    public static string DecryptString(byte[] key, SyncEnvelope envelope, string databasePath, int schemaVersion)
        => Encoding.UTF8.GetString(Decrypt(key, envelope, databasePath, schemaVersion));

    private static void RequireKey(byte[] key)
    {
        if (key is null || key.Length != 32)
        {
            throw new SyncCryptoException("Sync keys are 32 bytes (AES-256).");
        }
    }
}
