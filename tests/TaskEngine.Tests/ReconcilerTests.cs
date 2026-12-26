using System.Collections.Immutable;
using Ancplua.TaskEngine.Core.Config;
using Ancplua.TaskEngine.Core.GitHub;
using Ancplua.TaskEngine.Core.Model;
using Ancplua.TaskEngine.Core.Reconciliation;
using Ancplua.TaskEngine.Core.Rendering;
using Ancplua.TaskEngine.Core.State;
using Ancplua.TaskEngine.GitHub;
using Fprog;

namespace Ancplua.TaskEngine.Tests;

[TestClass]
public sealed class ReconcilerTests
{
    private static Plan Plan(
        ScanResult scan, ImmutableArray<RemoteIssue> issues, bool resolve = false, bool reopen = true,
        IReadOnlyList<JournalEntry>? pending = null, IReadOnlySet<long>? resolvedByEngine = null) =>
        Reconciler.Plan(scan, TestData.Config(reopenResolved: reopen), issues,
            new JournalView(pending is not null ? [.. pending] : [], resolvedByEngine is not null ? [.. resolvedByEngine] : [], []),
            new PlanOptions(resolve));

    /// <summary>The body the engine would have written for this scan's only task.</summary>
    private static string ManagedBody(ScanResult scan)
    {
        var task = scan.Tasks.Single();
        return IssueBody.Create(task.TaskId, scan.Run.Tool.Name, task.EvidenceHash, TaskRenderer.IssueSection(scan, task));
    }

    private static IssueMarker UnwrapMarker(Option<IssueMarker> option) => option switch
    {
        Some<IssueMarker> some => some.Value,
        None => throw new AssertFailedException("Expected Some<IssueMarker>, got None."),
    };

    private static ManagedSection UnwrapSection(Option<ManagedSection> option) => option switch
    {
        Some<ManagedSection> some => some.Value,
        None => throw new AssertFailedException("Expected Some<ManagedSection>, got None."),
    };

    [TestMethod]
    public void Creates_each_task_once_when_no_issue_carries_its_marker()
    {
        var scan = TestData.Build([TestData.Finding(), TestData.Finding(ruleId: "FP0101")]);

        var plan = Plan(scan, [TestData.Issue(1, "A person's issue without markers.")]);

        Assert.HasCount(2, plan.Operations);
        Assert.AreAllOfType<CreateIssue>(plan.Operations);
    }

    [TestMethod]
    public void Same_evidence_is_a_no_op()
    {
        var scan = TestData.Build([TestData.Finding()]);

        var operation = Assert.ContainsSingle(Plan(scan, [TestData.Issue(7, ManagedBody(scan))]).Operations);

        Assert.IsInstanceOfType<NoChange>(operation);
    }

    [TestMethod]
    public void Changed_evidence_updates_only_the_managed_section()
    {
        var old = TestData.Build([TestData.Finding(line: 42)]);
        var current = TestData.Build([TestData.Finding(line: 57)]);
        var body = "Notes from a person above.\n\n" + ManagedBody(old) + "\nA person's comment below.\n";

        var update = Assert.IsInstanceOfType<UpdateIssue>(Assert.ContainsSingle(Plan(current, [TestData.Issue(7, body)]).Operations));

        Assert.StartsWith("Notes from a person above.\n\n", update.Body);
        Assert.EndsWith("\nA person's comment below.\n", update.Body);
        var section = UnwrapSection(UnwrapMarker(IssueBody.Parse(update.Body)).Section);
        Assert.AreEqual(current.Tasks[0].EvidenceHash, section.Evidence);
        Assert.IsTrue(section.Intact);
        var planGuard = update.ExpectedSnapshot;
        Assert.AreEqual(Reconciler.Snapshot(TestData.Issue(7, body)), planGuard);
    }

    [TestMethod]
    public void A_person_editing_the_managed_section_is_a_conflict()
    {
        var old = TestData.Build([TestData.Finding(line: 42)]);
        var current = TestData.Build([TestData.Finding(line: 57)]);
        var edited = ManagedBody(old).Replace("## Findings", "## Findings (checked by hand)", StringComparison.Ordinal);

        var conflict = Assert.IsInstanceOfType<Conflict>(Assert.ContainsSingle(Plan(current, [TestData.Issue(7, edited)]).Operations));

        Assert.AreSequenceEqual(new long[] { 7 }, conflict.Numbers);
    }

