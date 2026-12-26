using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using Ancplua.TaskEngine.Core.Canonical;
using Ancplua.TaskEngine.Core.Discovery;
using Ancplua.TaskEngine.Core.Execution;
using Ancplua.TaskEngine.Core.Model;
using Ancplua.TaskEngine.Core.Reconciliation;
using Ancplua.TaskEngine.Core.State;
using Fprog;

namespace Ancplua.TaskEngine.Core.Cli;

/// <summary>Pure text formatters for <c>task-engine</c> CLI commands.</summary>
public static class CliFormatter
{
    public const string HelpText = """
        task-engine: complete, reviewable task documents from a repository's findings.

          init --owner O --name N [--id ID] [--host github.com] [--force]
          scan --input FILE | --sarif FILE [--commit SHA]
          suggest [--json]
          show <task> [--json]
          prompt <task>
          export [<task>...] [--out FILE]
          sync [--remote-snapshot FILE] [--resolve] [--apply] [--json] [--timeout SECONDS]
          journal [--json]
          journal resolve <opId> (--adopt ISSUE | --abandon)
          run <task> [--again] [--launch] [--worktree-root DIR]

        Every command takes --repo DIR (default: the current directory) and --state DIR.
        <task> is a TaskId, a TaskId prefix of at least 6 hex digits, a readable key or a rule id.
        sync without --apply only prints the plan. Exit codes: 0 ok, 1 failure, 2 usage, 3 conflict or blocked.
        Specification: docs/task-engine-spec.md
        """;

    public static string FormatScan(ScanResult scan) =>
        string.Create(CultureInfo.InvariantCulture,
            $"Scan {Identity.Short(scan.Run.RunKey)} of {scan.Repository.FullName} at {Identity.Short(scan.Commit)}: {scan.Tasks.Sum(t => t.Findings.Length)} findings in {scan.Tasks.Length} tasks, {(scan.Run.Complete ? "complete" : "INCOMPLETE")} ({scan.Run.Tool}).\n")
        + FormatTaskTable(scan);

    public static string FormatSuggest(ScanResult scan) =>
        (scan.Run.Complete ? "" : "The latest scan is incomplete: absent findings do not mean fixed.\n") + FormatTaskTable(scan);

    public static string FormatTaskTable(ScanResult scan) =>
        string.Concat(scan.Tasks.Select(t => string.Create(CultureInfo.InvariantCulture, $"  {t.ShortId}  {t.Findings.Length,3}  {t.ReadableKey}  {t.Title}\n")));

    public static string FormatShow(ScanResult scan, TaskRecord task)
    {
        var b = new StringBuilder();
        b.Append(string.Create(CultureInfo.InvariantCulture,
            $"{task.Title}\n  key       {task.ReadableKey}\n  task id   {task.TaskId}\n  evidence  {task.EvidenceHash}\n  commit    {scan.Commit}  ({(scan.Run.Complete ? "complete" : "incomplete")} scan, {scan.Run.Tool})\n  findings  {task.Findings.Length}\n"));
        foreach (var f in task.Findings)
            b.Append(string.Create(CultureInfo.InvariantCulture, $"    {TaskBuilder.SeverityName(f.Severity),-7} {f.Location.Path}:{f.Location.StartLine}  {TaskBuilder.FirstLine(f.Message)}\n"));
        b.Append("  acceptance criteria\n");
        var n = 0;
        foreach (var c in task.AcceptanceCriteria) b.Append(string.Create(CultureInfo.InvariantCulture, $"    {++n}. {c}\n"));
        return b.ToString();
    }

    public static string FormatPlan(Plan plan, bool dryRun)
    {
        var b = new StringBuilder();
        b.Append(string.Create(CultureInfo.InvariantCulture, $"Plan for run {Identity.Short(plan.RunKey)} ({(plan.ScanComplete ? "complete" : "incomplete")} scan){(dryRun ? ", dry run: nothing is written" : "")}:\n"));
        foreach (var o in plan.Operations)
            b.Append(string.Create(CultureInfo.InvariantCulture, $"  {ActionName(o),-8} {Identity.Short(o.TaskId)}  {o.ReadableKey}  {o.Reason}\n"));
        if (plan.Operations.IsEmpty) b.Append("  (no tasks and no managed issues)\n");
        if (dryRun && plan.HasWrites) b.Append("Run `task-engine sync --apply` to write this plan.\n");
        return b.ToString();
    }

    public static string FormatResults(ImmutableArray<ApplyResult> results) =>
        string.Concat(results.Select(r => string.Create(CultureInfo.InvariantCulture,
            $"  {ActionName(r.Operation),-8} {OutcomeName(r.Outcome),-9} {Identity.Short(r.Operation.TaskId)}  {r.Message}\n")));

    public static string FormatJournal(ImmutableArray<JournalEntry> latest)
    {
        if (latest.IsEmpty) return "The journal is empty.\n";
        var b = new StringBuilder();
        foreach (var e in latest)
        {
            var issue = e.IssueNumber switch { Some<long> n => "#" + n.Value.ToString(CultureInfo.InvariantCulture), None => "-" };
            var detail = e.Detail switch { Some<string> d => "  " + d.Value, None => "" };
            b.Append(string.Create(CultureInfo.InvariantCulture, $"{e.OpId}  {OperationStateName(e.State),-9} {OperationKindName(e.Kind),-7} {issue,-6} {Identity.Short(e.TaskId)}  {e.At:u}{detail}\n"));
        }
        return b.ToString();
    }

    public static string FormatJobPrepared(JobRecord job, bool launch) =>
        string.Create(CultureInfo.InvariantCulture, $"Job {Identity.Short(job.JobId)}: worktree {job.Worktree} at {Identity.Short(job.Commit)}, prompt {job.PromptFile}.\n")
        + (launch ? "" : $"Start Claude Code there with: cd {ShellQuote(job.Worktree)} && claude \"$(cat {ShellQuote(job.PromptFile)})\"\n");

    public static string ActionName(PlanOperation op) => op switch
    {
        CreateIssue => "create", UpdateIssue => "update", ReopenIssue => "reopen", ResolveIssue => "resolve",
        AdoptIssue => "adopt", NoChange => "no-op", ReportOnly => "report", Conflict => "conflict", Blocked => "blocked",
    };

    public static ImmutableArray<long> OperationNumbers(PlanOperation op) => op switch
    {
        UpdateIssue u => [u.Number], ReopenIssue r => [r.Number], ResolveIssue r => [r.Number], AdoptIssue a => [a.Number],
        NoChange n => n.Number switch { Some<long> num => [num.Value], None => [] },
        ReportOnly r => r.Number switch { Some<long> num => [num.Value], None => [] },
        Conflict c => c.Numbers, CreateIssue or Blocked => [],
    };

    public static string OutcomeName(ApplyOutcome o) => o switch
    { ApplyOutcome.Done => "done", ApplyOutcome.Skipped => "skipped", ApplyOutcome.Conflict => "conflict", ApplyOutcome.Failed => "failed", ApplyOutcome.Ambiguous => "ambiguous", _ => "failed" };

    public static string OperationKindName(OperationKind k) => k switch
    { OperationKind.Create => "create", OperationKind.Update => "update", OperationKind.Reopen => "reopen", OperationKind.Resolve => "resolve", _ => "create" };

    public static string OperationStateName(OperationState s) => s switch
    { OperationState.Prepared => "prepared", OperationState.Confirmed => "confirmed", OperationState.Failed => "failed", OperationState.Ambiguous => "ambiguous", OperationState.Abandoned => "abandoned", _ => "prepared" };

    public static string ShellQuote(string path) => "'" + path.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
