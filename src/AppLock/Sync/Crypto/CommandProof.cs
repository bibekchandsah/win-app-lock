using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace AppLock.Sync.Crypto;

/// <summary>
/// The fields a command proof covers (spec section 5.5). <see cref="Payload"/> is the already-parsed
/// command payload so the canonical form is decided once, by <see cref="CanonicalJson"/>.
/// </summary>
public sealed record SyncCommandProofInput(
    string DeviceId,
    string CmdId,
    string Type,
    JsonElement Payload,
    long ExpiresAt,
    string Nonce,
    int Tier,
    long? StepUpAt);

/// <summary>
/// HMAC-SHA256 over the canonical JSON of the command, keyed with the <c>cmd-v1</c> key derived from
/// the Sync Master Key. The PC compares in constant time and also checks freshness, tier and
/// replay elsewhere; this type only answers "was this proof made by someone who knows the key".
/// </summary>
public static class SyncCommandProof
{
    public static string Canonicalize(SyncCommandProofInput input)
    {
        var builder = new StringBuilder(256);

        builder.Append("{\"deviceId\":");
        CanonicalJson.AppendString(builder, input.DeviceId);

        builder.Append(",\"cmdId\":");
        CanonicalJson.AppendString(builder, input.CmdId);

        builder.Append(",\"type\":");
        CanonicalJson.AppendString(builder, input.Type);

        builder.Append(",\"payload\":");
        builder.Append(input.Payload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null
            ? "null"
            : CanonicalJson.Serialize(input.Payload));

        builder.Append(",\"expiresAt\":").Append(input.ExpiresAt.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.Append(",\"nonce\":");
        CanonicalJson.AppendString(builder, input.Nonce);
        builder.Append(",\"tier\":").Append(input.Tier.ToString(System.Globalization.CultureInfo.InvariantCulture));
        builder.Append(",\"stepUpAt\":")
            .Append(input.StepUpAt?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "null");
        builder.Append('}');

        return builder.ToString();
    }

    public static string Compute(byte[] commandKey, SyncCommandProofInput input)
    {
        if (commandKey is not { Length: 32 }) throw new SyncCryptoException("The command key is 32 bytes.");

        var canonical = Encoding.UTF8.GetBytes(Canonicalize(input));
        try
        {
            return Convert.ToBase64String(HMACSHA256.HashData(commandKey, canonical));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(canonical);
        }
    }

    /// <summary>Constant-time comparison; malformed base64 is simply a failed proof.</summary>
    public static bool Verify(byte[] commandKey, SyncCommandProofInput input, string? proof)
    {
        if (string.IsNullOrEmpty(proof)) return false;

        byte[] provided;
        try
        {
            provided = Convert.FromBase64String(proof);
        }
        catch (FormatException)
        {
            return false;
        }

        var expected = Compute(commandKey, input);
        var expectedBytes = Convert.FromBase64String(expected);

        try
        {
            return provided.Length == expectedBytes.Length &&
                   CryptographicOperations.FixedTimeEquals(provided, expectedBytes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(provided);
            CryptographicOperations.ZeroMemory(expectedBytes);
        }
    }
}
