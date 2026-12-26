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
        options.Converters.Add(new StrictEnumConverterFactory());
        options.Converters.Add(new OptionJsonConverterFactory());
        return options;
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options) + "\n";

    public static string SerializeLine<T>(T value) => JsonSerializer.Serialize(value, LineOptions);

    public static Result<T, string> Deserialize<T>(string json, string source) where T : notnull
    {
        try
        {
            var value = JsonSerializer.Deserialize<T>(json, Options);
            return value is not null
                ? new Ok<T>(value)
                : new Error<string>($"{source}: the file holds JSON null.");
        }
        catch (JsonException e)
        {
            return new Error<string>($"{source}: {e.Message}");
        }
    }

    public static Option<T> TryDeserializeLine<T>(string line) where T : notnull
    {
        try
        {
            var value = JsonSerializer.Deserialize<T>(line, LineOptions);
            return value is not null ? new Some<T>(value) : new None();
        }
        catch (JsonException)
        {
            return new None();
        }
    }

    public static Result<CanonicalValue, string> ParseTree(string json, string source)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return new Ok<CanonicalValue>(FromJsonElement(document.RootElement));
        }
        catch (JsonException e)
        {
            return new Error<string>($"{source}: {e.Message}");
        }
    }

    public static CanonicalValue FromJsonElement(JsonElement el)
    {
        switch (el.ValueKind)
        {
            case JsonValueKind.True:
                return new CanonicalBool(true);
            case JsonValueKind.False:
                return new CanonicalBool(false);
            case JsonValueKind.String:
                try
                {
                    return new CanonicalString(el.GetString() ?? "");
                }
                catch (InvalidOperationException)
                {
                    return CanonicalInvalidString.Instance;
                }
            case JsonValueKind.Number:
                return el.TryGetInt64(out var integer)
                    ? new CanonicalInt(integer)
                    : new CanonicalNumber(el.GetDouble());
            case JsonValueKind.Array:
                var items = ImmutableArray.CreateBuilder<CanonicalValue>(el.GetArrayLength());
                foreach (var item in el.EnumerateArray())
                {
                    items.Add(FromJsonElement(item));
                }
                return new CanonicalArray(items.ToImmutable());
            case JsonValueKind.Object:
                var properties = ImmutableDictionary.CreateBuilder<string, CanonicalValue>(StringComparer.Ordinal);
                foreach (var prop in el.EnumerateObject())
                {
                    properties[prop.Name] = FromJsonElement(prop.Value);
                }
                return new CanonicalObject(properties.ToImmutable());
            default:
                return CanonicalNull.Instance;
        }
    }

    public static Result<CanonicalValue, string> FromJsonNode(JsonNode? node)
    {
        if (node is null)
        {
            return new Ok<CanonicalValue>(CanonicalNull.Instance);
        }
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
        {
            var property = info.Properties[i];
            if (property is { Set: null, AssociatedParameter: null })
            {
                if (info.Type == typeof(EngineConfig) && property.Name is "effectivePolicy" or "effectiveLabels")
                {
                    property.ShouldSerialize = static (_, _) => false;
                }
                else
                {
                    info.Properties.RemoveAt(i);
                }
            }
        }
    }

    private sealed class StrictEnumConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) => typeToConvert.IsEnum;

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(StrictEnumConverter<>).MakeGenericType(typeToConvert))!;

        private sealed class StrictEnumConverter<TEnum> : JsonConverter<TEnum> where TEnum : struct, Enum
        {
            private static readonly Dictionary<string, TEnum> ByName =
                Enum.GetValues<TEnum>().ToDictionary(v => JsonNamingPolicy.CamelCase.ConvertName(v.ToString()), StringComparer.Ordinal);
            private static readonly Dictionary<TEnum, string> ToName = ByName.ToDictionary(p => p.Value, p => p.Key);
            private static readonly JsonConverter<TEnum> BuiltIn =
                (JsonConverter<TEnum>)new JsonStringEnumConverter<TEnum>(JsonNamingPolicy.CamelCase, allowIntegerValues: false)
                    .CreateConverter(typeof(TEnum), JsonSerializerOptions.Default);

            public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                if (reader.TokenType == JsonTokenType.String
                    && reader.GetString() is { } name
                    && ByName.TryGetValue(name, out var value))
                {
                    return value;
                }

                // Custom converters throwing JsonException(message) lose JSON Path/line/byte info (https://github.com/dotnet/runtime/issues/79755);
                // delegating to BuiltIn.Read attaches them without a bare JsonException(). Remove once runtime issue 79755 ships.
                var invalid = new Utf8JsonReader("\"__invalid__\""u8);
                invalid.Read();
                return BuiltIn.Read(ref invalid, typeToConvert, options);
            }

            public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options) =>
                writer.WriteStringValue(ToName[value]);
        }
    }

    private sealed class OptionJsonConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) =>
            typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(Option<>);

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
            (JsonConverter)Activator.CreateInstance(typeof(OptionJsonConverter<>).MakeGenericType(typeToConvert.GetGenericArguments()[0]))!;

        private sealed class OptionJsonConverter<T> : JsonConverter<Option<T>> where T : notnull
        {
            public override bool HandleNull => true;

            public override Option<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                if (reader.TokenType == JsonTokenType.Null)
                {
                    return new None();
                }
                var converter = (JsonConverter<T>)options.GetConverter(typeof(T));
                var value = converter.Read(ref reader, typeof(T), options);
                return value is not null ? new Some<T>(value) : new None();
            }

            public override void Write(Utf8JsonWriter writer, Option<T> value, JsonSerializerOptions options)
            {
                switch (value)
                {
                    case Some<T> some:
                        JsonSerializer.Serialize(writer, some.Value, options);
                        break;
                    case None:
                        writer.WriteNullValue();
                        break;
                }
            }
        }
    }
}

public static class EngineInfo
{
    public const string Name = EngineConstants.Name;

    public static string Version { get; } =
        typeof(EngineInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? throw new InvalidOperationException("The engine assembly has no informational version.");

    public static GeneratorInfo Generator => new(Name, Version);
}

public class EngineException(string message, Exception? inner = null) : Exception(message, inner);
