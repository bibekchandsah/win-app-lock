using System.Security.Cryptography;
using System.Text;
using AppLock.Services.Vault.Crypto;

namespace AppLock.Sync.Crypto;

/// <summary>
/// Key derivation from the Sync Master Key (SMK). The SMK never leaves a device unwrapped:
/// <c>HKDF-SHA256(SMK, info)</c> produces the working keys, and the slots in the cloud only hold
/// the SMK wrapped by a passphrase or recovery key.
/// </summary>
public static class SyncKeys
{
    public const string DataInfo = "data-v1";
    public const string CommandInfo = "cmd-v1";
    public const string MetaInfo = "meta-v1";
    public const string RecoveryInfo = "sync-recovery-v1";

    public const int KeyBytes = 32;

    /// <summary>HKDF-SHA256 with no salt and a fixed info label, mirrored exactly by the web.</summary>
    public static byte[] Derive(byte[] ikm, string info, int length = KeyBytes)
    {
        if (ikm is not { Length: > 0 }) throw new SyncCryptoException("HKDF input key material is missing.");
        if (length is < 16 or > 64) throw new SyncCryptoException("HKDF output must be 16 to 64 bytes.");

        return HKDF.DeriveKey(
            HashAlgorithmName.SHA256,
            ikm,
            length,
            salt: null,
            info: Encoding.UTF8.GetBytes(info));
    }

    public static byte[] DataKey(byte[] smk) => Derive(smk, DataInfo);
    public static byte[] CommandKey(byte[] smk) => Derive(smk, CommandInfo);
    public static byte[] MetaKey(byte[] smk) => Derive(smk, MetaInfo);

    public static byte[] GenerateMasterKey()
    {
        var key = RandomNumberGenerator.GetBytes(KeyBytes);
        return key;
    }

    /// <summary>Clears key material once it is no longer needed.</summary>
    public static void Wipe(byte[]? key)
    {
        if (key is not null) CryptographicOperations.ZeroMemory(key);
    }
}

/// <summary>
/// The Sync recovery key: 160 random bits shown once as eight groups of five Crockford Base32
/// characters with a checksum (the same carefully-chosen format the Vault already uses, so there is
/// one thing for users to learn). Only the HKDF info differs: <c>sync-recovery-v1</c>.
/// </summary>
public static class SyncRecoveryKey
{
    public static (byte[] RawKey, string FormattedKey) Generate()
        => RecoveryKey.Generate();

    public static bool TryParse(string formatted, out byte[] rawKey, out string error)
    {
        if (RecoveryKey.TryParse(formatted, out rawKey, out var vaultError))
        {
            error = string.Empty;
            return true;
        }

        error = vaultError ?? "That recovery key is not valid.";
        return false;
    }

    /// <summary>Expands the 160-bit key into the 256-bit recovery KEK.</summary>
    public static byte[] DeriveKek(byte[] rawKey) => SyncKeys.Derive(rawKey, SyncKeys.RecoveryInfo);
}
