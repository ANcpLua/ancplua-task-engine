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
    /// <summary>
    /// Deterministic output (two-space indent, <c>\n</c>, nulls written, readable Unicode) and strict
    /// input: unknown members, missing required members and nulls in non-nullable members fail.
    /// </summary>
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

    public static Result<EngineConfig, string> DeserializeConfig(string json, string source) =>
        Deserialize<EngineConfigWire>(json, source) switch
        {
            Ok<EngineConfigWire> ok => new Ok<EngineConfig>(ok.Value.ToCore()),
            Error<string> error => new Error<string>(error.Reason),
        };

    public static Result<ScanReport, string> DeserializeScanReport(string json, string source) =>
        Deserialize<ScanReportWire>(json, source) switch
        {
            Ok<ScanReportWire> ok => new Ok<ScanReport>(ok.Value.ToCore()),
            Error<string> error => new Error<string>(error.Reason),
        };

    public static Result<ScanResult, string> DeserializeScanResult(string json, string source) =>
        Deserialize<ScanResultWire>(json, source) switch
        {
            Ok<ScanResultWire> ok => new Ok<ScanResult>(ok.Value.ToCore()),
            Error<string> error => new Error<string>(error.Reason),
        };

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

    /// <summary>Parses JSON text into a pure <see cref="CanonicalValue"/> tree for SARIF and GitHub issue readers.</summary>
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

    /// <summary>
    /// Converts a <see cref="JsonElement"/> into a pure <see cref="CanonicalValue"/> tree. Duplicate keys
    /// keep the last value (matching <see cref="JsonElement.TryGetProperty(string, out JsonElement)"/>),
    /// and strings with unpaired UTF-16 surrogates are preserved as <see cref="CanonicalInvalidString"/>
    /// so unread fields never crash while read fields report a clean error.
    /// </summary>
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

    /// <summary>Converts a <see cref="JsonNode"/> into a canonical integer-only <see cref="CanonicalValue"/>.</summary>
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
            if (info.Properties[i] is { Set: null, AssociatedParameter: null })
            {
                info.Properties.RemoveAt(i);
            }
        }
    }

    private static Option<T> ToOption<T>(T? value) where T : class => value is not null ? new Some<T>(value) : new None();

    private static Option<T> ToOption<T>(T? value) where T : struct => value.HasValue ? new Some<T>(value.Value) : new None();

    // Read-only wire records keep System.Text.Json's native ReadStack intact (exact $.path, line and byte
    // position on errors) for the core models that carry optional Option<T> constructor parameters.
    private sealed record SourceLocationWire(string Path, int StartLine, int? StartColumn = null, int? EndLine = null, int? EndColumn = null)
    {
        public SourceLocation ToCore() => new(Path, StartLine, ToOption(StartColumn), ToOption(EndLine), ToOption(EndColumn));
    }

    private sealed record FindingWire(
        string RuleId,
        Severity Severity,
        string Message,
        SourceLocationWire Location,
        string? DefectKind = null,
        string? Anchor = null,
        string? Fingerprint = null,
        string? ScopeKey = null)
    {
        public Finding ToCore() => new(
            RuleId, Severity, Message, Location.ToCore(),
            ToOption(DefectKind), ToOption(Anchor), ToOption(Fingerprint), ToOption(ScopeKey));
    }

    private sealed record ScanReportWire(
        int SchemaVersion, string Kind, ToolRef Tool, string Commit, bool Complete, IReadOnlyList<FindingWire> Findings)
    {
        public ScanReport ToCore() => new(SchemaVersion, Kind, Tool, Commit, Complete, [.. Findings.Select(f => f is null ? null! : f.ToCore())]);
    }

    private sealed record NormalizedFindingWire(
        string FindingId,
        string RuleId,
        string DefectKind,
        Severity Severity,
        string Message,
        SourceLocationWire Location,
        string? Anchor = null,
        string? Fingerprint = null)
    {
        public NormalizedFinding ToCore() => new(
            FindingId, RuleId, DefectKind, Severity, Message, Location.ToCore(), ToOption(Anchor), ToOption(Fingerprint));
    }

    private sealed record TaskRecordWire(
        string TaskId,
        string ReadableKey,
        string RuleId,
        string DefectKind,
        string ScopeKey,
        string Title,
        string EvidenceHash,
        IReadOnlyList<NormalizedFindingWire> Findings,
        IReadOnlyList<string> AcceptanceCriteria)
    {
        public TaskRecord ToCore() => new(
            TaskId, ReadableKey, RuleId, DefectKind, ScopeKey, Title, EvidenceHash,
            [.. Findings.Select(f => f.ToCore())], [.. AcceptanceCriteria]);
    }

    private sealed record ScanResultWire(
        int SchemaVersion, RepositoryRef Repository, string Commit, RunInfo Run, IReadOnlyList<TaskRecordWire> Tasks)
    {
        public ScanResult ToCore() => new(SchemaVersion, Repository, Commit, Run, [.. Tasks.Select(t => t.ToCore())]);
    }

    private sealed record RuleConfigWire(string? DefectKind = null, string? Title = null, IReadOnlyList<string>? AcceptanceCriteria = null)
    {
        public RuleConfig ToCore() => new(
            ToOption(DefectKind),
            ToOption(Title),
            AcceptanceCriteria is not null ? new Some<ImmutableArray<string>>([.. AcceptanceCriteria]) : new None());
    }

    // Legacy `init` versions wrote computed `effectivePolicy` and `effectiveLabels` fields into config.json;
    // accept and ignore both when reading so existing repository configs keep working.
    private sealed record EngineConfigWire(
        int SchemaVersion,
        RepositoryRef Repository,
        string Grouping = EngineConfig.GroupByRule,
        PolicyConfig? Policy = null,
        string Writer = "local",
        IReadOnlyList<string>? Labels = null,
        IReadOnlyDictionary<string, RuleConfigWire>? Rules = null,
        PolicyConfig? EffectivePolicy = null,
        IReadOnlyList<string>? EffectiveLabels = null)
    {
        public EngineConfig ToCore()
        {
            _ = (EffectivePolicy, EffectiveLabels);
            return new EngineConfig(
                SchemaVersion,
                Repository,
                Grouping,
                ToOption(Policy),
                Writer,
                Labels is not null ? new Some<ImmutableArray<string>>([.. Labels]) : new None(),
                Rules is not null
                    ? new Some<ImmutableDictionary<string, RuleConfig>>(
                        Rules.ToImmutableDictionary(p => p.Key, p => p.Value is null ? null! : p.Value.ToCore(), StringComparer.Ordinal))
                    : new None());
        }
    }

    /// <summary>String-only, case-sensitive enum converter that rejects numeric and wrong-case enum values.</summary>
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

                // Delegate rejection to STJ's built-in enum converter so the outer ReadStack attaches
                // exact JSON Path, LineNumber and BytePositionInLine without throwing a bare JsonException.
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
                var value = JsonSerializer.Deserialize<T>(ref reader, options);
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