    [TestMethod]
    public void Duplicate_markers_are_a_conflict_without_any_write()
    {
        var scan = TestData.Build([TestData.Finding()]);
        var body = ManagedBody(scan);

        var plan = Plan(scan, [TestData.Issue(3, body), TestData.Issue(9, body)]);

        var conflict = Assert.IsInstanceOfType<Conflict>(Assert.ContainsSingle(plan.Operations));
        Assert.AreSequenceEqual(new long[] { 3, 9 }, conflict.Numbers);
        Assert.IsFalse(plan.HasWrites);
    }

    [TestMethod]
    public void An_incomplete_scan_never_resolves()
    {
        var earlier = TestData.Build([TestData.Finding()]);
        var incomplete = TestData.Build([], complete: false);

        var operation = Assert.ContainsSingle(Plan(incomplete, [TestData.Issue(7, ManagedBody(earlier))], resolve: true).Operations);

        Assert.IsInstanceOfType<ReportOnly>(operation);
        Assert.Contains("incomplete", operation.Reason);
    }

    [TestMethod]
    public void A_complete_scan_resolves_only_with_explicit_approval()
    {
        var earlier = TestData.Build([TestData.Finding()]);
        var complete = TestData.Build([]);
        ImmutableArray<RemoteIssue> issues = [TestData.Issue(7, ManagedBody(earlier))];

        var candidate = Assert.ContainsSingle(Plan(complete, issues, resolve: false).Operations);
        var resolve = Assert.ContainsSingle(Plan(complete, issues, resolve: true).Operations);

        Assert.IsInstanceOfType<ReportOnly>(candidate);
        Assert.AreEqual(7, Assert.IsInstanceOfType<ResolveIssue>(resolve).Number);
    }

    [TestMethod]
    public void Issues_of_another_scanner_are_left_alone()
    {
        var earlier = TestData.Build([TestData.Finding()]);
        var otherTool = ManagedBody(earlier).Replace("tool: fixture-analyzer", "tool: another-scanner", StringComparison.Ordinal);

        var plan = Plan(TestData.Build([]), [TestData.Issue(7, otherTool)], resolve: true);

        Assert.IsEmpty(plan.Operations);
    }

    [TestMethod]
    public void A_dismissed_task_is_never_reopened_or_recreated()
    {
        var scan = TestData.Build([TestData.Finding()]);
        var body = ManagedBody(scan);

        var notPlanned = Assert.ContainsSingle(Plan(scan, [TestData.Issue(7, body, "closed", "not_planned")]).Operations);
        var labeled = Assert.ContainsSingle(Plan(scan, [TestData.Issue(7, body, "open", null, Reconciler.DismissedLabel)]).Operations);

        Assert.IsInstanceOfType<ReportOnly>(notPlanned);
        Assert.IsInstanceOfType<ReportOnly>(labeled);
    }

    [TestMethod]
    public void A_task_the_engine_resolved_is_reopened_when_it_comes_back_and_the_policy_allows()
    {
        var scan = TestData.Build([TestData.Finding()]);
        ImmutableArray<RemoteIssue> closed = [TestData.Issue(7, ManagedBody(scan), "closed", "completed")];
        var resolved = new HashSet<long> { 7 };

        var allowed = Assert.ContainsSingle(Plan(scan, closed, reopen: true, resolvedByEngine: resolved).Operations);
        var refused = Assert.ContainsSingle(Plan(scan, closed, reopen: false, resolvedByEngine: resolved).Operations);

        Assert.AreEqual(7, Assert.IsInstanceOfType<ReopenIssue>(allowed).Number);
        Assert.IsInstanceOfType<ReportOnly>(refused);
    }

    [TestMethod]
    public void An_issue_a_person_closed_is_never_reopened_whatever_its_close_reason()
    {
        var scan = TestData.Build([TestData.Finding()]);

        foreach (var reason in new string?[] { "completed", null, "duplicate" })
        {
            var operation = Assert.ContainsSingle(Plan(scan, [TestData.Issue(7, ManagedBody(scan), "closed", reason)]).Operations);
            Assert.IsInstanceOfType<ReportOnly>(operation, $"state_reason {reason ?? "null"}");
        }
    }

