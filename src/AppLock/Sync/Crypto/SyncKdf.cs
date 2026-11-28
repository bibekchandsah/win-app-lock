using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace AppLock.Sync.Crypto;

/// <summary>
/// The stored, versioned Argon2id parameters. Floors are enforced on read as well as on write, so a
/// weakened record coming from the cloud is rejected before it is ever used.
/// </summary>
public sealed record SyncKdfParams(string Alg, int M, int T, int P, string Salt)
{
    public const string Argon2id = "argon2id";
    public const int MinMemoryKb = 65536; // 64 MiB
    public const int MinIterations = 3;
    public const int RequiredParallelism = 1;
    public const int MinSaltBytes = 16;
    public const int MaxSaltBytes = 64;

    public static SyncKdfParams Create()
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        return new SyncKdfParams(Argon2id, MinMemoryKb, MinIterations, RequiredParallelism, Convert.ToBase64String(salt));
    }

    /// <summary>Null when the parameters meet the shipped minimums, otherwise the reason.</summary>
    public string? Validate()
    {
        if (!string.Equals(Alg, Argon2id, StringComparison.Ordinal)) return "Only Argon2id is accepted.";
        if (M < MinMemoryKb) return $"Argon2id memory must be at least {MinMemoryKb} KiB (64 MiB).";
        if (T < MinIterations) return $"Argon2id needs at least {MinIterations} iterations.";
        if (P != RequiredParallelism) return "Argon2id parallelism must be 1.";
        if (M > 1_048_576) return "Argon2id memory is unreasonably large.";
        if (T > 16) return "Argon2id iterations are unreasonably high.";

        try
        {
            var salt = Convert.FromBase64String(Salt);
            if (salt.Length < MinSaltBytes || salt.Length > MaxSaltBytes)
            {
                return "The KDF salt must be 16 to 64 bytes.";
            }
        }
        catch (FormatException)
        {
            return "The KDF salt is not valid base64.";
        }

        return null;
    }

    public byte[] SaltBytes() => Convert.FromBase64String(Salt);
}

public static class SyncKdf
{
    /// <summary>Argon2id (RFC 9106) with the given floors-checked parameters; 32-byte output.</summary>
    public static byte[] DeriveKey(string passphrase, SyncKdfParams parameters)
    {
        var problem = parameters.Validate();
        if (problem is not null) throw new SyncCryptoException(problem);

        var passwordBytes = Encoding.UTF8.GetBytes(passphrase);
        try
        {
            using var argon2 = new Argon2id(passwordBytes)
            {
                Salt = parameters.SaltBytes(),
                MemorySize = parameters.M,
                Iterations = parameters.T,
                DegreeOfParallelism = parameters.P,
            };

            return argon2.GetBytes(32);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(passwordBytes);
        }
    }
}
