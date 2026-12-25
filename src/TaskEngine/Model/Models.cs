using System.Text.Json.Serialization;

namespace Ancplua.TaskEngine.Model;

[JsonConverter(typeof(StrictStringEnumConverter<Severity>))]
public enum Severity
{
    [JsonStringEnumMemberName("error")] Error,
    [JsonStringEnumMemberName("warning")] Warning,
    [JsonStringEnumMemberName("note")] Note,
}

/// <summary>A GitHub repository. Tasks are keyed by <see cref="StableId"/>, so a rename keeps them.</summary>
public sealed record RepositoryRef(string Host, string Owner, string Name, long Id)
{
    [JsonIgnore]
    public string StableId => $"{Host}/{Id}";

    [JsonIgnore]
    public string FullName => $"{Owner}/{Name}";
}

public sealed record ToolRef(string Name, string Version)
{
    public override string ToString() => $"{Name}@{Version}";
}

public sealed record SourceLocation(string Path, int StartLine, int? StartColumn = null, int? EndLine = null, int? EndColumn = null);

/// <summary>A finding as a scan report states it (schemas/finding.schema.json). Text is untrusted.</summary>
public sealed record Finding(
    string RuleId,
    Severity Severity,
    string Message,
    SourceLocation Location,
    string? DefectKind = null,
    string? Anchor = null,
    string? Fingerprint = null,
    string? ScopeKey = null);

/// <summary>The engine's input format (schemas/scan-report.schema.json).</summary>
public sealed record ScanReport(int SchemaVersion, string Kind, ToolRef Tool, string Commit, bool Complete, IReadOnlyList<Finding> Findings)
{
    public const string KindName = "ancplua.scan-report";
}

public sealed record InputFile(string Name, string Sha256);

/// <summary>A finding after normalization, with its identity. Field order is the export's order.</summary>
public sealed record NormalizedFinding(
    string FindingId,
    string RuleId,
    string DefectKind,
    Severity Severity,
    string Message,
    SourceLocation Location,
    string? Anchor,
    string? Fingerprint);

public sealed record RunInfo(string RunKey, bool Complete, ToolRef Tool, IReadOnlyList<InputFile> Inputs);

public sealed record TaskRecord(
    string TaskId,
    string ReadableKey,
    string RuleId,
    string DefectKind,
    string ScopeKey,
    string Title,
    string EvidenceHash,
    IReadOnlyList<NormalizedFinding> Findings,
    IReadOnlyList<string> AcceptanceCriteria)
{
    [JsonIgnore]
    public string ShortId => TaskId[..12];
}

/// <summary>One stored scan: what <c>scan</c> writes and every other command reads.</summary>
public sealed record ScanResult(int SchemaVersion, RepositoryRef Repository, string Commit, RunInfo Run, IReadOnlyList<TaskRecord> Tasks)
{
    public const int CurrentSchemaVersion = 1;
}

public sealed record GeneratorInfo(string Name, string Version);

public sealed record EnvelopeRepository(string Host, string Owner, string Name, long Id, string StableId);

public sealed record EnvelopeTask(
    string TaskId,
    string ShortId,
    string ReadableKey,
    string RuleId,
    string DefectKind,
    string ScopeKey,
    string Title,
    string EvidenceHash,
    IReadOnlyList<NormalizedFinding> Findings,
    IReadOnlyList<string> AcceptanceCriteria,
    string PromptMarkdown);

/// <summary>schemas/task-envelope.schema.json.</summary>
public sealed record TaskEnvelope(
    int SchemaVersion,
    string Kind,
    GeneratorInfo Generator,
    EnvelopeRepository Repository,
    string BaseCommit,
    RunInfo Run,
    EnvelopeTask Task)
{
    public const string KindName = "ancplua.task-envelope";
}

/// <summary>schemas/task-export.schema.json.</summary>
public sealed record TaskExport(int SchemaVersion, string Kind, GeneratorInfo Generator, IReadOnlyList<TaskEnvelope> Envelopes)
{
    public const string KindName = "ancplua.task-export";
}
