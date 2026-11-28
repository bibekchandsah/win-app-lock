using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AppLock.Services.Vault.Crypto;
using AppLock.Sync.Auth;
using AppLock.Sync.Crypto;
using Konscious.Security.Cryptography;

namespace AppLock.Tests.Sync;

/// <summary>
/// The milestone-2 crypto core. Every derivation, envelope, key slot, verifier and command proof is
/// checked against docs/crypto-vectors.json — the same file the web test suite reads — so the PC and
/// the dashboard cannot drift apart. The RFC 9106 Argon2id vector pins the primitive itself.
/// </summary>
public sealed class SyncCryptoTests : IDisposable
{
    private static readonly JsonDocument VectorsDocument = LoadVectors();

    private readonly string _tempDir = Path.Combine(
        Path.GetTempPath(),
        "applock-sync-crypto-tests",
        Guid.NewGuid().ToString("N"));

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

    private static JsonElement Vectors => VectorsDocument.RootElement;

    private static JsonDocument LoadVectors()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "crypto-vectors.json");
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                "docs/crypto-vectors.json was not copied to the test output directory.", path);
        }

        return JsonDocument.Parse(File.ReadAllText(path));
    }

    private static byte[] Base64(JsonElement element) => Convert.FromBase64String(element.GetString() ?? string.Empty);

    private static SyncKdfParams KdfFrom(JsonElement element) => new(
        element.GetProperty("alg").GetString() ?? SyncKdfParams.Argon2id,
        element.GetProperty("m").GetInt32(),
        element.GetProperty("t").GetInt32(),
        element.GetProperty("p").GetInt32(),
        element.GetProperty("salt").GetString() ?? string.Empty);

    private static SyncEnvelope EnvelopeFrom(JsonElement element) => new(
        element.GetProperty("v").GetInt32(),
        element.GetProperty("n").GetString() ?? string.Empty,
        element.GetProperty("c").GetString() ?? string.Empty);

    private static SyncCommandProofInput InputFrom(JsonElement command)
    {
        var stepUpAt = command.GetProperty("stepUpAt");
        return new SyncCommandProofInput(
            command.GetProperty("deviceId").GetString()!,
            command.GetProperty("cmdId").GetString()!,
            command.GetProperty("type").GetString()!,
            command.GetProperty("payload").Clone(),
            command.GetProperty("expiresAt").GetInt64(),
            command.GetProperty("nonce").GetString()!,
            command.GetProperty("tier").GetInt32(),
            stepUpAt.ValueKind == JsonValueKind.Null ? null : stepUpAt.GetInt64());
    }

    private static byte[] MasterKeyFromVectors() => Base64(Vectors.GetProperty("hkdf").GetProperty("smk"));

    // ---------------------------------------------------------------- KDF

    [Fact]
    public void Argon2id_vectors_match_the_shared_file()
    {
        var parameters = KdfFrom(Vectors.GetProperty("argon2id").GetProperty("params"));

        foreach (var item in Vectors.GetProperty("argon2id").GetProperty("cases").EnumerateArray())
        {
            var key = SyncKdf.DeriveKey(item.GetProperty("passphrase").GetString()!, parameters);
            Assert.Equal(Base64(item.GetProperty("key")), key);
        }
    }

    [Fact]
    public void Kdf_parameters_below_the_floors_are_rejected()
    {
        var valid = KdfFrom(Vectors.GetProperty("argon2id").GetProperty("params"));
        Assert.Null(valid.Validate());

        Assert.NotNull((valid with { Alg = "argon2i" }).Validate());
        Assert.NotNull((valid with { M = 32768 }).Validate());
        Assert.NotNull((valid with { T = 2 }).Validate());
        Assert.NotNull((valid with { P = 2 }).Validate());
        Assert.NotNull((valid with { M = 2_097_152 }).Validate());
        Assert.NotNull((valid with { T = 17 }).Validate());
        Assert.NotNull((valid with { Salt = Convert.ToBase64String(new byte[8]) }).Validate());
        Assert.NotNull((valid with { Salt = "not base64" }).Validate());

        Assert.Throws<SyncCryptoException>(() => SyncKdf.DeriveKey("correct horse battery staple", valid with { M = 32768 }));
    }

    /// <summary>RFC 9106 §5.3: Argon2id with a 32 KiB memory, 4 lanes, a known secret and associated data.</summary>
    [Fact]
    public void Argon2id_matches_the_rfc_9106_test_vector()
    {
        using var argon2 = new Argon2id(Enumerable.Repeat((byte)0x01, 32).ToArray())
        {
            Salt = Enumerable.Repeat((byte)0x02, 16).ToArray(),
            MemorySize = 32,
            Iterations = 3,
            DegreeOfParallelism = 4,
            KnownSecret = Enumerable.Repeat((byte)0x03, 8).ToArray(),
            AssociatedData = Enumerable.Repeat((byte)0x04, 12).ToArray(),
        };

        Assert.Equal(
            "0D640DF58D78766C08C037A34A8B53C9D01EF0452D75B65EB52520E96B01E659",
            Convert.ToHexString(argon2.GetBytes(32)));
    }

    // ---------------------------------------------------------------- HKDF

    [Fact]
    public void Hkdf_vectors_match_the_shared_file()
    {
        var smk = MasterKeyFromVectors();

        foreach (var item in Vectors.GetProperty("hkdf").GetProperty("cases").EnumerateArray())
        {
            var info = item.GetProperty("info").GetString()!;
            Assert.Equal(Base64(item.GetProperty("key")), SyncKeys.Derive(smk, info));
        }
    }

    // ---------------------------------------------------------------- envelopes

    [Fact]
    public void Envelope_vectors_match_and_round_trip()
    {
        foreach (var item in Vectors.GetProperty("envelope").GetProperty("cases").EnumerateArray())
        {
            var key = Base64(item.GetProperty("key"));
            var path = item.GetProperty("path").GetString()!;
            var schema = item.GetProperty("schemaVersion").GetInt32();
            var plaintext = item.GetProperty("plaintext").GetString()!;
            var nonce = Convert.FromHexString(item.GetProperty("nonce").GetString()!);
            var expected = EnvelopeFrom(item.GetProperty("envelope"));

            var actual = SyncEnvelopeCipher.EncryptWithNonce(
                key, Encoding.UTF8.GetBytes(plaintext), path, schema, nonce);

            Assert.Equal(expected, actual);
            Assert.Equal(plaintext, SyncEnvelopeCipher.DecryptString(key, expected, path, schema));
        }
    }

    [Fact]
    public void Envelope_rejects_tampering_another_path_and_another_key()
    {
        var item = Vectors.GetProperty("envelope").GetProperty("cases")[0];
        var key = Base64(item.GetProperty("key"));
        var path = item.GetProperty("path").GetString()!;
        var schema = item.GetProperty("schemaVersion").GetInt32();
        var envelope = EnvelopeFrom(item.GetProperty("envelope"));

        var tamperedBytes = Convert.FromBase64String(envelope.C);
        tamperedBytes[0] ^= 0x01;
        var tampered = envelope with { C = Convert.ToBase64String(tamperedBytes) };

        Assert.Throws<SyncCryptoException>(() => SyncEnvelopeCipher.Decrypt(key, tampered, path, schema));
        Assert.Throws<SyncCryptoException>(() => SyncEnvelopeCipher.Decrypt(key, envelope, path + "-other", schema));
        Assert.Throws<SyncCryptoException>(() =>
            SyncEnvelopeCipher.Decrypt(SyncKeys.MetaKey(MasterKeyFromVectors()), envelope, path, schema));
        Assert.Throws<SyncCryptoException>(() => SyncEnvelopeCipher.Decrypt(new byte[31], envelope, path, schema));
    }

    // ---------------------------------------------------------------- key slots

    [Fact]
    public void Passphrase_slot_unlocks_the_master_key()
    {
        var slots = Vectors.GetProperty("slots");
        var uid = slots.GetProperty("uid").GetString()!;
        var smk = Base64(slots.GetProperty("smk"));
        var kdf = KdfFrom(slots.GetProperty("kdf"));
        var passphrase = slots.GetProperty("passphrase").GetString()!;
        var passSlot = EnvelopeFrom(slots.GetProperty("passSlot").GetProperty("envelope"));

        Assert.Equal(smk, SyncKeySetupFactory.UnlockWithPassphrase(uid, passphrase, kdf, passSlot));

        Assert.Throws<SyncCryptoException>(() =>
            SyncKeySetupFactory.UnlockWithPassphrase(uid, "not the right passphrase", kdf, passSlot));
        Assert.Throws<SyncCryptoException>(() =>
            SyncKeySetupFactory.UnlockWithPassphrase(uid, passphrase, kdf with { M = 32768 }, passSlot));
    }

    [Fact]
    public void Recovery_key_vector_unlocks_the_master_key()
    {
        var slots = Vectors.GetProperty("slots");
        var uid = slots.GetProperty("uid").GetString()!;
        var smk = Base64(slots.GetProperty("smk"));
        var recovery = slots.GetProperty("recoveryKey");
        var raw = Base64(recovery.GetProperty("raw"));
        var formatted = recovery.GetProperty("formatted").GetString()!;
        var recoverySlot = EnvelopeFrom(slots.GetProperty("recoverySlot").GetProperty("envelope"));

        Assert.Equal(formatted, RecoveryKey.Format(raw));
        Assert.Equal(Base64(recovery.GetProperty("kek")), SyncRecoveryKey.DeriveKek(raw));

        Assert.True(SyncRecoveryKey.TryParse(formatted, out var parsed, out var error));
        Assert.Equal(raw, parsed);
        Assert.Empty(error);

        // Typing it back by hand: lower case and spaces instead of hyphens.
        var typed = formatted.ToLowerInvariant().Replace('-', ' ');
        Assert.Equal(smk, SyncKeySetupFactory.UnlockWithRecoveryKey(uid, typed, recoverySlot));

        Assert.False(SyncRecoveryKey.TryParse(formatted[..^1] + "H", out _, out var invalidError));
        Assert.NotEmpty(invalidError);
        Assert.Throws<SyncCryptoException>(() =>
            SyncKeySetupFactory.UnlockWithRecoveryKey(uid, formatted[..^1] + "H", recoverySlot));
    }

    // ---------------------------------------------------------------- verifier

    [Fact]
    public void Verifier_accepts_only_the_metadata_key()
    {
        var block = Vectors.GetProperty("verifier");
        var metaKey = Base64(block.GetProperty("metaKey"));
        var path = block.GetProperty("path").GetString()!;
        var envelope = EnvelopeFrom(block.GetProperty("envelope"));
        var smk = MasterKeyFromVectors();

        Assert.True(SyncKeySlots.VerifyVerifier(metaKey, path, envelope));
        Assert.False(SyncKeySlots.VerifyVerifier(SyncKeys.DataKey(smk), path, envelope));
        Assert.False(SyncKeySlots.VerifyVerifier(metaKey, path + "-other", envelope));
        Assert.True(SyncKeySlots.VerifyVerifier(metaKey, path, SyncKeySlots.CreateVerifier(metaKey, path)));

        var uid = block.GetProperty("uid").GetString()!;
        Assert.True(SyncKeySetupFactory.CheckVerifier(smk, uid, block.GetProperty("envelope")));
        Assert.False(SyncKeySetupFactory.CheckVerifier(SyncKeys.DataKey(smk), uid, block.GetProperty("envelope")));
    }

    // ---------------------------------------------------------------- command proofs

    [Fact]
    public void Command_proof_matches_the_shared_canonical_form()
    {
        var block = Vectors.GetProperty("commandProof");
        var input = InputFrom(block.GetProperty("command"));
        var commandKey = Base64(block.GetProperty("commandKey"));
        var proof = block.GetProperty("proof").GetString()!;

        Assert.Equal(block.GetProperty("canonical").GetString(), SyncCommandProof.Canonicalize(input));
        Assert.Equal(proof, SyncCommandProof.Compute(commandKey, input));
        Assert.True(SyncCommandProof.Verify(commandKey, input, proof));
    }

    [Fact]
    public void Command_proof_rejects_a_changed_payload_another_key_and_a_malformed_proof()
    {
        var block = Vectors.GetProperty("commandProof");
        var input = InputFrom(block.GetProperty("command"));
        var commandKey = Base64(block.GetProperty("commandKey"));
        var proof = block.GetProperty("proof").GetString()!;

        Assert.False(SyncCommandProof.Verify(SyncKeys.DataKey(MasterKeyFromVectors()), input, proof));
        Assert.False(SyncCommandProof.Verify(commandKey, input, "not base64!"));
        Assert.False(SyncCommandProof.Verify(commandKey, input, null));

        using var otherPayload = JsonDocument.Parse("{\"note\":\"something else\"}");
        var changed = input with { Payload = otherPayload.RootElement.Clone() };
        Assert.False(SyncCommandProof.Verify(commandKey, changed, proof));

        var expired = input with { ExpiresAt = input.ExpiresAt + 1 };
        Assert.False(SyncCommandProof.Verify(commandKey, expired, proof));
    }

    [Fact]
    public void Canonical_json_matches_the_web_rules()
    {
        using var document = JsonDocument.Parse(
            "{\"b\":2,\"a\":[1,true,null],\"c\":\"tab\\tnul\\u0001\",\"é\":\"ü\"}");

        Assert.Equal(
            "{\"a\":[1,true,null],\"b\":2,\"c\":\"tab\\tnul\\u0001\",\"é\":\"ü\"}",
            CanonicalJson.Serialize(document.RootElement));

        using var floatDocument = JsonDocument.Parse("{\"count\":1.5}");
        Assert.Throws<SyncCryptoException>(() => CanonicalJson.Serialize(floatDocument.RootElement));
    }

    // ---------------------------------------------------------------- SMK storage

    [Fact]
    public void Crypto_service_persists_and_reloads_the_master_key()
    {
        var service = new SyncCryptoService(_tempDir, new XorProtector());
        Assert.False(service.TryLoadMasterKey());

        var first = service.EnsureMasterKey().ToArray();
        Assert.Equal(SyncKeys.KeyBytes, first.Length);
        Assert.Equal(first, service.EnsureMasterKey());

        var reloaded = new SyncCryptoService(_tempDir, new XorProtector());
        Assert.True(reloaded.TryLoadMasterKey());
        Assert.Equal(first, reloaded.EnsureMasterKey());

        var setup = reloaded.CreateSetup("uid-service-test", "a long enough passphrase", out var recoveryKey);
        Assert.Equal(8, recoveryKey.Split('-').Length);
        Assert.Equal(first, SyncKeySetupFactory.UnlockWithPassphrase(
            "uid-service-test", "a long enough passphrase", setup.Kdf, setup.PassSlot));
        Assert.True(SyncKeySlots.VerifyVerifier(
            SyncKeys.MetaKey(first), SyncKeySlots.VerifierPath("uid-service-test"), setup.Verifier));

        var rewrapped = reloaded.ChangePassphrase("uid-service-test", "another passphrase", setup.Kdf);
        Assert.Equal(first, SyncKeySetupFactory.UnlockWithPassphrase(
            "uid-service-test", "another passphrase", setup.Kdf, rewrapped));

        reloaded.DeleteKeys();
        Assert.False(File.Exists(reloaded.MasterKeyPath));
        Assert.False(reloaded.IsUnlocked);
    }

    /// <summary>Stands in for DPAPI so the test never touches real user key material.</summary>
    private sealed class XorProtector : ISecretProtector
    {
        public byte[] Protect(byte[] plain) => Transform(plain);

        public byte[] Unprotect(byte[] protectedBytes) => Transform(protectedBytes);

        private static byte[] Transform(byte[] input)
        {
            var output = new byte[input.Length];
            for (int i = 0; i < input.Length; i++) output[i] = (byte)(input[i] ^ 0x5A);
            return output;
        }
    }
}
