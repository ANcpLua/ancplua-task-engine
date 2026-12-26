using System.Collections.Immutable;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Ancplua.TaskEngine.Core;
using Ancplua.TaskEngine.Core.Canonical;
using Ancplua.TaskEngine.Core.Config;
using Ancplua.TaskEngine.Core.Execution;
using Ancplua.TaskEngine.Core.Model;
using Ancplua.TaskEngine.Core.State;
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
        };
        options.Converters.Add(new StrictEnumConverter<Severity>(s => s switch
        {
            Severity.Error => "error",
            Severity.Warning => "warning",
            Severity.Note => "note",
            _ => "warning",
        }, s => s switch
        {
            "error" => Severity.Error,
            "warning" => Severity.Warning,
            "note" => Severity.Note,
            _ => null,
        }));
        options.Converters.Add(new StrictEnumConverter<OperationKind>(k => k switch
        {
            OperationKind.Create => "create",
            OperationKind.Update => "update",
            OperationKind.Reopen => "reopen",
            OperationKind.Resolve => "resolve",
            _ => "create",
        }, s => s switch
        {
            "create" => OperationKind.Create,
            "update" => OperationKind.Update,
            "reopen" => OperationKind.Reopen,
            "resolve" => OperationKind.Resolve,
            _ => null,
        }));
        options.Converters.Add(new StrictEnumConverter<OperationState>(st => st switch
        {
            OperationState.Prepared => "prepared",
            OperationState.Confirmed => "confirmed",
            OperationState.Failed => "failed",
            OperationState.Ambiguous => "ambiguous",
            OperationState.Abandoned => "abandoned",
            _ => "prepared",
        }, s => s switch
        {
            "prepared" => OperationState.Prepared,
            "confirmed" => OperationState.Confirmed,
            "failed" => OperationState.Failed,
            "ambiguous" => OperationState.Ambiguous,
            "abandoned" => OperationState.Abandoned,
            _ => null,
        }));
        options.Converters.Add(new OptionJsonConverterFactory());
        return options;
    }

    public static string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options) + "\n";

    public static string SerializeLine<T>(T value) => JsonSerializer.Serialize(value, LineOptions);

    public static string SerializeExport(TaskExport export) => Serialize(export);

    public static string SerializeScan(ScanResult scan) => Serialize(ScanResultDto.FromCore(scan));

    public static string SerializeConfig(EngineConfig config) => Serialize(EngineConfigDto.FromCore(config));

    public static string SerializeTask(TaskRecord task) => Serialize(TaskRecordDto.FromCore(task));

    public static string SerializeJournalEntryLine(JournalEntry entry) => SerializeLine(JournalEntryDto.FromCore(entry));

    public static string SerializeJournalList(ImmutableArray<JournalEntry> entries) =>
        Serialize(entries.Select(JournalEntryDto.FromCore).ToList());

    public static string SerializeJob(JobRecord job) => Serialize(job);

    public static Result<EngineConfig, string> DeserializeConfig(string json, string source) =>
        Deserialize<EngineConfigDto>(json, source) switch
        {
            Ok<EngineConfigDto> ok => new Ok<EngineConfig>(ok.Value.ToCore()),
            Error<string> error => new Error<string>(error.Reason),
        };

    public static Result<ScanReport, string> DeserializeScanReport(string json, string source) =>
        Deserialize<ScanReportDto>(json, source) switch
        {
            Ok<ScanReportDto> ok => new Ok<ScanReport>(ok.Value.ToCore()),
            Error<string> error => new Error<string>(error.Reason),
        };

    public static Result<ScanResult, string> DeserializeScanResult(string json, string source) =>
        Deserialize<ScanResultDto>(json, source) switch
        {
            Ok<ScanResultDto> ok => new Ok<ScanResult>(ok.Value.ToCore()),
            Error<string> error => new Error<string>(error.Reason),
        };

    public static Result<JobRecord, string> DeserializeJob(string json, string source) =>
        Deserialize<JobRecord>(json, source);

    public static Option<JournalEntry> TryDeserializeJournalLine(string line)
    {
        try
        {
            var dto = JsonSerializer.Deserialize<JournalEntryDto>(line, LineOptions);
            return dto is not null ? new Some<JournalEntry>(dto.ToCore()) : new None();
        }
        catch (JsonException)
        {
            return new None();
        }
    }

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

    /// <summary>Converts parsed JSON into a pure <see cref="CanonicalValue"/>; rejects floating-point numbers.</summary>
    public static Result<CanonicalValue, string> FromJsonNode(JsonNode? node)
    {
        switch (node)
        {
            case null:
                return new Ok<CanonicalValue>(CanonicalNull.Instance);
            case JsonObject obj:
            {
                var builder = ImmutableDictionary.CreateBuilder<string, CanonicalValue>(StringComparer.Ordinal);
                foreach (var pair in obj)
                {
                    switch (FromJsonNode(pair.Value))
                    {
                        case Ok<CanonicalValue> ok:
                            builder[pair.Key] = ok.Value;
                            break;
                        case Error<string> error:
                            return new Error<string>(error.Reason);
                    }
                }
                return new Ok<CanonicalValue>(new CanonicalObject(builder.ToImmutable()));
            }
            case JsonArray array:
            {
                var builder = ImmutableArray.CreateBuilder<CanonicalValue>(array.Count);
                foreach (var item in array)
                {
                    switch (FromJsonNode(item))
                    {
                        case Ok<CanonicalValue> ok:
                            builder.Add(ok.Value);
                            break;
                        case Error<string> error:
                            return new Error<string>(error.Reason);
                    }
                }
                return new Ok<CanonicalValue>(new CanonicalArray(builder.ToImmutable()));
            }
            case JsonValue value when value.TryGetValue(out string? s):
                return new Ok<CanonicalValue>(new CanonicalString(s));
            case JsonValue value when value.TryGetValue(out bool b):
                return new Ok<CanonicalValue>(new CanonicalBool(b));
            case JsonValue value when value.TryGetValue(out long l):
                return new Ok<CanonicalValue>(new CanonicalInt(l));
            default:
                return new Error<string>($"Canonical JSON allows strings, booleans, integers and null, not '{node.ToJsonString()}'.");
        }
    }

    private static Option<T> ToOption<T>(T? value) where T : class => value is not null ? new Some<T>(value) : new None();

    private static Option<T> ToOption<T>(T? value) where T : struct => value.HasValue ? new Some<T>(value.Value) : new None();

    private static T? FromOption<T>(Option<T> option) where T : class => option switch { Some<T> s => s.Value, None => null };

    private static T? FromOptionStruct<T>(Option<T> option) where T : struct => option switch { Some<T> s => s.Value, None => null };

    private sealed record RepositoryRefDto(string Host, string Owner, string Name, long Id)
    {
        public RepositoryRef ToCore() => new(Host, Owner, Name, Id);
        public static RepositoryRefDto FromCore(RepositoryRef r) => new(r.Host, r.Owner, r.Name, r.Id);
    }

    private sealed record SourceLocationDto(string Path, int StartLine, int? StartColumn = null, int? EndLine = null, int? EndColumn = null)
    {
        public SourceLocation ToCore() => new(Path, StartLine, ToOption(StartColumn), ToOption(EndLine), ToOption(EndColumn));
        public static SourceLocationDto FromCore(SourceLocation l) => new(l.Path, l.StartLine, FromOptionStruct(l.StartColumn), FromOptionStruct(l.EndLine), FromOptionStruct(l.EndColumn));
    }

    private sealed record FindingDto(
        string RuleId,
        Severity Severity,
        string Message,
        SourceLocationDto Location,
        string? DefectKind = null,
        string? Anchor = null,
        string? Fingerprint = null,
        string? ScopeKey = null)
    {
        public Finding ToCore() => new(RuleId, Severity, Message, Location.ToCore(), ToOption(DefectKind), ToOption(Anchor), ToOption(Fingerprint), ToOption(ScopeKey));
    }

    private sealed record ScanReportDto(int SchemaVersion, string Kind, ToolRef Tool, string Commit, bool Complete, IReadOnlyList<FindingDto> Findings)
    {
        public ScanReport ToCore() => new(SchemaVersion, Kind, Tool, Commit, Complete, [.. Findings.Select(f => f.ToCore())]);
    }

    private sealed record NormalizedFindingDto(
        string FindingId,
        string RuleId,
        string DefectKind,
        Severity Severity,
        string Message,
        SourceLocationDto Location,
        string? Anchor = null,
        string? Fingerprint = null)
    {
        public NormalizedFinding ToCore() => new(FindingId, RuleId, DefectKind, Severity, Message, Location.ToCore(), ToOption(Anchor), ToOption(Fingerprint));
        public static NormalizedFindingDto FromCore(NormalizedFinding f) => new(
            f.FindingId, f.RuleId, f.DefectKind, f.Severity, f.Message, SourceLocationDto.FromCore(f.Location), FromOption(f.Anchor), FromOption(f.Fingerprint));
    }

    private sealed record RunInfoDto(string RunKey, bool Complete, ToolRef Tool, IReadOnlyList<InputFile> Inputs)
    {
        public RunInfo ToCore() => new(RunKey, Complete, Tool, [.. Inputs]);
        public static RunInfoDto FromCore(RunInfo r) => new(r.RunKey, r.Complete, r.Tool, r.Inputs);
    }

    private sealed record TaskRecordDto(
        string TaskId,
        string ReadableKey,
        string RuleId,
        string DefectKind,
        string ScopeKey,
        string Title,
        string EvidenceHash,
        IReadOnlyList<NormalizedFindingDto> Findings,
        IReadOnlyList<string> AcceptanceCriteria)
    {
        public TaskRecord ToCore() => new(
            TaskId, ReadableKey, RuleId, DefectKind, ScopeKey, Title, EvidenceHash,
            [.. Findings.Select(f => f.ToCore())], [.. AcceptanceCriteria]);
        public static TaskRecordDto FromCore(TaskRecord t) => new(
            t.TaskId, t.ReadableKey, t.RuleId, t.DefectKind, t.ScopeKey, t.Title, t.EvidenceHash,
            t.Findings.Select(NormalizedFindingDto.FromCore).ToList(), t.AcceptanceCriteria);
    }

    private sealed record ScanResultDto(int SchemaVersion, RepositoryRefDto Repository, string Commit, RunInfoDto Run, IReadOnlyList<TaskRecordDto> Tasks)
    {
        public ScanResult ToCore() => new(SchemaVersion, Repository.ToCore(), Commit, Run.ToCore(), [.. Tasks.Select(t => t.ToCore())]);
        public static ScanResultDto FromCore(ScanResult s) => new(
            s.SchemaVersion, RepositoryRefDto.FromCore(s.Repository), s.Commit, RunInfoDto.FromCore(s.Run),
            s.Tasks.Select(TaskRecordDto.FromCore).ToList());
    }

    private sealed record RuleConfigDto(string? DefectKind = null, string? Title = null, IReadOnlyList<string>? AcceptanceCriteria = null)
    {
        public RuleConfig ToCore() => new(
            ToOption(DefectKind),
            ToOption(Title),
            AcceptanceCriteria is not null ? new Some<ImmutableArray<string>>([.. AcceptanceCriteria]) : new None());
        public static RuleConfigDto FromCore(RuleConfig r) => new(
            FromOption(r.DefectKind),
            FromOption(r.Title),
            r.AcceptanceCriteria switch { Some<ImmutableArray<string>> c => c.Value, None => null });
    }

    private sealed record EngineConfigDto(
        int SchemaVersion,
        RepositoryRefDto Repository,
        string Grouping = EngineConfig.GroupByRule,
        PolicyConfig? Policy = null,
        string Writer = "local",
        IReadOnlyList<string>? Labels = null,
        IReadOnlyDictionary<string, RuleConfigDto>? Rules = null)
    {
        public EngineConfig ToCore() => new(
            SchemaVersion,
            Repository.ToCore(),
            Grouping,
            ToOption(Policy),
            Writer,
            Labels is not null ? new Some<ImmutableArray<string>>([.. Labels]) : new None(),
            Rules is not null
                ? new Some<ImmutableDictionary<string, RuleConfig>>(
                    Rules.ToImmutableDictionary(p => p.Key, p => p.Value.ToCore(), StringComparer.Ordinal))
                : new None());

        public static EngineConfigDto FromCore(EngineConfig c) => new(
            c.SchemaVersion,
            RepositoryRefDto.FromCore(c.Repository),
            c.Grouping,
            FromOption(c.Policy),
            c.Writer,
            c.Labels switch { Some<ImmutableArray<string>> l => l.Value, None => null },
            c.Rules switch
            {
                Some<ImmutableDictionary<string, RuleConfig>> r => r.Value.ToDictionary(p => p.Key, p => RuleConfigDto.FromCore(p.Value), StringComparer.Ordinal),
                None => null,
            });
    }

    private sealed record JournalEntryDto(
        string OpId,
        string TaskId,
        OperationKind Kind,
        OperationState State,
        long? IssueNumber,
        string? Detail,
        DateTimeOffset At)
    {
        public JournalEntry ToCore() => new(OpId, TaskId, Kind, State, ToOption(IssueNumber), ToOption(Detail), At);
        public static JournalEntryDto FromCore(JournalEntry e) => new(
            e.OpId, e.TaskId, e.Kind, e.State, FromOptionStruct(e.IssueNumber), FromOption(e.Detail), e.At);
    }

    private sealed class StrictEnumConverter<TEnum>(Func<TEnum, string> format, Func<string, TEnum?> parse) : JsonConverter<TEnum>
        where TEnum : struct, Enum
    {
        public override TEnum Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
            {
                throw new JsonException($"Expected string for {typeof(TEnum).Name}.");
            }
            var text = reader.GetString() ?? "";
            return parse(text) ?? throw new JsonException($"Invalid {typeof(TEnum).Name} value '{text}'.");
        }

        public override void Write(Utf8JsonWriter writer, TEnum value, JsonSerializerOptions options) =>
            writer.WriteStringValue(format(value));
    }

    private sealed class OptionJsonConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert(Type typeToConvert) =>
            typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(Option<>);

        public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
        {
            var inner = typeToConvert.GetGenericArguments()[0];
            return (JsonConverter)Activator.CreateInstance(typeof(OptionJsonConverter<>).MakeGenericType(inner))!;
        }

        private sealed class OptionJsonConverter<T> : JsonConverter<Option<T>> where T : notnull
        {
            public override bool HandleNull => true;

            public override Option<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                if (reader.TokenType == JsonTokenType.Null) return new None();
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
