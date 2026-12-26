using Ancplua.TaskEngine.Core.GitHub;
using Ancplua.TaskEngine.Core.Model;
using Ancplua.TaskEngine.Core.Reconciliation;
using Ancplua.TaskEngine.Core.State;
using Ancplua.TaskEngine.Reconciliation;
using Ancplua.TaskEngine.State;
using Fprog;

namespace Ancplua.TaskEngine.Tests;

[TestClass]
public sealed class SyncApplierTests
{
    private string directory = "";
    private Journal journal = null!;
    private FakeIssueStore github = null!;

    public TestContext TestContext { get; set; } = null!;

    [TestInitialize]
    public void Initialize()
    {
        directory = Directory.CreateTempSubdirectory("task-engine-sync-").FullName;
        journal = new Journal(Path.Combine(directory, "journal.jsonl"), TimeProvider.System);
        github = new FakeIssueStore();
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete(directory, recursive: true);

    private async Task<(Plan Plan, IReadOnlyList<ApplyResult> Results)> SyncAsync(ScanResult scan, bool resolve = false)
    {
        var plan = Reconciler.Plan(scan, TestData.Config(), await github.ListAsync(TestContext.CancellationToken), journal.View(), new PlanOptions(resolve));
        var results = await new SyncApplier(github, journal).ApplyAsync(plan, TestContext.CancellationToken);
        return (plan, results);
    }

    [TestMethod]
    public async Task After_a_successful_sync_the_next_plan_is_all_no_ops()
    {
        var scan = TestData.Build([TestData.Finding(), TestData.Finding(ruleId: "FP0101")]);

        var (_, first) = await SyncAsync(scan);
        var (second, _) = await SyncAsync(scan);

        Assert.AreAllDistinct(first.Select(r => r.Number).ToList());
        Assert.IsTrue(first.All(r => r.Outcome == ApplyOutcome.Done));
        Assert.AreAllOfType<NoChange>(second.Operations);
        Assert.AreEqual(2, github.Creates);
        Assert.HasCount(2, journal.Latest().Where(e => e.State == OperationState.Confirmed));
    }

    [TestMethod]
    public async Task A_timeout_after_the_remote_create_is_adopted_and_never_created_twice()
    {
        var scan = TestData.Build([TestData.Finding()]);
        github.Faults.Enqueue(Fault.TimeoutAfterWrite);

        var (_, first) = await SyncAsync(scan);
        var (second, adoption) = await SyncAsync(scan);
        var (third, _) = await SyncAsync(scan);

        Assert.AreEqual(ApplyOutcome.Ambiguous, Assert.ContainsSingle(first).Outcome);
        Assert.IsInstanceOfType<AdoptIssue>(second.Operations[0]);
        Assert.IsInstanceOfType<NoChange>(second.Operations[1]);
        Assert.AreEqual(ApplyOutcome.Done, adoption[0].Outcome);
        Assert.IsInstanceOfType<NoChange>(Assert.ContainsSingle(third.Operations));
        Assert.AreEqual(1, github.Creates);
        Assert.IsEmpty(journal.PendingCreates());
    }

    [TestMethod]
    public async Task A_timeout_before_the_create_blocks_until_a_person_abandons_it()
    {
        var scan = TestData.Build([TestData.Finding()]);
        github.Faults.Enqueue(Fault.TimeoutBeforeWrite);

        await SyncAsync(scan);
        var (blocked, blockedResults) = await SyncAsync(scan);
        var pending = Assert.ContainsSingle(journal.PendingCreates());
        journal.Append(pending.OpId, pending.TaskId, OperationKind.Create, OperationState.Abandoned, detail: "abandoned by a person");
        var (retried, _) = await SyncAsync(scan);

        Assert.IsInstanceOfType<Blocked>(Assert.ContainsSingle(blocked.Operations));
        Assert.AreEqual(ApplyOutcome.Conflict, Assert.ContainsSingle(blockedResults).Outcome);
        Assert.IsInstanceOfType<CreateIssue>(Assert.ContainsSingle(retried.Operations));
        Assert.AreEqual(1, github.Creates);
    }

    [TestMethod]
    public async Task A_rejected_create_changes_nothing_and_is_planned_again()
    {
        var scan = TestData.Build([TestData.Finding()]);
        github.Faults.Enqueue(Fault.Reject);

        var (_, first) = await SyncAsync(scan);
        var (second, _) = await SyncAsync(scan);

        Assert.AreEqual(ApplyOutcome.Failed, Assert.ContainsSingle(first).Outcome);
        Assert.IsInstanceOfType<CreateIssue>(Assert.ContainsSingle(second.Operations));
        Assert.IsEmpty(journal.PendingCreates());
    }

    [TestMethod]
    public async Task An_edit_between_plan_and_update_turns_the_update_into_a_conflict()
    {
        await SyncAsync(TestData.Build([TestData.Finding(line: 42)]));
        var moved = TestData.Build([TestData.Finding(line: 57)]);
        var plan = Reconciler.Plan(moved, TestData.Config(), await github.ListAsync(TestContext.CancellationToken), journal.View(), new PlanOptions());
        github.Edit(1, issue => new RemoteIssue(
            issue.Number, issue.State, issue.StateReason, issue.Title,
            new Some<string>("A person wrote this first.\n" + (issue.Body switch { Some<string> b => b.Value, None => "" })),
            issue.Labels));

        var result = Assert.ContainsSingle(await new SyncApplier(github, journal).ApplyAsync(plan, TestContext.CancellationToken));

        Assert.IsInstanceOfType<UpdateIssue>(result.Operation);
        Assert.AreEqual(ApplyOutcome.Conflict, result.Outcome);
        Assert.AreEqual(0, github.Updates);
    }

    [TestMethod]
    public async Task A_complete_scan_with_approval_closes_the_issue_as_completed()
    {
        await SyncAsync(TestData.Build([TestData.Finding()]));

        var (_, results) = await SyncAsync(TestData.Build([]), resolve: true);

        Assert.AreEqual(ApplyOutcome.Done, Assert.ContainsSingle(results).Outcome);
        var issue = Assert.ContainsSingle(github.Issues);
        Assert.AreEqual("closed", issue.State);
        Assert.AreEqual(new Some<string>("completed"), issue.StateReason);
    }

    [TestMethod]
    public async Task A_dismissal_made_after_the_plan_wins_over_the_planned_write()
    {
        await SyncAsync(TestData.Build([TestData.Finding()]));
        var plan = Reconciler.Plan(TestData.Build([]), TestData.Config(), await github.ListAsync(TestContext.CancellationToken), journal.View(), new PlanOptions(Resolve: true));
        github.Edit(1, issue => new RemoteIssue(issue.Number, "closed", new Some<string>("not_planned"), issue.Title, issue.Body, issue.Labels));

        var result = Assert.ContainsSingle(await new SyncApplier(github, journal).ApplyAsync(plan, TestContext.CancellationToken));

        Assert.IsInstanceOfType<ResolveIssue>(result.Operation);
        Assert.AreEqual(ApplyOutcome.Conflict, result.Outcome);
        Assert.AreEqual(new Some<string>("not_planned"), Assert.ContainsSingle(github.Issues).StateReason);
    }

    [TestMethod]
    public async Task A_finding_that_comes_back_reopens_only_the_issue_the_engine_closed()
    {
        await SyncAsync(TestData.Build([TestData.Finding()]));
        await SyncAsync(TestData.Build([]), resolve: true);

        var (plan, results) = await SyncAsync(TestData.Build([TestData.Finding()]));

        Assert.IsInstanceOfType<ReopenIssue>(Assert.ContainsSingle(plan.Operations));
        Assert.AreEqual(ApplyOutcome.Done, Assert.ContainsSingle(results).Outcome);
        Assert.AreEqual("open", Assert.ContainsSingle(github.Issues).State);
        Assert.AreEqual(1, github.Creates);
    }

    [TestMethod]
    public void A_second_writer_is_refused_while_the_lock_is_held()
    {
        var path = Path.Combine(directory, "writer.lock");
        using var first = WriterLock.Acquire(path, TimeProvider.System);

        var refused = Assert.Throws<EngineException>(() => WriterLock.Acquire(path, TimeProvider.System));

        Assert.Contains("Another writer holds", refused.Message);
    }

    [TestMethod]
    public void A_torn_journal_line_loses_nothing_that_is_appended_after_it()
    {
        journal.Append("op-1", "task-1", OperationKind.Create, OperationState.Prepared);
        File.AppendAllText(journal.Path, "{\"opId\":\"op-1\",\"taskId\":\"task-1\",\"kind\":\"cre");

        journal.Append("op-2", "task-2", OperationKind.Create, OperationState.Prepared);
        journal.Append("op-3", "task-3", OperationKind.Create, OperationState.Ambiguous);

        Assert.AreSequenceEqual(new[] { "op-1", "op-2", "op-3" }, journal.PendingCreates().Select(e => e.OpId).ToList());
    }

    [TestMethod]
    public async Task An_ambiguous_reopen_retries_when_still_closed_and_confirms_when_already_open()
    {
        // Scenario 1: ambiguous reopen timed out and did NOT land (issue stays closed on GitHub).
        // Next sync must plan ReopenIssue again rather than falsely claiming a human closed it.
        await SyncAsync(TestData.Build([TestData.Finding()]));
        await SyncAsync(TestData.Build([]), resolve: true);
        journal.Append("op-amb-1", TestData.Build([TestData.Finding()]).Tasks[0].TaskId, OperationKind.Reopen, OperationState.Prepared, 1);
        journal.Append("op-amb-1", TestData.Build([TestData.Finding()]).Tasks[0].TaskId, OperationKind.Reopen, OperationState.Ambiguous, 1, "timeout");
        Assert.Contains(1L, journal.View().ResolvedByEngine);
        Assert.ContainsSingle(journal.View().PendingReopens);

        var (retryPlan, retryResults) = await SyncAsync(TestData.Build([TestData.Finding()]));
        Assert.IsInstanceOfType<ReopenIssue>(Assert.ContainsSingle(retryPlan.Operations));
        Assert.AreEqual(ApplyOutcome.Done, Assert.ContainsSingle(retryResults).Outcome);
        Assert.AreEqual("open", Assert.ContainsSingle(github.Issues).State);
        Assert.DoesNotContain(1L, journal.View().ResolvedByEngine);
        Assert.IsEmpty(journal.View().PendingReopens);

        // Scenario 2: ambiguous reopen DID land (issue is open on GitHub).
        // Next sync confirms it in the journal (AdoptIssue) and clears ResolvedByEngine so a later manual close is respected.
        await SyncAsync(TestData.Build([]), resolve: true);
        var taskId = TestData.Build([TestData.Finding()]).Tasks[0].TaskId;
        journal.Append("op-amb-2", taskId, OperationKind.Reopen, OperationState.Prepared, 1);
        journal.Append("op-amb-2", taskId, OperationKind.Reopen, OperationState.Ambiguous, 1, "timeout");
        github.Edit(1, issue => new RemoteIssue(issue.Number, "open", new None(), issue.Title, issue.Body, issue.Labels));

        var (adoptPlan, adoptResults) = await SyncAsync(TestData.Build([TestData.Finding()]));
        var adopted = Assert.IsInstanceOfType<AdoptIssue>(adoptPlan.Operations[0]);
        Assert.AreEqual(OperationKind.Reopen, adopted.Kind);
        Assert.AreEqual("op-amb-2", adopted.OpId);
        Assert.AreEqual(ApplyOutcome.Done, adoptResults[0].Outcome);
        Assert.DoesNotContain(1L, journal.View().ResolvedByEngine);
        Assert.IsEmpty(journal.View().PendingReopens);

        // Now a person manually closes #1: engine must NOT reopen it.
        github.Edit(1, issue => new RemoteIssue(issue.Number, "closed", new Some<string>("completed"), issue.Title, issue.Body, issue.Labels));
        var (afterManualClose, _) = await SyncAsync(TestData.Build([TestData.Finding()]));
        Assert.IsInstanceOfType<ReportOnly>(Assert.ContainsSingle(afterManualClose.Operations));
        Assert.AreEqual("closed", Assert.ContainsSingle(github.Issues).State);
    }
}
