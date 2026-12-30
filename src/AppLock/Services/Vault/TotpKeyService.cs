using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AppLock.Models.Vault;
using AppLock.Services.Vault.Crypto;

namespace AppLock.Services.Vault;

/// <summary>
/// Manages an optional RFC 6238 TOTP (6-digit, 30s, HMAC-SHA1) recovery/unlock slot for vaults.
/// Passwordless vaults do not use TOTP.
///
/// Design:
///   - A random 20-byte TOTP secret is generated for the vault.
///   - The VMK is wrapped in a "totp" KeySlot inside vault.config using AES-256-GCM
///     with a KEK derived via HKDF-SHA256 from the TOTP secret + per-slot salt.
///   - The TOTP secret is DPAPI-protected (CurrentUser scope + per-vault entropy)
///     and stored in %LOCALAPPDATA%\AppLock\VaultTotp\<vaultId>.bin (never in plaintext).
///   - Unlock flow verifies the user's 6-digit code (±1 time-step skew, constant-time compare),
///     derives the KEK, and decrypts the VMK.
/// </summary>
public static class TotpKeyService
{
    public const int Digits = 6;
    public const int PeriodSeconds = 30;
    public const int SecretLengthBytes = 20;

    private static readonly string TotpDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "AppLock", "VaultTotp");

    private static readonly byte[] AppEntropy =
        Encoding.UTF8.GetBytes("AppLock.Vault.TotpKeyService.Entropy.v1");

    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    // ---- Public API -------------------------------------------------------

    public static byte[] GenerateSecret()
    {
        var secret = new byte[SecretLengthBytes];
        RandomNumberGenerator.Fill(secret);
        return secret;
    }

    public static string ToBase32(byte[] data)
    {
        if (data == null || data.Length == 0) return string.Empty;

        var result = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0;
        int bitsLeft = 0;

        foreach (byte b in data)
        {
            buffer = (buffer << 8) | b;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                result.Append(Base32Alphabet[(buffer >> (bitsLeft - 5)) & 0x1F]);
                bitsLeft -= 5;
            }
        }

        if (bitsLeft > 0)
            result.Append(Base32Alphabet[(buffer << (5 - bitsLeft)) & 0x1F]);

        return result.ToString();
    }

    public static string FormatBase32ForDisplay(string base32)
    {
        if (string.IsNullOrEmpty(base32)) return string.Empty;
        var sb = new StringBuilder();
        for (int i = 0; i < base32.Length; i++)
        {
            if (i > 0 && i % 4 == 0) sb.Append(' ');
            sb.Append(base32[i]);
        }
        return sb.ToString();
    }

    public static string BuildOtpAuthUri(string vaultName, byte[] secret)
    {
        string safeName = string.IsNullOrWhiteSpace(vaultName) ? "Vault" : vaultName.Trim();
        string label = Uri.EscapeDataString($"AppLock:{safeName}");
        string issuer = Uri.EscapeDataString("AppLock");
        string b32 = ToBase32(secret);
        return $"otpauth://totp/{label}?secret={b32}&issuer={issuer}&algorithm=SHA1&digits={Digits}&period={PeriodSeconds}";
    }

    public static string ComputeCode(byte[] secret, long unixTimeSeconds)
    {
        long counter = unixTimeSeconds / PeriodSeconds;
        byte[] counterBytes = new byte[8];
        for (int i = 7; i >= 0; i--)
        {
            counterBytes[i] = (byte)(counter & 0xFF);
            counter >>= 8;
        }

        using var hmac = new HMACSHA1(secret);
        byte[] hash = hmac.ComputeHash(counterBytes);

        int offset = hash[^1] & 0x0F;
        int binaryCode =
            ((hash[offset] & 0x7F) << 24) |
            ((hash[offset + 1] & 0xFF) << 16) |
            ((hash[offset + 2] & 0xFF) << 8) |
            (hash[offset + 3] & 0xFF);

        int otp = binaryCode % 1_000_000;
        return otp.ToString("D6");
    }

    public static bool VerifyCode(byte[] secret, string? inputCode, DateTimeOffset? utcNow = null)
    {
        if (secret == null || secret.Length == 0 || string.IsNullOrWhiteSpace(inputCode))
            return false;

        string cleaned = inputCode.Replace(" ", "").Replace("-", "").Trim();
        if (cleaned.Length != Digits) return false;
        foreach (char c in cleaned)
        {
            if (c < '0' || c > '9') return false;
        }

        long nowUnix = (utcNow ?? DateTimeOffset.UtcNow).ToUnixTimeSeconds();
        byte[] inputBytes = Encoding.ASCII.GetBytes(cleaned);
        bool matched = false;

        for (int skew = -1; skew <= 1; skew++)
        {
            string expected = ComputeCode(secret, nowUnix + skew * PeriodSeconds);
            byte[] expectedBytes = Encoding.ASCII.GetBytes(expected);
            if (CryptographicOperations.FixedTimeEquals(inputBytes, expectedBytes))
                matched = true;
        }

        return matched;
    }

    public static bool IsEnrolledForVault(Guid vaultId)
    {
        return File.Exists(GetSecretPath(vaultId));
    }

    /// <summary>
    /// Enrolls or regenerates the TOTP slot for a vault.
    /// Caller must save the updated <paramref name="config"/> via VaultStorage.SaveConfig.
    /// </summary>
    public static void Enroll(byte[] vmk, Guid vaultId, VaultConfig config, byte[] totpSecret)
    {
        if (vmk == null || vmk.Length == 0) throw new ArgumentException("VMK cannot be empty.", nameof(vmk));
        if (totpSecret == null || totpSecret.Length < 10) throw new ArgumentException("Invalid TOTP secret.", nameof(totpSecret));

        var slotId = Guid.NewGuid();
        var hkdfSalt = new byte[16];
        RandomNumberGenerator.Fill(hkdfSalt);

        var kek = DeriveKek(totpSecret, hkdfSalt, vaultId);
        try
        {
            var nonce = new byte[12];
            RandomNumberGenerator.Fill(nonce);
            var aad = BuildAad(vaultId, slotId);
            var ciphertext = new byte[vmk.Length];
            var tag = new byte[16];

            using var aes = new AesGcm(kek, 16);
            aes.Encrypt(nonce, vmk, ciphertext, tag, aad);

            config.Slots.RemoveAll(s => s.Type == "totp");
            config.Slots.Add(new KeySlot
            {
                Id = slotId,
                Type = "totp",
                HkdfSalt = Convert.ToBase64String(hkdfSalt),
                Nonce = Convert.ToBase64String(nonce),
                WrappedVmk = Convert.ToBase64String(ciphertext),
                Tag = Convert.ToBase64String(tag)
            });

#if !APPLOCK_TESTS
            var entropy = GetEntropy(vaultId);
            var protectedSecret = ProtectedData.Protect(totpSecret, entropy, DataProtectionScope.CurrentUser);
            Directory.CreateDirectory(TotpDir);
            File.WriteAllBytes(GetSecretPath(vaultId), protectedSecret);
            LogService.LogAction("Vault", $"TOTP slot enrolled for vault {vaultId}.");
#endif
        }
        finally
        {
            CryptographicOperations.ZeroMemory(kek);
        }
    }

    public static void Enroll(VaultSession session, VaultConfig config, byte[] totpSecret)
    {
        Enroll(session.Vmk, config.VaultId, config, totpSecret);
    }

    public static void Revoke(Guid vaultId, VaultConfig config)
    {
        config.Slots.RemoveAll(s => s.Type == "totp");
        try
        {
            var path = GetSecretPath(vaultId);
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
#if !APPLOCK_TESTS
        LogService.LogAction("Vault", $"TOTP slot removed for vault {vaultId}.");
#endif
    }

    /// <summary>
    /// Verifies the user's 6-digit TOTP code and unwraps the VMK from the vault's "totp" KeySlot.
    /// </summary>
    public static byte[] UnlockVmk(Guid vaultId, VaultConfig config, string code)
    {
#if APPLOCK_TESTS
        throw new InvalidOperationException("TOTP DPAPI storage is not available in unit test mode.");
#else
        var secretPath = GetSecretPath(vaultId);
        if (!File.Exists(secretPath))
            throw new InvalidOperationException("Authenticator (TOTP) is not enabled for this vault on this PC.");

        var slot = config.Slots.Find(s => s.Type == "totp")
            ?? throw new InvalidOperationException("Vault configuration does not contain a TOTP key slot.");

        if (string.IsNullOrEmpty(slot.HkdfSalt))
            throw new CryptographicException("TOTP slot is missing salt.");

        var protectedSecret = File.ReadAllBytes(secretPath);
        byte[] totpSecret;
        try
        {
            totpSecret = ProtectedData.Unprotect(protectedSecret, GetEntropy(vaultId), DataProtectionScope.CurrentUser);
        }
        catch (Exception ex)
        {
            throw new CryptographicException("Could not read saved authenticator secret on this PC.", ex);
        }

        try
        {
            if (!VerifyCode(totpSecret, code))
                throw new CryptographicException("Invalid authenticator code. Please check the 6-digit code and try again.");

            var hkdfSalt = Convert.FromBase64String(slot.HkdfSalt);
            var kek = DeriveKek(totpSecret, hkdfSalt, vaultId);
            try
            {
                var nonce = Convert.FromBase64String(slot.Nonce);
                var ciphertext = Convert.FromBase64String(slot.WrappedVmk);
                var tag = Convert.FromBase64String(slot.Tag);
                var aad = BuildAad(vaultId, slot.Id);

                var vmk = new byte[ciphertext.Length];
                using var aes = new AesGcm(kek, 16);
                aes.Decrypt(nonce, ciphertext, tag, vmk, aad);
                return vmk;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(kek);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(totpSecret);
        }
#endif
    }

    // ---- Internal helpers -------------------------------------------------

    private static string GetSecretPath(Guid vaultId) =>
        Path.Combine(TotpDir, $"{vaultId:N}.bin");

    private static byte[] GetEntropy(Guid vaultId)
    {
        var idBytes = vaultId.ToByteArray();
        var entropy = new byte[AppEntropy.Length + idBytes.Length];
        Buffer.BlockCopy(AppEntropy, 0, entropy, 0, AppEntropy.Length);
        Buffer.BlockCopy(idBytes, 0, entropy, AppEntropy.Length, idBytes.Length);
        return entropy;
    }

    private static byte[] DeriveKek(byte[] totpSecret, byte[] salt, Guid vaultId)
    {
        var info = Encoding.UTF8.GetBytes($"AppLock.Vault.TotpSlot.v1|{vaultId:N}");
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, totpSecret, outputLength: 32, salt, info);
    }

    private static byte[] BuildAad(Guid vaultId, Guid slotId) =>
        Encoding.UTF8.GetBytes($"AppLock.Vault.KeySlot.v1|totp|{vaultId:N}|{slotId:N}");
}
