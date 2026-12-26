using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Unicode;
using Fprog;

namespace Ancplua.TaskEngine.Core.Canonical;

/// <summary>An immutable JSON value tree shared by canonical hashing, SARIF import and GitHub issue parsing.</summary>
public closed class CanonicalValue
{
    public Option<CanonicalValue> Prop(string name) => this switch
    {
        CanonicalObject o when o.Properties.TryGetValue(name, out var value) => new Some<CanonicalValue>(value),
        CanonicalNull or CanonicalString or CanonicalInvalidString or CanonicalBool or CanonicalInt or CanonicalNumber or CanonicalArray or CanonicalObject
            => new None(),
    };

    public Option<string> AsString() => this switch
    {
        CanonicalString s => new Some<string>(s.Value),
        CanonicalNull or CanonicalInvalidString or CanonicalBool or CanonicalInt or CanonicalNumber or CanonicalArray or CanonicalObject
            => new None(),
    };

    public bool IsInvalidString() => this switch
    {
        CanonicalInvalidString => true,
        CanonicalNull or CanonicalString or CanonicalBool or CanonicalInt or CanonicalNumber or CanonicalArray or CanonicalObject
            => false,
    };

    public Option<long> AsInt() => this switch
    {
        CanonicalInt n => new Some<long>(n.Value),
        CanonicalNull or CanonicalString or CanonicalInvalidString or CanonicalBool or CanonicalNumber or CanonicalArray or CanonicalObject
            => new None(),
    };

    public Option<CanonicalObject> AsObject() => this switch
    {
        CanonicalObject o => new Some<CanonicalObject>(o),
        CanonicalNull or CanonicalString or CanonicalInvalidString or CanonicalBool or CanonicalInt or CanonicalNumber or CanonicalArray
            => new None(),
    };

    public bool IsObject() => this switch
    {
        CanonicalObject => true,
        CanonicalNull or CanonicalString or CanonicalInvalidString or CanonicalBool or CanonicalInt or CanonicalNumber or CanonicalArray
            => false,
    };

    public Option<CanonicalObject> PropObj(string name) => Prop(name) switch
    {
        Some<CanonicalValue> v => v.Value.AsObject(),
        None => new None(),
    };

    public Option<string> Str(string name) => Prop(name) switch
    {
        Some<CanonicalValue> v => v.Value.AsString(),
        None => new None(),
    };

    /// <summary>Reads a string property and fails cleanly if the JSON string held an unpaired UTF-16 surrogate.</summary>
    public Result<Option<string>, string> ReadStr(string name, string source) => Prop(name) switch
    {
        None => new Ok<Option<string>>(new None()),
        Some<CanonicalValue> v when v.Value.IsInvalidString() =>
            new Error<string>($"{source}: field '{name}' contains an unpaired UTF-16 surrogate."),
        Some<CanonicalValue> v => new Ok<Option<string>>(v.Value.AsString()),
    };

    public Option<bool> Bool(string name) => Prop(name) switch
    {
        Some<CanonicalValue> { Value: CanonicalBool b } => new Some<bool>(b.Value),
        Some<CanonicalValue> or None => new None(),
    };

    public ImmutableArray<CanonicalValue> Arr(string name) => Prop(name) switch
    {
        Some<CanonicalValue> { Value: CanonicalArray a } => a.Items,
        Some<CanonicalValue> or None => [],
    };
}

public sealed class CanonicalNull : CanonicalValue
{
    public static readonly CanonicalNull Instance = new();
}

/// <summary>A JSON string containing an unpaired UTF-16 surrogate; ignored if never read, rejected if read.</summary>
public sealed class CanonicalInvalidString : CanonicalValue
{
    public static readonly CanonicalInvalidString Instance = new();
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

public sealed class CanonicalNumber(double value) : CanonicalValue
{
    public double Value { get; } = value;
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
    public static CanonicalValue Str(string value) => new CanonicalString(value);

    public static CanonicalValue Int(long value) => new CanonicalInt(value);

    public static CanonicalValue Bool(bool value) => new CanonicalBool(value);

    public static CanonicalValue Array(params CanonicalValue[] items) => new CanonicalArray([.. items]);

    public static CanonicalObject Obj(params (string Key, CanonicalValue Value)[] entries) =>
        new(ImmutableDictionary<string, CanonicalValue>.Empty.WithComparers(StringComparer.Ordinal)
            .SetItems(entries.Select(e => new KeyValuePair<string, CanonicalValue>(e.Key, e.Value))));

    public static CanonicalValue OptionalString(Option<string> value) => value switch
    {
        Some<string> s => new CanonicalString(s.Value),
        None => CanonicalNull.Instance,
    };

    public static CanonicalValue OptionalInt(Option<int> value) => value switch
    {
        Some<int> n => new CanonicalInt(n.Value),
        None => CanonicalNull.Instance,
    };

    /// <summary>Encodes a <see cref="CanonicalValue"/> as strict UTF-8 bytes; rejects floating-point numbers and lone surrogates.</summary>
    public static Result<ImmutableArray<byte>, string> Encode(CanonicalValue value)
    {
        if (ContainsFloat(value))
        {
            return new Error<string>("Canonical JSON allows strings, booleans, integers and null, not floating-point numbers.");
        }
        if (ContainsInvalidString(value))
        {
            return new Error<string>("Canonical JSON text contains an unpaired UTF-16 surrogate.");
        }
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
        CanonicalNull or CanonicalInvalidString => "null",
        CanonicalString s => FormatString(s.Value),
        CanonicalBool b => b.Value ? "true" : "false",
        CanonicalInt n => n.Value.ToString(CultureInfo.InvariantCulture),
        CanonicalNumber n => n.Value.ToString("R", CultureInfo.InvariantCulture),
        CanonicalArray a => "[" + string.Join(",", a.Items.Select(Format)) + "]",
        CanonicalObject o => "{" + string.Join(",", o.Properties
            .OrderBy(p => p.Key, StringComparer.Ordinal)
            .Select(p => FormatString(p.Key) + ":" + Format(p.Value))) + "}",
    };

    private static bool ContainsFloat(CanonicalValue value) => value switch
    {
        CanonicalNumber => true,
        CanonicalArray a => a.Items.Any(ContainsFloat),
        CanonicalObject o => o.Properties.OrderBy(p => p.Key, StringComparer.Ordinal).Any(p => ContainsFloat(p.Value)),
        CanonicalNull or CanonicalString or CanonicalInvalidString or CanonicalBool or CanonicalInt => false,
    };

    private static bool ContainsInvalidString(CanonicalValue value) => value switch
    {
        CanonicalInvalidString => true,
        CanonicalArray a => a.Items.Any(ContainsInvalidString),
        CanonicalObject o => o.Properties.OrderBy(p => p.Key, StringComparer.Ordinal).Any(p => ContainsInvalidString(p.Value)),
        CanonicalNull or CanonicalString or CanonicalBool or CanonicalInt or CanonicalNumber => false,
    };

    private static string FormatString(string text)
    {
        var builder = new StringBuilder(text.Length + 2);
        builder.Append('"');
        foreach (var c in text)
        {
            if (c == '"')
            {
                builder.Append("\\\"");
            }
            else if (c == '\\')
            {
                builder.Append("\\\\");
            }
            else if (c < ' ')
            {
                builder.Append("\\u00").Append(((int)c).ToString("x2", CultureInfo.InvariantCulture));
            }
            else
            {
                builder.Append(c);
            }
        }
        builder.Append('"');
        return builder.ToString();
    }
}
