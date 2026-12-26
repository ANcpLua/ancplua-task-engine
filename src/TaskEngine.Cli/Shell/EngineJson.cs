using System.Collections.Immutable;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Ancplua.TaskEngine.Core;
using Ancplua.TaskEngine.Core.Canonical;
using Ancplua.TaskEngine.Core.Config;
using Ancplua.TaskEngine.Core.Model;
using Fprog;

namespace Ancplua.TaskEngine;

/// <summary>JSON settings and serialization boundary shared by every file the CLI shell reads or writes.</summary>
public static class EngineJson
{
    public static readonly JsonSerializerOptions Options = CreateOptions(indented: true);
    public static readonly JsonSerializerOptions LineOptions = CreateOptions(indented: false);

    private static JsonSerializerOptions CreateOptions(bool indented)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = indented,
            IndentSize = 2,
            NewLine = "\n",
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            NumberHandling = JsonNumberHandling.Strict,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            RespectNullableAnnotations = true,
            RespectRequiredConstructorParameters = true,
            PropertyNameCaseInsensitive = false,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { ExcludeComputedProperties } },
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.Converters.Add(new OptionJsonConverterFactory());
        options.Converters.Add(new OptionCtorConverterFactory());
        return options;
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options) + "\n";
    public static string SerializeLine<T>(T value) => JsonSerializer.Serialize(value, LineOptions);

    public static Result<T, string> Deserialize<T>(string json, string source) where T : notnull
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options) is { } value
                ? new Ok<T>(value)
                : new Error<string>($"{source}: the file holds JSON null.");
        }
        catch (JsonException e) { return new Error<string>($"{source}: {e.Message}"); }
    }

    public static Option<T> TryDeserializeLine<T>(string line) where T : notnull
    {
        try { return JsonSerializer.Deserialize<T>(line, LineOptions) is { } value ? new Some<T>(value) : new None(); }
        catch (JsonException) { return new None(); }
    }

    /// <summary>Parses JSON text into a pure <see cref="CanonicalValue"/> tree for SARIF and GitHub issue readers.</summary>
    public static Result<CanonicalValue, string> ParseTree(string json, string source)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return new Ok<CanonicalValue>(FromJsonElement(doc.RootElement));
        }
        catch (JsonException e)
        {
            return new Error<string>($"{source}: {e.Message}");
        }
    }

    public static CanonicalValue FromJsonElement(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.True => new CanonicalBool(true),
        JsonValueKind.False => new CanonicalBool(false),
        JsonValueKind.String => new CanonicalString(el.GetString() ?? ""),
        JsonValueKind.Number => el.TryGetInt64(out var i) ? new CanonicalInt(i) : new CanonicalNumber(el.GetDouble()),
        JsonValueKind.Array => new CanonicalArray(el.EnumerateArray().Select(FromJsonElement).ToImmutableArray()),
        JsonValueKind.Object => new CanonicalObject(el.EnumerateObject().ToImmutableDictionary(p => p.Name, p => FromJsonElement(p.Value), StringComparer.Ordinal)),
        _ => CanonicalNull.Instance,
    };

    /// <summary>Converts a <see cref="JsonNode"/> into a canonical integer-only <see cref="CanonicalValue"/>.</summary>
    public static Result<CanonicalValue, string> FromJsonNode(JsonNode? node)
    {
        if (node is null) return new Ok<CanonicalValue>(CanonicalNull.Instance);
        var value = FromJsonElement(JsonSerializer.SerializeToElement(node));
        return CanonicalJson.Encode(value) switch
        {
            Ok<ImmutableArray<byte>> => new Ok<CanonicalValue>(value),
            Error<string> => new Error<string>($"Canonical JSON allows strings, booleans, integers and null, not '{node.ToJsonString()}'."),
        };
    }

    private static void ExcludeComputedProperties(JsonTypeInfo info)
    {
        if (info.Kind != JsonTypeInfoKind.Object) return;
        for (var i = info.Properties.Count - 1; i >= 0; i--)
            if (info.Properties[i] is { Set: null, AssociatedParameter: null }) info.Properties.RemoveAt(i);
    }

    private static bool IsOptionType(Type t) => t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Option<>);

    private sealed class OptionJsonConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type t) => IsOptionType(t);
        public override JsonConverter CreateConverter(Type t, JsonSerializerOptions o) =>
            (JsonConverter)Activator.CreateInstance(typeof(Converter<>).MakeGenericType(t.GetGenericArguments()[0]))!;

        private sealed class Converter<T> : JsonConverter<Option<T>> where T : notnull
        {
            public override bool HandleNull => true;
            public override Option<T> Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) =>
                r.TokenType == JsonTokenType.Null ? new None() : JsonSerializer.Deserialize<T>(ref r, o) is { } v ? new Some<T>(v) : new None();
            public override void Write(Utf8JsonWriter w, Option<T> v, JsonSerializerOptions o)
            {
                switch (v) { case Some<T> s: JsonSerializer.Serialize(w, s.Value, o); break; case None: w.WriteNullValue(); break; }
            }
        }
    }

    private sealed class OptionCtorConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type t) => t.GetConstructors() is [var ctor] && ctor.GetParameters().Any(p => IsOptionType(p.ParameterType));
        public override JsonConverter CreateConverter(Type t, JsonSerializerOptions o) =>
            (JsonConverter)Activator.CreateInstance(typeof(Converter<>).MakeGenericType(t))!;

        private sealed class Converter<T> : JsonConverter<T>
        {
            private sealed record Member(string JsonName, Type ParamType, PropertyInfo Prop, bool IsOption, bool IsNullable, object? Default);
            private static readonly ConstructorInfo Ctor = typeof(T).GetConstructors()[0];
            private static readonly Member[] Members = BuildMembers();
            private static readonly HashSet<string> Names = Members.Select(m => m.JsonName).ToHashSet(StringComparer.Ordinal);
            private static object NoneFor<TV>() where TV : notnull => (Option<TV>)new None();

            private static Member[] BuildMembers()
            {
                var nc = new NullabilityInfoContext();
                return Ctor.GetParameters().Select(p =>
                {
                    var name = JsonNamingPolicy.CamelCase.ConvertName(p.Name!);
                    var prop = typeof(T).GetProperty(p.Name!, BindingFlags.Public | BindingFlags.Instance | BindingFlags.IgnoreCase)!;
                    var isOpt = IsOptionType(p.ParameterType);
                    object? def = isOpt ? typeof(Converter<T>).GetMethod(nameof(NoneFor), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(p.ParameterType.GetGenericArguments()[0]).Invoke(null, null)
                        : p.HasDefaultValue ? p.DefaultValue
                        : typeof(T) == typeof(EngineConfig) && name == "grouping" ? EngineConfig.GroupByRule
                        : typeof(T) == typeof(EngineConfig) && name == "writer" ? "local" : null;
                    return new Member(name, p.ParameterType, prop, isOpt, nc.Create(p).ReadState == NullabilityState.Nullable, def);
                }).ToArray();
            }

            public override T Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
            {
                using var doc = JsonDocument.ParseValue(ref r);
                if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException($"Expected JSON object for {typeof(T).Name}.");
                foreach (var prop in doc.RootElement.EnumerateObject())
                    if (!Names.Contains(prop.Name)) throw new JsonException($"Unknown property '{prop.Name}' on {typeof(T).Name}.");
                var args = new object?[Members.Length];
                for (var i = 0; i < Members.Length; i++)
                {
                    var m = Members[i];
                    if (doc.RootElement.TryGetProperty(m.JsonName, out var el))
                    {
                        if (el.ValueKind == JsonValueKind.Null && !m.IsOption && !m.IsNullable) throw new JsonException($"Property '{m.JsonName}' must not be null.");
                        args[i] = JsonSerializer.Deserialize(el, m.ParamType, o);
                    }
                    else if (m.IsOption || m.Default is not null) args[i] = m.Default;
                    else throw new JsonException($"Missing required property '{m.JsonName}' on {typeof(T).Name}.");
                }
                return (T)Ctor.Invoke(args);
            }

            public override void Write(Utf8JsonWriter w, T v, JsonSerializerOptions o)
            {
                w.WriteStartObject();
                foreach (var m in Members) { w.WritePropertyName(m.JsonName); JsonSerializer.Serialize(w, m.Prop.GetValue(v), m.Prop.PropertyType, o); }
                w.WriteEndObject();
            }
        }
    }
}

/// <summary>The engine's name and version as they appear in every export.</summary>
public static class EngineInfo
{
    public const string Name = EngineConstants.Name;
    public static string Version { get; } =
        typeof(EngineInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? throw new InvalidOperationException("The engine assembly has no informational version.");
    public static GeneratorInfo Generator => new(Name, Version);
}

/// <summary>A failure the CLI reports as a message, without a stack trace.</summary>
public class EngineException(string message, Exception? inner = null) : Exception(message, inner);
