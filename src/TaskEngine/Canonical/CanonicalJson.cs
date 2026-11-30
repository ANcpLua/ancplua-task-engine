using System.Collections;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace Ancplua.TaskEngine.Canonical;

/// <summary>
/// The canonical encoding every identity hash is computed over (docs/architecture.md, "Identity"):
/// UTF-8 JSON without insignificant whitespace, object keys in ordinal UTF-16 order, strings escaped
/// only where JSON requires it, integers only, <c>null</c> for a missing value. A change here changes
/// every identity, so it needs a new version prefix in <see cref="Identity"/>, never a silent edit.
/// </summary>
public static class CanonicalJson
{
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Encodes strings, booleans, integers, null, sequences and string-keyed maps.</summary>
    public static byte[] Encode(object? value)
    {
        var builder = new StringBuilder();
        Write(builder, value);
        return StrictUtf8.GetBytes(builder.ToString());
    }

    /// <summary>Lowercase hex SHA-256 of the canonical encoding.</summary>
    public static string Hash(object? value) => Convert.ToHexStringLower(SHA256.HashData(Encode(value)));

    /// <summary>Converts parsed JSON into the value shapes <see cref="Encode"/> accepts.</summary>
    public static object? FromNode(JsonNode? node) => node switch
    {
        null => null,
        JsonObject obj => obj.ToDictionary(p => p.Key, p => FromNode(p.Value), StringComparer.Ordinal),
        JsonArray array => array.Select(FromNode).ToList(),
        JsonValue value when value.TryGetValue(out string? s) => s,
        JsonValue value when value.TryGetValue(out bool b) => b,
        JsonValue value when value.TryGetValue(out long l) => l,
        _ => throw new FormatException($"Canonical JSON allows strings, booleans, integers and null, not '{node.ToJsonString()}'."),
    };

    private static void Write(StringBuilder builder, object? value)
    {
        switch (value)
        {
            case null:
                builder.Append("null");
                break;
            case string text:
                WriteString(builder, text);
                break;
            case bool flag:
                builder.Append(flag ? "true" : "false");
                break;
            case int number:
                builder.Append(number.ToString(CultureInfo.InvariantCulture));
                break;
            case long number:
                builder.Append(number.ToString(CultureInfo.InvariantCulture));
                break;
            case IReadOnlyDictionary<string, object?> map:
                builder.Append('{');
                var first = true;
                foreach (var key in map.Keys.Order(StringComparer.Ordinal))
                {
                    if (!first) builder.Append(',');
                    first = false;
                    WriteString(builder, key);
                    builder.Append(':');
                    Write(builder, map[key]);
                }
                builder.Append('}');
                break;
            case IEnumerable sequence:
                builder.Append('[');
                var firstItem = true;
                foreach (var item in sequence)
                {
                    if (!firstItem) builder.Append(',');
                    firstItem = false;
                    Write(builder, item);
                }
                builder.Append(']');
                break;
            default:
                throw new ArgumentException($"Canonical JSON cannot encode a value of type {value.GetType().Name}.", nameof(value));
        }
    }

    private static void WriteString(StringBuilder builder, string text)
    {
        builder.Append('"');
        foreach (var c in text)
        {
            switch (c)
            {
                case '"':
                    builder.Append("\\\"");
                    break;
                case '\\':
                    builder.Append("\\\\");
                    break;
                case < ' ':
                    builder.Append("\\u00").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));
                    break;
                default:
                    builder.Append(c);
                    break;
            }
        }
        builder.Append('"');
    }
}
