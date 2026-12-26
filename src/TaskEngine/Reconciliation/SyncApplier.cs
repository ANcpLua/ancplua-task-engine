using Ancplua.TaskEngine.GitHub;
using Ancplua.TaskEngine.Rendering;
using Ancplua.TaskEngine.State;

namespace Ancplua.TaskEngine.Reconciliation;

public enum ApplyOutcome
{
    Done,
    Skipped,
    Conflict,
    Failed,
    Ambiguous,
}

public sealed record ApplyResult(PlanOperation Operation, ApplyOutcome Outcome, string Message, long? Number = null);

/// <summary>
/// Executes a plan's writes under the journal protocol (docs/architecture.md, "Reconciliation"): each
/// write is journaled as prepared before the request, then confirmed, failed or ambiguous. Each update
/// re-reads its issue first and turns into a conflict when the body changed since the plan. The caller
/// holds the writer lock.
/// </summary>
public sealed class SyncApplier(IIssueStore store, Journal journal)
{
    public async Task<IReadOnlyList<ApplyResult>> ApplyAsync(Plan plan, CancellationToken cancellationToken)
    {
        var results = new List<ApplyResult>();
        foreach (var operation in plan.Operations)
        {
            results.Add(operation switch
            {
                CreateIssue create => await CreateAsync(create, cancellationToken),
                UpdateIssue update => await WriteAsync(update, OperationKind.Update, update.Number, update.Body, update.ExpectedSnapshot, null, null, cancellationToken),
                ReopenIssue reopen => await WriteAsync(reopen, OperationKind.Reopen, reopen.Number, reopen.Body, reopen.ExpectedSnapshot, "open", null, cancellationToken),
                ResolveIssue resolve => await WriteAsync(resolve, OperationKind.Resolve, resolve.Number, resolve.Body, resolve.ExpectedSnapshot, "closed", "completed", cancellationToken),
                AdoptIssue adopt => Adopt(adopt),
                NoChange or ReportOnly => new ApplyResult(operation, ApplyOutcome.Skipped, operation.Reason),
                Conflict or Blocked => new ApplyResult(operation, ApplyOutcome.Conflict, operation.Reason),
            });
        }
        return results;
    }

    private ApplyResult Adopt(AdoptIssue adopt)
    {
        journal.Append(adopt.OpId, adopt.TaskId, adopt.Kind, OperationState.Confirmed, adopt.Number, "adopted after reconciliation");
        var what = adopt.Kind == OperationKind.Reopen ? "reopen" : "create";
        return new ApplyResult(adopt, ApplyOutcome.Done, $"Recorded #{adopt.Number} for the pending {what}.", adopt.Number);
    }

    private async Task<ApplyResult> CreateAsync(CreateIssue create, CancellationToken cancellationToken)
    {
        var opId = NewOpId();
        journal.Append(opId, create.TaskId, OperationKind.Create, OperationState.Prepared);
        RemoteIssue issue;
        try
        {
            issue = await store.CreateAsync(create.Title, create.Body, create.Labels, cancellationToken);
        }
        catch (RemoteRejectedException e)
        {
            journal.Append(opId, create.TaskId, OperationKind.Create, OperationState.Failed, detail: e.Message);
            return new ApplyResult(create, ApplyOutcome.Failed, e.Message);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Anything but a refusal may have created the issue. Never retry blindly: the next sync
            // looks for the marker and adopts the issue, or leaves the create to a person.
            journal.Append(opId, create.TaskId, OperationKind.Create, OperationState.Ambiguous, detail: e.Message);
            return new ApplyResult(create, ApplyOutcome.Ambiguous, $"Unknown outcome ({e.Message}); the next sync reconciles it.");
        }

        journal.Append(opId, create.TaskId, OperationKind.Create, OperationState.Confirmed, issue.Number);
        return Verify(create, issue, $"Created #{issue.Number}.");
    }

    private async Task<ApplyResult> WriteAsync(
        PlanOperation operation, OperationKind kind, long number, string body, string expectedSnapshot, string? state, string? stateReason,
        CancellationToken cancellationToken)
    {
        RemoteIssue current;
        try
        {
            current = await store.GetAsync(number, cancellationToken);
        }
        catch (EngineException e)
        {
            return new ApplyResult(operation, ApplyOutcome.Failed, $"Could not re-read #{number}: {e.Message}", number);
        }
        // A person may have edited, closed, dismissed or relabeled the issue while earlier operations
        // ran; any of that wins over the plan.
        if (Reconciler.IsDismissed(current))
        {
            return new ApplyResult(operation, ApplyOutcome.Conflict, $"#{number} was dismissed since the plan; nothing written.", number);
        }
        if (Reconciler.Snapshot(current) != expectedSnapshot)
        {
            return new ApplyResult(operation, ApplyOutcome.Conflict, $"#{number} changed since the plan; nothing written. Sync again.", number);
        }

        var opId = NewOpId();
        journal.Append(opId, operation.TaskId, kind, OperationState.Prepared, number);
        RemoteIssue updated;
        try
        {
            updated = await store.UpdateAsync(number, body, state, stateReason, cancellationToken);
        }
        catch (RemoteRejectedException e)
        {
            journal.Append(opId, operation.TaskId, kind, OperationState.Failed, number, e.Message);
            return new ApplyResult(operation, ApplyOutcome.Failed, e.Message, number);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Updates, reopens, and resolves reconcile from current issue state on the next sync:
            // an open issue confirms a pending reopen, while a still-closed issue plans the reopen again.
            journal.Append(opId, operation.TaskId, kind, OperationState.Ambiguous, number, e.Message);
            return new ApplyResult(operation, ApplyOutcome.Ambiguous, $"Unknown outcome ({e.Message}); the next sync plans it again.", number);
        }

        journal.Append(opId, operation.TaskId, kind, OperationState.Confirmed, number);
        return Verify(operation, updated, $"{kind} #{number} done.");
    }

    /// <summary>The issue GitHub answered with must carry the task's marker, or the write went wrong.</summary>
    private static ApplyResult Verify(PlanOperation operation, RemoteIssue issue, string message)
    {
        var marker = IssueBody.Parse(issue.Body);
        return marker?.TaskId == operation.TaskId && marker.Section is { Intact: true }
            ? new ApplyResult(operation, ApplyOutcome.Done, message, issue.Number)
            : new ApplyResult(operation, ApplyOutcome.Failed, $"#{issue.Number} does not carry the expected marker after the write.", issue.Number);
    }

    private static string NewOpId() => Guid.CreateVersion7().ToString("N");
}
