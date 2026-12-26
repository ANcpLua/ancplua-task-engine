using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Unicode;
using Fprog;

namespace Ancplua.TaskEngine.Core.Canonical;

/// <summary>A value representable in canonical JSON: null, string, boolean, integer, array or string-keyed object.</summary>
public closed class CanonicalValue;

public sealed class CanonicalNull : CanonicalValue
{
    public static readonly CanonicalNull Instance = new();
}

public sealed class CanonicalString(string value) : CanonicalValue
{
    public string Value { get; } = value;
}

public sealed class CanonicalBool(bool value) : CanonicalValue
{
    public bool Value { get; } = value;
}

public sealed class CanonicalInt(long value) : CanonicalValue
{
    public long Value { get; } = value;
}

public sealed class CanonicalArray(ImmutableArray<CanonicalValue> items) : CanonicalValue
{
    public ImmutableArray<CanonicalValue> Items { get; } = items;
}

public sealed class CanonicalObject(ImmutableDictionary<string, CanonicalValue> properties) : CanonicalValue
{
    public ImmutableDictionary<string, CanonicalValue> Properties { get; } = properties;
}

/// <summary>
/// The canonical encoding every identity hash is computed over (docs/architecture.md, "Identity"):
/// UTF-8 JSON without insignificant whitespace, object keys in ordinal UTF-16 order, strings escaped
/// only where JSON requires it, integers only, <c>null</c> for a missing value. A change here changes
/// every identity, so it needs a new version prefix in <see cref="Identity"/>, never a silent edit.
/// </summary>
public static class CanonicalJson
{
    public static CanonicalValue Array(params CanonicalValue[] items) => new CanonicalArray([.. items]);

    public static CanonicalValue OptionalString(Option<string> value) => value switch
    {
        Some<string> some => new CanonicalString(some.Value),
        None => CanonicalNull.Instance,
    };

    public static CanonicalValue OptionalInt(Option<int> value) => value switch
    {
        Some<int> some => new CanonicalInt(some.Value),
        None => CanonicalNull.Instance,
    };

    /// <summary>Encodes a <see cref="CanonicalValue"/> as strict UTF-8 bytes; rejects lone surrogates.</summary>
    public static Result<ImmutableArray<byte>, string> Encode(CanonicalValue value)
    {
        var text = Format(value);
        if (!Utf16.IsValid(text))
        {
            return new Error<string>("Canonical JSON text contains an unpaired UTF-16 surrogate.");
        }
        return new Ok<ImmutableArray<byte>>([.. Encoding.UTF8.GetBytes(text)]);
    }

    /// <summary>Lowercase hex SHA-256 of the canonical encoding.</summary>
    public static Result<string, string> Hash(CanonicalValue value) => Encode(value) switch
    {
        Ok<ImmutableArray<byte>> ok => new Ok<string>(Convert.ToHexStringLower(SHA256.HashData(ok.Value.AsSpan()))),
        Error<string> error => new Error<string>(error.Reason),
    };

    public static string Format(CanonicalValue value) => value switch
    {
        CanonicalNull => "null",
        CanonicalString s => FormatString(s.Value),
        CanonicalBool b => b.Value ? "true" : "false",
        CanonicalInt n => n.Value.ToString(CultureInfo.InvariantCulture),
        CanonicalArray a => FormatArray(a.Items),
        CanonicalObject o => FormatObject(o.Properties),
    };

    private static string FormatArray(ImmutableArray<CanonicalValue> items)
    {
        var builder = new StringBuilder();
        builder.Append('[');
        for (var i = 0; i < items.Length; i++)
        {
            if (i > 0) builder.Append(',');
            builder.Append(Format(items[i]));
        }
        builder.Append(']');
        return builder.ToString();
    }

    private static string FormatObject(ImmutableDictionary<string, CanonicalValue> map)
    {
        var builder = new StringBuilder();
        builder.Append('{');
        var first = true;
        foreach (var pair in map.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!first) builder.Append(',');
            first = false;
            builder.Append(FormatString(pair.Key));
            builder.Append(':');
            builder.Append(Format(pair.Value));
        }
        builder.Append('}');
        return builder.ToString();
    }

    private static string FormatString(string text)
    {
        var builder = new StringBuilder(text.Length + 2);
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
        return builder.ToString();
    }
}
