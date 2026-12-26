using System.Collections.Immutable;
using Ancplua.TaskEngine.Core.State;
using Fprog;

namespace Ancplua.TaskEngine.Core.Reconciliation;

/// <summary>One decision of the reconciler for one task (docs/architecture.md, "Reconciliation").</summary>
public closed class PlanOperation(string taskId, string readableKey, string reason)
{
    public string TaskId { get; } = taskId;
    public string ReadableKey { get; } = readableKey;
    public string Reason { get; } = reason;
}

/// <summary>No issue exists and no create is pending: create it, once.</summary>
public sealed class CreateIssue(
    string taskId,
    string readableKey,
    string reason,
    string title,
    string body,
    ImmutableArray<string> labels)
    : PlanOperation(taskId, readableKey, reason)
{
    public string Title { get; } = title;
    public string Body { get; } = body;
    public ImmutableArray<string> Labels { get; } = labels;
}

/// <summary>Replace the managed section; <paramref name="expectedSnapshot"/> guards against any change to the issue since the plan.</summary>
public sealed class UpdateIssue(
    string taskId,
    string readableKey,
    string reason,
    long number,
    string body,
    string expectedSnapshot)
    : PlanOperation(taskId, readableKey, reason)
{
    public long Number { get; } = number;
    public string Body { get; } = body;
    public string ExpectedSnapshot { get; } = expectedSnapshot;
}

public sealed class ReopenIssue(
    string taskId,
    string readableKey,
    string reason,
    long number,
    string body,
    string expectedSnapshot)
    : PlanOperation(taskId, readableKey, reason)
{
    public long Number { get; } = number;
    public string Body { get; } = body;
    public string ExpectedSnapshot { get; } = expectedSnapshot;
}

/// <summary>Close as completed. Planned only for a complete scan and with <c>--resolve</c>.</summary>
public sealed class ResolveIssue(
    string taskId,
    string readableKey,
    string reason,
    long number,
    string body,
    string expectedSnapshot)
    : PlanOperation(taskId, readableKey, reason)
{
    public long Number { get; } = number;
    public string Body { get; } = body;
    public string ExpectedSnapshot { get; } = expectedSnapshot;
}

/// <summary>A pending create or reopen whose effect is observed on GitHub: record it in the journal, no remote write.</summary>
public sealed class AdoptIssue(
    string taskId,
    string readableKey,
    string reason,
    string opId,
    long number,
    OperationKind kind = OperationKind.Create)
    : PlanOperation(taskId, readableKey, reason)
{
    public string OpId { get; } = opId;
    public long Number { get; } = number;
    public OperationKind Kind { get; } = kind;
}

public sealed class NoChange(string taskId, string readableKey, string reason, Option<long> number)
    : PlanOperation(taskId, readableKey, reason)
{
    public Option<long> Number { get; } = number;
}

/// <summary>Something a person should look at; the engine writes nothing for this task.</summary>
public sealed class ReportOnly(string taskId, string readableKey, string reason, Option<long> number)
    : PlanOperation(taskId, readableKey, reason)
{
    public Option<long> Number { get; } = number;
}

/// <summary>The engine cannot decide safely: duplicate markers or a person's edit to the managed section.</summary>
public sealed class Conflict(string taskId, string readableKey, string reason, ImmutableArray<long> numbers)
    : PlanOperation(taskId, readableKey, reason)
{
    public ImmutableArray<long> Numbers { get; } = numbers;
}

/// <summary>A create whose outcome is unknown and whose issue was not found: a person resolves it.</summary>
public sealed class Blocked(string taskId, string readableKey, string reason, string opId)
    : PlanOperation(taskId, readableKey, reason)
{
    public string OpId { get; } = opId;
}

public enum ApplyOutcome
{
    Done,
    Skipped,
    Conflict,
    Failed,
    Ambiguous,
}

public sealed record ApplyResult(PlanOperation Operation, ApplyOutcome Outcome, string Message, Option<long> Number);

public sealed class Plan(string runKey, bool scanComplete, ImmutableArray<PlanOperation> operations)
{
    public string RunKey { get; } = runKey;
    public bool ScanComplete { get; } = scanComplete;
    public ImmutableArray<PlanOperation> Operations { get; } = operations;

    public bool HasWrites => Operations.Any(IsWrite);

    public bool NeedsAttention => Operations.Any(IsAttention);

    private static bool IsWrite(PlanOperation op) => op switch
    {
        CreateIssue or UpdateIssue or ReopenIssue or ResolveIssue => true,
        AdoptIssue or NoChange or ReportOnly or Conflict or Blocked => false,
    };

    private static bool IsAttention(PlanOperation op) => op switch
    {
        Conflict or Blocked => true,
        CreateIssue or UpdateIssue or ReopenIssue or ResolveIssue or AdoptIssue or NoChange or ReportOnly => false,
    };
}
