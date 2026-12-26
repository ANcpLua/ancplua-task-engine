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

    public static string FormatScan(ScanResult scan)
    {
        var findings = scan.Tasks.Sum(t => t.Findings.Length).ToString(CultureInfo.InvariantCulture);
        var taskCount = scan.Tasks.Length.ToString(CultureInfo.InvariantCulture);
        var stateText = scan.Run.Complete ? "complete" : "INCOMPLETE";
        return "Scan " + Identity.Short(scan.Run.RunKey) + " of " + scan.Repository.FullName + " at " + Identity.Short(scan.Commit)
            + ": " + findings + " findings in " + taskCount + " tasks, " + stateText + " (" + scan.Run.Tool + ").\n"
            + FormatTaskTable(scan);
    }

    public static string FormatSuggest(ScanResult scan)
    {
        var prefix = scan.Run.Complete ? "" : "The latest scan is incomplete: absent findings do not mean fixed.\n";
        return prefix + FormatTaskTable(scan);
    }

    public static string FormatTaskTable(ScanResult scan)
    {
        var builder = new StringBuilder();
        foreach (var task in scan.Tasks)
        {
            var count = task.Findings.Length.ToString(CultureInfo.InvariantCulture).PadLeft(3);
            builder.Append("  ").Append(task.ShortId).Append("  ").Append(count).Append("  ")
                .Append(task.ReadableKey).Append("  ").Append(task.Title).Append('\n');
        }
        return builder.ToString();
    }

    public static string FormatShow(ScanResult scan, TaskRecord task)
    {
        var builder = new StringBuilder();
        var scanState = scan.Run.Complete ? "complete" : "incomplete";
        builder.Append(task.Title).Append('\n');
        builder.Append("  key       ").Append(task.ReadableKey).Append('\n');
        builder.Append("  task id   ").Append(task.TaskId).Append('\n');
        builder.Append("  evidence  ").Append(task.EvidenceHash).Append('\n');
        builder.Append("  commit    ").Append(scan.Commit).Append("  (").Append(scanState).Append(" scan, ").Append(scan.Run.Tool.ToString()).Append(")\n");
        builder.Append("  findings  ").Append(task.Findings.Length.ToString(CultureInfo.InvariantCulture)).Append('\n');
        foreach (var f in task.Findings)
        {
            var severity = TaskBuilder.SeverityName(f.Severity).PadRight(7);
            var startLine = f.Location.StartLine.ToString(CultureInfo.InvariantCulture);
            builder.Append("    ").Append(severity).Append(' ').Append(f.Location.Path).Append(':').Append(startLine)
                .Append("  ").Append(TaskBuilder.FirstLine(f.Message)).Append('\n');
        }
        builder.Append("  acceptance criteria\n");
        var number = 0;
        foreach (var criterion in task.AcceptanceCriteria)
        {
            number++;
            builder.Append("    ").Append(number.ToString(CultureInfo.InvariantCulture)).Append(". ").Append(criterion).Append('\n');
        }
        return builder.ToString();
    }

    public static string FormatPlan(Plan plan, bool dryRun)
    {
        var builder = new StringBuilder();
        var scanState = plan.ScanComplete ? "complete" : "incomplete";
        var dryRunText = dryRun ? ", dry run: nothing is written" : "";
        builder.Append("Plan for run ").Append(Identity.Short(plan.RunKey)).Append(" (").Append(scanState).Append(" scan)").Append(dryRunText).Append(":\n");
        foreach (var o in plan.Operations)
        {
            builder.Append("  ").Append(ActionName(o).PadRight(8)).Append(' ').Append(Identity.Short(o.TaskId))
                .Append("  ").Append(o.ReadableKey).Append("  ").Append(o.Reason).Append('\n');
        }
        if (plan.Operations.IsEmpty) builder.Append("  (no tasks and no managed issues)\n");
        if (dryRun && plan.HasWrites) builder.Append("Run `task-engine sync --apply` to write this plan.\n");
        return builder.ToString();
    }

    public static string FormatResults(ImmutableArray<ApplyResult> results)
    {
        var builder = new StringBuilder();
        foreach (var r in results)
        {
            builder.Append("  ").Append(ActionName(r.Operation).PadRight(8)).Append(' ').Append(OutcomeName(r.Outcome).PadRight(9))
                .Append(' ').Append(Identity.Short(r.Operation.TaskId)).Append("  ").Append(r.Message).Append('\n');
        }
        return builder.ToString();
    }

    public static string FormatJournal(ImmutableArray<JournalEntry> latest)
    {
        if (latest.IsEmpty) return "The journal is empty.\n";
        var builder = new StringBuilder();
        foreach (var e in latest)
        {
            var issue = e.IssueNumber switch
            {
                Some<long> number => "#" + number.Value.ToString(CultureInfo.InvariantCulture),
                None => "-",
            };
            var detail = e.Detail switch
            {
                Some<string> text => "  " + text.Value,
                None => "",
            };
            var at = e.At.ToString("u", CultureInfo.InvariantCulture);
            builder.Append(e.OpId).Append("  ").Append(OperationStateName(e.State).PadRight(9)).Append(' ')
                .Append(OperationKindName(e.Kind).PadRight(7)).Append(' ').Append(issue.PadRight(6)).Append(' ')
                .Append(Identity.Short(e.TaskId)).Append("  ").Append(at).Append(detail).Append('\n');
        }
        return builder.ToString();
    }

    public static string FormatJobPrepared(JobRecord job, bool launch)
    {
        var builder = new StringBuilder();
        builder.Append("Job ").Append(Identity.Short(job.JobId)).Append(": worktree ").Append(job.Worktree)
            .Append(" at ").Append(Identity.Short(job.Commit)).Append(", prompt ").Append(job.PromptFile).Append(".\n");
        if (!launch)
        {
            builder.Append("Start Claude Code there with: cd ").Append(ShellQuote(job.Worktree))
                .Append(" && claude \"$(cat ").Append(ShellQuote(job.PromptFile)).Append(")\"\n");
        }
        return builder.ToString();
    }

    public static string ActionName(PlanOperation operation) => operation switch
    {
        CreateIssue => "create",
        UpdateIssue => "update",
        ReopenIssue => "reopen",
        ResolveIssue => "resolve",
        AdoptIssue => "adopt",
        NoChange => "no-op",
        ReportOnly => "report",
        Conflict => "conflict",
        Blocked => "blocked",
    };

    public static ImmutableArray<long> OperationNumbers(PlanOperation operation) => operation switch
    {
        UpdateIssue u => [u.Number],
        ReopenIssue r => [r.Number],
        ResolveIssue r => [r.Number],
        AdoptIssue a => [a.Number],
        NoChange n => n.Number switch { Some<long> num => [num.Value], None => [] },
        ReportOnly r => r.Number switch { Some<long> num => [num.Value], None => [] },
        Conflict conflict => conflict.Numbers,
        CreateIssue or Blocked => [],
    };

    public static string OutcomeName(ApplyOutcome outcome) => outcome switch
    {
        ApplyOutcome.Done => "done",
        ApplyOutcome.Skipped => "skipped",
        ApplyOutcome.Conflict => "conflict",
        ApplyOutcome.Failed => "failed",
        ApplyOutcome.Ambiguous => "ambiguous",
        _ => "failed",
    };

    public static string OperationKindName(OperationKind kind) => kind switch
    {
        OperationKind.Create => "create",
        OperationKind.Update => "update",
        OperationKind.Reopen => "reopen",
        OperationKind.Resolve => "resolve",
        _ => "create",
    };

    public static string OperationStateName(OperationState state) => state switch
    {
        OperationState.Prepared => "prepared",
        OperationState.Confirmed => "confirmed",
        OperationState.Failed => "failed",
        OperationState.Ambiguous => "ambiguous",
        OperationState.Abandoned => "abandoned",
        _ => "prepared",
    };

    public static string ShellQuote(string path) => "'" + path.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
