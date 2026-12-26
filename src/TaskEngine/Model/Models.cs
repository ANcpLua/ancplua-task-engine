using System.Collections.Immutable;
using System.Globalization;
using Ancplua.TaskEngine.Core.Canonical;
using Fprog;

namespace Ancplua.TaskEngine.Core.Model;

public enum Severity
{
    Error,
    Warning,
    Note,
}

/// <summary>A GitHub repository. Tasks are keyed by <see cref="StableId"/>, so a rename keeps them.</summary>
public sealed record RepositoryRef(string Host, string Owner, string Name, long Id)
{
    public string StableId => $"{Host}/{Id.ToString(CultureInfo.InvariantCulture)}";

    public string FullName => $"{Owner}/{Name}";
}

public sealed record ToolRef(string Name, string Version)
{
    public override string ToString() => $"{Name}@{Version}";
}

public sealed record SourceLocation(
    string Path,
    int StartLine,
    Option<int> StartColumn,
    Option<int> EndLine,
    Option<int> EndColumn);

/// <summary>A finding as a scan report states it (schemas/finding.schema.json). Text is untrusted.</summary>
public sealed record Finding(
    string RuleId,
    Severity Severity,
    string Message,
    SourceLocation Location,
    Option<string> DefectKind,
    Option<string> Anchor,
    Option<string> Fingerprint,
    Option<string> ScopeKey);

/// <summary>The engine's input format (schemas/scan-report.schema.json).</summary>
public sealed class ScanReport(
    int schemaVersion,
    string kind,
    ToolRef tool,
    string commit,
    bool complete,
    ImmutableArray<Finding> findings)
{
    public const string KindName = "ancplua.scan-report";

    public int SchemaVersion { get; } = schemaVersion;
    public string Kind { get; } = kind;
    public ToolRef Tool { get; } = tool;
    public string Commit { get; } = commit;
    public bool Complete { get; } = complete;
    public ImmutableArray<Finding> Findings { get; } = findings;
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
    Option<string> Anchor,
    Option<string> Fingerprint);

public sealed class RunInfo(string runKey, bool complete, ToolRef tool, ImmutableArray<InputFile> inputs)
{
    public string RunKey { get; } = runKey;
    public bool Complete { get; } = complete;
    public ToolRef Tool { get; } = tool;
    public ImmutableArray<InputFile> Inputs { get; } = inputs;
}

public sealed class TaskRecord(
    string taskId,
    string readableKey,
    string ruleId,
    string defectKind,
    string scopeKey,
    string title,
    string evidenceHash,
    ImmutableArray<NormalizedFinding> findings,
    ImmutableArray<string> acceptanceCriteria)
{
    public string TaskId { get; } = taskId;
    public string ReadableKey { get; } = readableKey;
    public string RuleId { get; } = ruleId;
    public string DefectKind { get; } = defectKind;
    public string ScopeKey { get; } = scopeKey;
    public string Title { get; } = title;
    public string EvidenceHash { get; } = evidenceHash;
    public ImmutableArray<NormalizedFinding> Findings { get; } = findings;
    public ImmutableArray<string> AcceptanceCriteria { get; } = acceptanceCriteria;
    public string ShortId => Identity.Short(TaskId);
}

/// <summary>One stored scan: what <c>scan</c> writes and every other command reads.</summary>
public sealed class ScanResult(
    int schemaVersion,
    RepositoryRef repository,
    string commit,
    RunInfo run,
    ImmutableArray<TaskRecord> tasks)
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; } = schemaVersion;
    public RepositoryRef Repository { get; } = repository;
    public string Commit { get; } = commit;
    public RunInfo Run { get; } = run;
    public ImmutableArray<TaskRecord> Tasks { get; } = tasks;
}

public sealed record GeneratorInfo(string Name, string Version);

public sealed record EnvelopeRepository(string Host, string Owner, string Name, long Id, string StableId);

public sealed class EnvelopeTask(
    string taskId,
    string shortId,
    string readableKey,
    string ruleId,
    string defectKind,
    string scopeKey,
    string title,
    string evidenceHash,
    ImmutableArray<NormalizedFinding> findings,
    ImmutableArray<string> acceptanceCriteria,
    string promptMarkdown)
{
    public string TaskId { get; } = taskId;
    public string ShortId { get; } = shortId;
    public string ReadableKey { get; } = readableKey;
    public string RuleId { get; } = ruleId;
    public string DefectKind { get; } = defectKind;
    public string ScopeKey { get; } = scopeKey;
    public string Title { get; } = title;
    public string EvidenceHash { get; } = evidenceHash;
    public ImmutableArray<NormalizedFinding> Findings { get; } = findings;
    public ImmutableArray<string> AcceptanceCriteria { get; } = acceptanceCriteria;
    public string PromptMarkdown { get; } = promptMarkdown;
}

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
public sealed class TaskExport(
    int schemaVersion,
    string kind,
    GeneratorInfo generator,
    ImmutableArray<TaskEnvelope> envelopes)
{
    public const string KindName = "ancplua.task-export";

    public int SchemaVersion { get; } = schemaVersion;
    public string Kind { get; } = kind;
    public GeneratorInfo Generator { get; } = generator;
    public ImmutableArray<TaskEnvelope> Envelopes { get; } = envelopes;
}
