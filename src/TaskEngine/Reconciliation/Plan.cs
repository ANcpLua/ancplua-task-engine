namespace Ancplua.TaskEngine.Reconciliation;

/// <summary>One decision of the reconciler for one task (docs/architecture.md, "Reconciliation").</summary>
public closed record PlanOperation(string TaskId, string ReadableKey, string Reason);

/// <summary>No issue exists and no create is pending: create it, once.</summary>
public sealed record CreateIssue(string TaskId, string ReadableKey, string Reason, string Title, string Body, IReadOnlyList<string> Labels)
    : PlanOperation(TaskId, ReadableKey, Reason);

/// <summary>Replace the managed section; <paramref name="ExpectedSnapshot"/> guards against any change to the issue since the plan.</summary>
public sealed record UpdateIssue(string TaskId, string ReadableKey, string Reason, long Number, string Body, string ExpectedSnapshot)
    : PlanOperation(TaskId, ReadableKey, Reason);

public sealed record ReopenIssue(string TaskId, string ReadableKey, string Reason, long Number, string Body, string ExpectedSnapshot)
    : PlanOperation(TaskId, ReadableKey, Reason);

/// <summary>Close as completed. Planned only for a complete scan and with <c>--resolve</c>.</summary>
public sealed record ResolveIssue(string TaskId, string ReadableKey, string Reason, long Number, string Body, string ExpectedSnapshot)
    : PlanOperation(TaskId, ReadableKey, Reason);

/// <summary>A pending create or reopen whose effect is observed on GitHub: record it in the journal, no remote write.</summary>
public sealed record AdoptIssue(string TaskId, string ReadableKey, string Reason, string OpId, long Number,
    State.OperationKind Kind = State.OperationKind.Create)
    : PlanOperation(TaskId, ReadableKey, Reason);

public sealed record NoChange(string TaskId, string ReadableKey, string Reason, long? Number)
    : PlanOperation(TaskId, ReadableKey, Reason);

/// <summary>Something a person should look at; the engine writes nothing for this task.</summary>
public sealed record ReportOnly(string TaskId, string ReadableKey, string Reason, long? Number)
    : PlanOperation(TaskId, ReadableKey, Reason);

/// <summary>The engine cannot decide safely: duplicate markers or a person's edit to the managed section.</summary>
public sealed record Conflict(string TaskId, string ReadableKey, string Reason, IReadOnlyList<long> Numbers)
    : PlanOperation(TaskId, ReadableKey, Reason);

/// <summary>A create whose outcome is unknown and whose issue was not found: a person resolves it.</summary>
public sealed record Blocked(string TaskId, string ReadableKey, string Reason, string OpId)
    : PlanOperation(TaskId, ReadableKey, Reason);

public sealed record Plan(string RunKey, bool ScanComplete, IReadOnlyList<PlanOperation> Operations)
{
    public bool HasWrites => Operations.Any(o => o is CreateIssue or UpdateIssue or ReopenIssue or ResolveIssue);

    public bool NeedsAttention => Operations.Any(o => o is Conflict or Blocked);
}
