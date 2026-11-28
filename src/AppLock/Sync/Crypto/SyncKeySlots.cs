using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AppLock.Sync.Crypto;

/// <summary>
/// The LUKS-style key slots and the passphrase verifier from spec section 6. The cloud stores only
/// these wrapped blobs; the Sync Master Key itself never leaves a device unwrapped.
/// </summary>
public static class SyncKeySlots
{
    /// <summary>The constant the verifier encrypts; decrypting it proves the passphrase is right.</summary>
    public const string VerifierPlaintext = "applock-sync-verifier-v1";

    public static string PassSlotPath(string uid) => $"users/{uid}/crypto/slots/pass";
    public static string RecoverySlotPath(string uid) => $"users/{uid}/crypto/slots/recovery";
    public static string VerifierPath(string uid) => $"users/{uid}/crypto/verifier";

    /// <summary>AES-256-GCM wrap of the SMK under a KEK, bound to its slot path.</summary>
    public static SyncEnvelope Wrap(byte[] masterKey, byte[] kek, string slotPath)
        => SyncEnvelopeCipher.Encrypt(kek, masterKey, slotPath, SyncEnvelope.CurrentVersion);

    public static byte[] Unwrap(SyncEnvelope slot, byte[] kek, string slotPath)
        => SyncEnvelopeCipher.Decrypt(kek, slot, slotPath, SyncEnvelope.CurrentVersion);

    public static SyncEnvelope CreateVerifier(byte[] metaKey, string verifierPath)
        => SyncEnvelopeCipher.EncryptString(metaKey, VerifierPlaintext, verifierPath, SyncEnvelope.CurrentVersion);

    /// <summary>True when the verifier decrypts to the constant; a wrong key or tampering is false, never an exception.</summary>
    public static bool VerifyVerifier(byte[] metaKey, string verifierPath, SyncEnvelope verifier)
    {
        try
        {
            var plaintext = SyncEnvelopeCipher.Decrypt(metaKey, verifier, verifierPath, SyncEnvelope.CurrentVersion);
            var expected = Encoding.UTF8.GetBytes(VerifierPlaintext);

            if (plaintext.Length != expected.Length)
            {
                CryptographicOperations.ZeroMemory(plaintext);
                return false;
            }

            var matches = CryptographicOperations.FixedTimeEquals(plaintext, expected);
            CryptographicOperations.ZeroMemory(plaintext);
            return matches;
        }
        catch (SyncCryptoException)
        {
            return false;
        }
    }
}

/// <summary>The full set of cloud crypto nodes a first passphrase setup produces.</summary>
public sealed record SyncKeySetup(
    SyncKdfParams Kdf,
    SyncEnvelope PassSlot,
    SyncEnvelope RecoverySlot,
    SyncEnvelope Verifier);

/// <summary>
/// Creates and unwraps the key slots. Deliberately independent of storage and UI: the Sync engine
/// (milestone 3) decides when to upload the result, and DPAPI storage lives in
/// <see cref="SyncCryptoService"/>.
/// </summary>
public static class SyncKeySetupFactory
{
    /// <summary>
    /// Wraps an existing SMK with a new passphrase and a recovery key. The caller keeps the formatted
    /// recovery key, shows it once and never stores it.
    /// </summary>
    public static (SyncKeySetup Setup, string RecoveryKey) Create(
        byte[] masterKey,
        string uid,
        string passphrase,
        SyncKdfParams? kdfParameters = null)
    {
        var kdf = kdfParameters ?? SyncKdfParams.Create();
        var passKek = SyncKdf.DeriveKey(passphrase, kdf);

        var (recoveryRaw, recoveryFormatted) = SyncRecoveryKey.Generate();
        var recoveryKek = SyncRecoveryKey.DeriveKek(recoveryRaw);
        var metaKey = SyncKeys.MetaKey(masterKey);

        try
        {
            var setup = new SyncKeySetup(
                kdf,
                SyncKeySlots.Wrap(masterKey, passKek, SyncKeySlots.PassSlotPath(uid)),
                SyncKeySlots.Wrap(masterKey, recoveryKek, SyncKeySlots.RecoverySlotPath(uid)),
                SyncKeySlots.CreateVerifier(metaKey, SyncKeySlots.VerifierPath(uid)));

            return (setup, recoveryFormatted);
        }
        finally
        {
            SyncKeys.Wipe(passKek);
            SyncKeys.Wipe(recoveryKek);
            SyncKeys.Wipe(metaKey);
        }
    }

    /// <summary>Re-wraps the SMK under a new passphrase; no data re-encryption is needed.</summary>
    public static SyncEnvelope RewrapForPassphrase(byte[] masterKey, string uid, string newPassphrase, SyncKdfParams kdf)
    {
        var kek = SyncKdf.DeriveKey(newPassphrase, kdf);
        try
        {
            return SyncKeySlots.Wrap(masterKey, kek, SyncKeySlots.PassSlotPath(uid));
        }
        finally
        {
            SyncKeys.Wipe(kek);
        }
    }

    public static byte[] UnlockWithPassphrase(string uid, string passphrase, SyncKdfParams kdf, SyncEnvelope passSlot)
    {
        var problem = kdf.Validate();
        if (problem is not null) throw new SyncCryptoException(problem);

        var kek = SyncKdf.DeriveKey(passphrase, kdf);
        try
        {
            return SyncKeySlots.Unwrap(passSlot, kek, SyncKeySlots.PassSlotPath(uid));
        }
        finally
        {
            SyncKeys.Wipe(kek);
        }
    }

    public static byte[] UnlockWithRecoveryKey(string uid, string formattedRecoveryKey, SyncEnvelope recoverySlot)
    {
        if (!SyncRecoveryKey.TryParse(formattedRecoveryKey, out var rawKey, out var error))
        {
            throw new SyncCryptoException(error);
        }

        var kek = SyncRecoveryKey.DeriveKek(rawKey);
        try
        {
            return SyncKeySlots.Unwrap(recoverySlot, kek, SyncKeySlots.RecoverySlotPath(uid));
        }
        finally
        {
            SyncKeys.Wipe(kek);
            SyncKeys.Wipe(rawKey);
        }
    }

    /// <summary>Checks a passphrase against the verifier without needing the passphrase slot.</summary>
    public static bool CheckVerifier(byte[] masterKey, string uid, JsonElement verifierNode)
    {
        try
        {
            var envelope = new SyncEnvelope(
                verifierNode.GetProperty("v").GetInt32(),
                verifierNode.GetProperty("n").GetString() ?? string.Empty,
                verifierNode.GetProperty("c").GetString() ?? string.Empty);

            var metaKey = SyncKeys.MetaKey(masterKey);
            try
            {
                return SyncKeySlots.VerifyVerifier(metaKey, SyncKeySlots.VerifierPath(uid), envelope);
            }
            finally
            {
                SyncKeys.Wipe(metaKey);
            }
        }
        catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or SyncCryptoException)
        {
            return false;
        }
    }
}
