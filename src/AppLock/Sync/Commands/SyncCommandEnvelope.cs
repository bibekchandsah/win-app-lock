using System;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AppLock.Sync.Commands;

/// <summary>
/// One command node exactly as the web dashboard wrote it (spec 5.5). The payload is a JSON string on
/// the wire — the database rules cap it at 8 KB — so it is parsed once here and the object is what the
/// proof covers.
/// </summary>
public sealed record SyncCommand(
    string CmdId,
    string Type,
    JsonElement Payload,
    long CreatedAt,
    long ExpiresAt,
    string Nonce,
    int Tier,
    string Session,
    string? Proof,
    long? StepUpAt,
    int PayloadLength);

/// <summary>
/// Parses and bounds a command node. Everything here is untrusted input: sizes, types, ranges and the
/// id/nonce shapes are checked before any other layer looks at the command.
/// </summary>
public static class SyncCommandEnvelope
{
    public const int MaxPayloadLength = 8192;
    public const int MaxProofLength = 128;
    public const int MaxSessionLength = 64;
    public const int MaxTypeLength = 40;
    public const int MaxLifetimeMs = 600_000;
    public const long DefaultLifetimeMs = 60_000;

    /// <summary>How far a command timestamp may run ahead of the server clock before it is refused.</summary>
    public const int MaxClockSkewMs = 120_000;

    // Segments may be camelCase (batterySaver, setVolume); the first letter stays lower-case so
    // types still look like power.lock rather than arbitrary identifiers.
    private static readonly Regex s_typePattern = new(
        "^[a-z][A-Za-z0-9]*(\\.[a-z][A-Za-z0-9]*)+$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex s_idPattern = new(
        "^[A-Za-z0-9_-]{8,64}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly JsonElement s_emptyPayload = JsonDocument.Parse("{}").RootElement.Clone();

    public static bool IsValidId(string? id) => id is { Length: >= 8 and <= 64 } && s_idPattern.IsMatch(id);

    public static bool TryParse(string? cmdId, JsonElement node, out SyncCommand? command, out string error)
    {
        command = null;

        if (!IsValidId(cmdId))
        {
            error = "The command id is not in the expected format.";
            return false;
        }

        if (node.ValueKind != JsonValueKind.Object)
        {
            error = "The command is not an object.";
            return false;
        }

        if (!TryGetString(node, "type", out var type) || type.Length is 0 or > MaxTypeLength ||
            !s_typePattern.IsMatch(type))
        {
            error = "The command type is missing or malformed.";
            return false;
        }

        if (!TryGetString(node, "status", out var status) || !string.Equals(status, "pending", StringComparison.Ordinal))
        {
            error = "Only a pending command can run.";
            return false;
        }

        if (!TryGetNumber(node, "createdAt", out var createdAt) || createdAt <= 0)
        {
            error = "The command has no creation time.";
            return false;
        }

        if (!TryGetNumber(node, "expiresAt", out var expiresAt) || expiresAt <= 0)
        {
            error = "The command has no expiry.";
            return false;
        }

        if (!TryGetString(node, "nonce", out var nonce) || nonce.Length != 16 || !IsBase64(nonce))
        {
            error = "The command nonce is malformed.";
            return false;
        }

        if (!TryGetNumber(node, "tier", out var tier) || tier is < 1 or > 3)
        {
            error = "The command tier must be 1, 2 or 3.";
            return false;
        }

        if (!TryGetString(node, "session", out var session) || session.Length is 0 or > MaxSessionLength)
        {
            error = "The command has no web session label.";
            return false;
        }

        if (!TryParsePayload(node, out var payload, out var payloadLength, out error))
        {
            return false;
        }

        string? proof = null;
        if (node.TryGetProperty("proof", out var proofElement))
        {
            if (proofElement.ValueKind != JsonValueKind.String)
            {
                error = "The command proof is malformed.";
                return false;
            }

            proof = proofElement.GetString();
            if (string.IsNullOrEmpty(proof) || proof.Length > MaxProofLength)
            {
                error = "The command proof is malformed.";
                return false;
            }
        }

        long? stepUpAt = null;
        if (node.TryGetProperty("stepUpAt", out var stepElement) && stepElement.ValueKind != JsonValueKind.Null)
        {
            if (stepElement.ValueKind != JsonValueKind.Number || !stepElement.TryGetInt64(out var step) || step <= 0)
            {
                error = "The step-up timestamp is malformed.";
                return false;
            }

            stepUpAt = step;
        }

        command = new SyncCommand(
            cmdId!,
            type,
            payload,
            createdAt,
            expiresAt,
            nonce,
            (int)tier,
            session,
            proof,
            stepUpAt,
            payloadLength);

        error = string.Empty;
        return true;
    }

    private static bool TryParsePayload(
        JsonElement node,
        out JsonElement payload,
        out int payloadLength,
        out string error)
    {
        payload = s_emptyPayload;
        payloadLength = 0;
        error = string.Empty;

        if (!node.TryGetProperty("payload", out var element) || element.ValueKind == JsonValueKind.Null)
        {
            return true;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            error = "The command payload must be JSON text.";
            return false;
        }

        var text = element.GetString() ?? string.Empty;
        if (text.Length > MaxPayloadLength)
        {
            error = "The command payload is too large.";
            return false;
        }

        if (text.Length == 0)
        {
            text = "{}";
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                error = "The command payload must be a JSON object.";
                return false;
            }

            payload = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            error = "The command payload is not valid JSON.";
            return false;
        }

        payloadLength = text.Length;
        return true;
    }

    private static bool TryGetString(JsonElement node, string name, out string value)
    {
        value = string.Empty;
        if (!node.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.String) return false;

        value = element.GetString() ?? string.Empty;
        return value.Length > 0;
    }

    private static bool TryGetNumber(JsonElement node, string name, out long value)
    {
        value = 0;
        return node.TryGetProperty(name, out var element) &&
               element.ValueKind == JsonValueKind.Number &&
               element.TryGetInt64(out value);
    }

    private static bool IsBase64(string text)
    {
        Span<byte> buffer = stackalloc byte[24];
        return Convert.TryFromBase64String(text, buffer, out var written) && written == 12;
    }
}
