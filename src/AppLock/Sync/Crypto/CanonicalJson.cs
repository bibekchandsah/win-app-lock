using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AppLock.Sync.Crypto;

/// <summary>
/// A tiny canonical JSON writer for the command proof input: no whitespace, object keys in ordinal
/// order, integers only, a fixed escape table and raw UTF-8 for everything else. The web implements
/// exactly the same rules; the shared vectors keep the two in step byte for byte.
/// </summary>
public static class CanonicalJson
{
    public static string Serialize(JsonElement element)
    {
        var builder = new StringBuilder();
        Write(element, builder);
        return builder.ToString();
    }

    public static void AppendString(StringBuilder builder, string value)
    {
        builder.Append('"');

        foreach (var character in value)
        {
            switch (character)
            {
                case '"': builder.Append("\\\""); break;
                case '\\': builder.Append("\\\\"); break;
                case '\b': builder.Append("\\b"); break;
                case '\f': builder.Append("\\f"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\t': builder.Append("\\t"); break;
                default:
                    if (character < 0x20)
                    {
                        builder.Append("\\u").Append(((int)character).ToString("X4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(character);
                    }
                    break;
            }
        }

        builder.Append('"');
    }

    private static void Write(JsonElement element, StringBuilder builder)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                WriteObject(element, builder);
                break;

            case JsonValueKind.Array:
                builder.Append('[');
                var firstItem = true;
                foreach (var item in element.EnumerateArray())
                {
                    if (!firstItem) builder.Append(',');
                    firstItem = false;
                    Write(item, builder);
                }
                builder.Append(']');
                break;

            case JsonValueKind.String:
                AppendString(builder, element.GetString() ?? string.Empty);
                break;

            case JsonValueKind.Number:
                var text = element.GetRawText();
                // Command payloads only carry integers (counts, percentages, ids); a float would make
                // the canonical form depend on number formatting, so refuse it instead.
                if (text.Contains('.') || text.Contains('e') || text.Contains('E'))
                {
                    throw new SyncCryptoException("Canonical JSON only supports integer numbers.");
                }
                builder.Append(text);
                break;

            case JsonValueKind.True:
                builder.Append("true");
                break;

            case JsonValueKind.False:
                builder.Append("false");
                break;

            case JsonValueKind.Null:
            case JsonValueKind.Undefined:
                builder.Append("null");
                break;

            default:
                throw new SyncCryptoException($"Canonical JSON does not support {element.ValueKind}.");
        }
    }

    private static void WriteObject(JsonElement element, StringBuilder builder)
    {
        var properties = new List<JsonProperty>(element.EnumerateObject());
        properties.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));

        builder.Append('{');
        for (int i = 0; i < properties.Count; i++)
        {
            if (i > 0) builder.Append(',');
            AppendString(builder, properties[i].Name);
            builder.Append(':');
            Write(properties[i].Value, builder);
        }
        builder.Append('}');
    }
}