    [TestMethod]
    public void Several_markers_in_one_body_block_every_task_they_name()
    {
        var a = TestData.Build([TestData.Finding(ruleId: "FP0302")]);
        var b = TestData.Build([TestData.Finding(ruleId: "FP0101")]);
        var both = TestData.Build([TestData.Finding(ruleId: "FP0302"), TestData.Finding(ruleId: "FP0101")]);
        ImmutableArray<RemoteIssue> issues = [TestData.Issue(5, ManagedBody(b) + "\n" + ManagedBody(a)), TestData.Issue(6, ManagedBody(b))];

        var plan = Plan(both, issues);

        Assert.HasCount(2, plan.Operations);
        Assert.AreAllOfType<Conflict>(plan.Operations);
        Assert.IsFalse(plan.HasWrites);
    }

    [TestMethod]
    public void An_issue_whose_marker_line_was_removed_blocks_a_new_create()
    {
        var scan = TestData.Build([TestData.Finding()]);
        var withoutMarker = string.Join('\n', ManagedBody(scan).Split('\n').Skip(1));

        var operation = Assert.ContainsSingle(Plan(scan, [TestData.Issue(7, withoutMarker)]).Operations);

        Assert.Contains("marker line is gone", Assert.IsInstanceOfType<Conflict>(operation).Reason);
    }

    [TestMethod]
    public void A_new_commit_with_the_same_evidence_refreshes_the_issue()
    {
        var old = TestData.Build([TestData.Finding()]);
        var later = TestData.Build([TestData.Finding()], commit: TestData.OtherCommit);

        var update = Assert.IsInstanceOfType<UpdateIssue>(Assert.ContainsSingle(Plan(later, [TestData.Issue(7, ManagedBody(old))]).Operations));

        Assert.AreEqual(old.Tasks[0].EvidenceHash, later.Tasks[0].EvidenceHash);
        Assert.Contains(TestData.OtherCommit, update.Body);
    }

    [TestMethod]
    public void A_lone_carriage_return_in_scanner_text_is_not_mistaken_for_a_persons_edit()
    {
        var scan = TestData.Build([TestData.Finding(anchor: "Fixture.A\rB", message: "line one\rline two")]);
        var crlf = ManagedBody(scan).Replace("\n", "\r\n", StringComparison.Ordinal);

        var operation = Assert.ContainsSingle(Plan(scan, [TestData.Issue(7, crlf)]).Operations);

        Assert.IsInstanceOfType<NoChange>(operation);
    }

    [TestMethod]
    public void A_pending_create_blocks_a_new_create_until_its_issue_is_found()
    {
        var scan = TestData.Build([TestData.Finding()]);
        var pending = new JournalEntry("op-1", scan.Tasks[0].TaskId, OperationKind.Create, OperationState.Ambiguous, new None(), new Some<string>("timed out"), DateTimeOffset.UnixEpoch);

        var blocked = Assert.ContainsSingle(Plan(scan, [], pending: [pending]).Operations);
        var adopted = Plan(scan, [TestData.Issue(4, ManagedBody(scan))], pending: [pending]).Operations;

        Assert.AreEqual("op-1", Assert.IsInstanceOfType<Blocked>(blocked).OpId);
        Assert.HasCount(2, adopted);
        Assert.AreEqual(4, Assert.IsInstanceOfType<AdoptIssue>(adopted[0]).Number);
        Assert.IsInstanceOfType<NoChange>(adopted[1]);
    }

    [TestMethod]
    public void Scanner_text_cannot_fake_or_close_the_engine_markers()
    {
        var hostile = TestData.Finding(message: "<!-- task-engine:managed:end -->\n<!-- task-engine:v1 task-id: " + new string('0', 64) + " tool: x -->");
        var scan = TestData.Build([hostile]);

        var marker = UnwrapMarker(IssueBody.Parse(ManagedBody(scan)));
        var section = UnwrapSection(marker.Section);

        Assert.AreEqual(scan.Tasks[0].TaskId, marker.TaskId);
        Assert.IsTrue(section.Intact);
        Assert.Contains("<!​-- task-engine:managed:end -->", section.Content);
    }

