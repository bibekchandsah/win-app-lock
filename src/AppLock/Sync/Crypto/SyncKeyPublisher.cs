using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AppLock.Sync.Rtdb;

namespace AppLock.Sync.Crypto;

/// <summary>
/// Publishes the wrapped key slots the dashboard needs to read encrypted data (spec sections 6 and 7).
/// Only wrapped blobs and the KDF parameters cross the wire; the Sync Master Key never does.
/// </summary>
public static class SyncKeyPublisher
{
    public static Dictionary<string, object> KdfNode(SyncKdfParams kdf) => new()
    {
        ["alg"] = kdf.Alg,
        ["m"] = kdf.M,
        ["t"] = kdf.T,
        ["p"] = kdf.P,
        ["salt"] = kdf.Salt,
    };

    public static Dictionary<string, object> EnvelopeNode(SyncEnvelope envelope) => new()
    {
        ["v"] = envelope.V,
        ["n"] = envelope.N,
        ["c"] = envelope.C,
    };

    public static string KdfPath(string uid) => $"users/{uid}/crypto/kdf";

    // The admin escrow public key, same as web/src/lib/adminEscrow.ts. The private key is never here.
    private const string AdminKeyId = "admin-2026-12";
    private const string AdminPublicKeyN =
        "xeaOjl65vaK7j8zx08lKV4pHi1SBMu3TERnfEvaAywtp1WyeLrmgy6K784rtH9sV7b8amDved0ejhQGj0a61_" +
        "ZMRRxXX799zHxsgQ9bFmGbrCXucoc_1Hu5ZEL7HSocUGI5Y2gHSy_pPwg-ZwhUZmN8UljHlAS7QrJ8Hzbq415jHuYWcm4QUdwytDddXNToklq0-QjjwA8_SlSptel7LKiTrkDXdnH7dQAv4MJxz4p4sPPWEU0lMnGC-389uq7vHOQUTb4PEzZ-7oiyH0-5WPvHBOG_fBb8cP2O84Fw7SKNGOZ-9RC9XOZmxtTGyXFjrJHH1h1IPDbG-xB_PIZLjgRxQ6U5AcyvWbZnmfLuxUdcte44eYkgTRCZ--nv8dfLGqJMR9QyiExdOVvXVGAzNgnctY40jfc7_lqv_19gv_QgfoGfJ7dMuHaRPZTxo9MOsrOYeuwBS310-4sRZdjhvkcgfT-ckh6y_8O151TEhj3T2qubZeEcyov-ubJ7jJ5G3";
    private const string AdminPublicKeyE = "AQAB";

    public static string AdminSlotPath(string uid) => $"users/{uid}/crypto/slots/admin";

    /// <summary>Uploads the KDF parameters, both slots and the verifier under <c>users/{uid}/crypto</c>.</summary>
    public static async Task PublishAsync(
        IRtdbClient rtdb,
        string uid,
        SyncKeySetup setup,
        CancellationToken ct = default)
    {
        await rtdb.PutAsync(KdfPath(uid), KdfNode(setup.Kdf), ct).ConfigureAwait(false);
        await rtdb.PutAsync(SyncKeySlots.PassSlotPath(uid), EnvelopeNode(setup.PassSlot), ct).ConfigureAwait(false);
        await rtdb.PutAsync(SyncKeySlots.RecoverySlotPath(uid), EnvelopeNode(setup.RecoverySlot), ct)
            .ConfigureAwait(false);
        await rtdb.PutAsync(SyncKeySlots.VerifierPath(uid), EnvelopeNode(setup.Verifier), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Wraps the Sync Master Key for the admin escrow public key and uploads it under
    /// <c>users/{uid}/crypto/slots/admin</c>. The PC does this at setup, so an admin can open the
    /// account without the owner ever unlocking the web dashboard.
    /// </summary>
    public static async Task PublishAdminSlotAsync(
        IRtdbClient rtdb,
        string uid,
        byte[] masterKey,
        CancellationToken ct = default)
    {
        var slot = WrapAdminSlot(masterKey, uid);
        await rtdb.PutAsync(AdminSlotPath(uid), slot, ct).ConfigureAwait(false);
    }

    /// <summary>Returns the admin slot node in the same shape the web dashboard reads.</summary>
    public static Dictionary<string, object> WrapAdminSlot(byte[] masterKey, string uid)
    {
        if (masterKey.Length != SyncKeys.KeyBytes)
            throw new ArgumentException("The Sync Master Key must be 32 bytes.", nameof(masterKey));

        using var rsa = RSA.Create();
        rsa.ImportParameters(new RSAParameters
        {
            Modulus = Base64UrlDecode(AdminPublicKeyN),
            Exponent = Base64UrlDecode(AdminPublicKeyE),
        });

        var wrapKey = RandomNumberGenerator.GetBytes(SyncKeys.KeyBytes);
        var iv = RandomNumberGenerator.GetBytes(12);

        try
        {
            var wrapped = rsa.Encrypt(wrapKey, RSAEncryptionPadding.OaepSHA256);
            var ciphertext = new byte[masterKey.Length];
            var tag = new byte[16];
            var aad = Encoding.UTF8.GetBytes($"{AdminSlotPath(uid)}|1");

            using (var aes = new AesGcm(wrapKey, tag.Length))
            {
                aes.Encrypt(iv, masterKey, ciphertext, tag, aad);
            }

            var sealedBytes = new byte[ciphertext.Length + tag.Length];
            Buffer.BlockCopy(ciphertext, 0, sealedBytes, 0, ciphertext.Length);
            Buffer.BlockCopy(tag, 0, sealedBytes, ciphertext.Length, tag.Length);

            return new Dictionary<string, object>
            {
                ["v"] = 1,
                ["kid"] = AdminKeyId,
                ["ek"] = Convert.ToBase64String(wrapped),
                ["n"] = Convert.ToBase64String(iv),
                ["c"] = Convert.ToBase64String(sealedBytes),
            };
        }
        finally
        {
            CryptographicOperations.ZeroMemory(wrapKey);
        }
    }

    private static byte[] Base64UrlDecode(string value)
    {
        var text = value.Replace('-', '+').Replace('_', '/');
        switch (text.Length % 4)
        {
            case 2: text += "=="; break;
            case 3: text += "="; break;
        }
        return Convert.FromBase64String(text);
    }
}
