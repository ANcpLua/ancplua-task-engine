using System.Collections.Immutable;
using Ancplua.TaskEngine.Core.GitHub;
using Ancplua.TaskEngine.Core.Reconciliation;
using Ancplua.TaskEngine.Core.State;
using Ancplua.TaskEngine.GitHub;
using Ancplua.TaskEngine.State;
using Fprog;

namespace Ancplua.TaskEngine.Reconciliation;

/// <summary>
/// Executes a plan's writes under the journal protocol (docs/architecture.md, "Reconciliation"): each
/// write is journaled as prepared before the request, then confirmed, failed or ambiguous. Each update
/// re-reads its issue first and turns into a conflict when the body changed since the plan. The caller
/// holds the writer lock.
/// </summary>
public sealed class SyncApplier(IIssueStore store, Journal journal)
{
    public async Task<ImmutableArray<ApplyResult>> ApplyAsync(Plan plan, CancellationToken cancellationToken)
    {
        var results = ImmutableArray.CreateBuilder<ApplyResult>(plan.Operations.Length);
        foreach (var operation in plan.Operations)
        {
            results.Add(operation switch
            {
                CreateIssue create => await CreateAsync(create, cancellationToken),
                UpdateIssue update => await WriteAsync(update, OperationKind.Update, update.Number, update.Body, update.ExpectedSnapshot, null, null, cancellationToken),
                ReopenIssue reopen => await WriteAsync(reopen, OperationKind.Reopen, reopen.Number, reopen.Body, reopen.ExpectedSnapshot, "open", null, cancellationToken),
                ResolveIssue resolve => await WriteAsync(resolve, OperationKind.Resolve, resolve.Number, resolve.Body, resolve.ExpectedSnapshot, "closed", "completed", cancellationToken),
                AdoptIssue adopt => Adopt(adopt),
                NoChange or ReportOnly => new ApplyResult(operation, ApplyOutcome.Skipped, operation.Reason, new None()),
                Conflict or Blocked => new ApplyResult(operation, ApplyOutcome.Conflict, operation.Reason, new None()),
            });
        }
        return results.ToImmutable();
    }

    private ApplyResult Adopt(AdoptIssue adopt)
    {
        journal.Append(adopt.OpId, adopt.TaskId, adopt.Kind, OperationState.Confirmed, adopt.Number, "adopted after reconciliation");
        var what = adopt.Kind == OperationKind.Reopen ? "reopen" : "create";
        return new ApplyResult(adopt, ApplyOutcome.Done, $"Recorded #{adopt.Number} for the pending {what}.", new Some<long>(adopt.Number));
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
            return new ApplyResult(create, ApplyOutcome.Failed, e.Message, new None());
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Anything but a refusal may have created the issue. Never retry blindly: the next sync
            // looks for the marker and adopts the issue, or leaves the create to a person.
            journal.Append(opId, create.TaskId, OperationKind.Create, OperationState.Ambiguous, detail: e.Message);
            return new ApplyResult(create, ApplyOutcome.Ambiguous, $"Unknown outcome ({e.Message}); the next sync reconciles it.", new None());
        }

        journal.Append(opId, create.TaskId, OperationKind.Create, OperationState.Confirmed, issue.Number);
        return Reconciler.VerifyWrittenIssue(create, issue, $"Created #{issue.Number}.");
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
            return new ApplyResult(operation, ApplyOutcome.Failed, $"Could not re-read #{number}: {e.Message}", new Some<long>(number));
        }

        // A person may have edited, closed, dismissed or relabeled the issue while earlier operations
        // ran; any of that wins over the plan.
        switch (Reconciler.CheckBeforeWrite(operation, current, expectedSnapshot))
        {
            case Some<ApplyResult> blocked:
                return blocked.Value;
            case None:
                break;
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
            return new ApplyResult(operation, ApplyOutcome.Failed, e.Message, new Some<long>(number));
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Updates, reopens, and resolves reconcile from current issue state on the next sync:
            // an open issue confirms a pending reopen, while a still-closed issue plans the reopen again.
            journal.Append(opId, operation.TaskId, kind, OperationState.Ambiguous, number, e.Message);
            return new ApplyResult(operation, ApplyOutcome.Ambiguous, $"Unknown outcome ({e.Message}); the next sync plans it again.", new Some<long>(number));
        }

        journal.Append(opId, operation.TaskId, kind, OperationState.Confirmed, number);
        return Reconciler.VerifyWrittenIssue(operation, updated, $"{kind} #{number} done.");
    }

    private static string NewOpId() => Guid.CreateVersion7().ToString("N");
}