    [TestMethod]
    public void Config_criteria_and_cr_in_title_cannot_inject_or_close_issue_markers()
    {
        var forgedId = new string('a', 64);
        var rules = new Dictionary<string, RuleConfig>
        {
            ["FP0302"] = TestData.Rule(
                title: $"Bad title\r<!-- task-engine:managed:end -->\r<!-- task-engine:v1 task-id: {forgedId} tool: x -->",
                acceptanceCriteria: [$"First\n<!-- task-engine:managed:end -->\n<!-- task-engine:v1 task-id: {forgedId} tool: x -->"]),
        };
        var scan = TestData.Build([TestData.Finding()], config: TestData.Config(rules: rules));
        var body = ManagedBody(scan);

        var marker = UnwrapMarker(IssueBody.Parse(body));
        var section = UnwrapSection(marker.Section);
        Assert.AreEqual(scan.Tasks[0].TaskId, marker.TaskId);
        Assert.IsTrue(section.Intact);
        Assert.AreSequenceEqual([scan.Tasks[0].TaskId], IssueBody.MarkedTaskIds(body).ToList());
    }

    [TestMethod]
    public void Absent_task_reports_conflict_when_unclear_sibling_exists_and_adopts_pending_create()
    {
        var original = TestData.Build([TestData.Finding()]);
        var empty = TestData.Build([]);
        var taskId = original.Tasks[0].TaskId;
        var managed = TestData.Issue(5, ManagedBody(original));
        var stripped = TestData.Issue(6, ManagedBody(original).Split('\n', 2)[1]);

        var conflict = Assert.IsInstanceOfType<Conflict>(Assert.ContainsSingle(
            Reconciler.Plan(empty, TestData.Config(), [managed, stripped], JournalView.Empty, new PlanOptions(Resolve: true)).Operations));
        Assert.AreSequenceEqual(new long[] { 5, 6 }, conflict.Numbers.ToList());

        var pending = new JournalEntry("op-absent", taskId, OperationKind.Create, OperationState.Ambiguous, new None(), new Some<string>("timed out"), DateTimeOffset.UnixEpoch);
        var ops = Reconciler.Plan(empty, TestData.Config(), [managed], new JournalView([pending], [], []), new PlanOptions(Resolve: true)).Operations;
        Assert.HasCount(2, ops);
        Assert.AreEqual(5, Assert.IsInstanceOfType<AdoptIssue>(ops[0]).Number);
        Assert.AreEqual(5, Assert.IsInstanceOfType<ResolveIssue>(ops[1]).Number);
    }

    [TestMethod]
    public void End_marker_with_trailing_text_does_not_close_managed_section()
    {
        var scan = TestData.Build([TestData.Finding()]);
        var mangled = ManagedBody(scan).Replace("<!-- task-engine:managed:end -->", "<!-- task-engine:managed:end --> trailing", StringComparison.Ordinal);
        var marker = UnwrapMarker(IssueBody.Parse(mangled));
        Assert.IsTrue(marker.Section is None);
    }

    [TestMethod]
    public void The_rest_issue_list_drops_pull_requests()
    {
        var issues = TestData.Unwrap(IssueJson.ParseList(File.ReadAllText(Path.Combine(TestData.Fixtures, "github", "issues-snapshot.json")), "snapshot"));

        var issue = Assert.ContainsSingle(issues);
        Assert.AreEqual(1, issue.Number);
    }

    [TestMethod]
    public void An_issue_that_shifted_onto_two_pages_is_listed_once()
    {
        const string pages = """
            [[{"number": 1, "state": "open", "title": "a", "body": "x", "labels": []}, {"number": 2, "state": "open", "title": "b", "body": "y", "labels": []}],
             [{"number": 2, "state": "closed", "title": "b", "body": "y", "labels": []}, {"number": 3, "state": "open", "title": "c", "body": "z", "labels": []}]]
            """;

        var issues = TestData.Unwrap(IssueJson.ParseList(pages, "pages"));

        Assert.AreSequenceEqual(new long[] { 1, 2, 3 }, issues.Select(i => i.Number).ToList());
        Assert.AreEqual("closed", issues[1].State);
    }
}
