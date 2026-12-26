using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Ancplua.TaskEngine.Core.Config;
using Ancplua.TaskEngine.Core.GitHub;
using Ancplua.TaskEngine.Core.Model;
using Ancplua.TaskEngine.Core.Rendering;
using Ancplua.TaskEngine.Core.State;
using Fprog;

namespace Ancplua.TaskEngine.Core.Reconciliation;

public sealed record PlanOptions(bool Resolve = false);

/// <summary>
/// Compares the desired tasks with the observed issues and the journal and decides, per task, what to
/// do. Pure: no I/O, the same inputs give the same plan (docs/architecture.md, "Reconciliation").
/// </summary>
public static class Reconciler
{
    public const string DismissedLabel = "task-engine:dismissed";

    /// <summary>How an issue relates to a task it names.</summary>
    private enum Link
    {
        /// <summary>Exactly one marker line, for this task.</summary>
        Managed,
        /// <summary>Marker lines for several tasks in one body, e.g. a person pasted another issue's text.</summary>
        SeveralMarkers,
        /// <summary>No marker line, but the task's "Task id" row: a person removed or broke the marker.</summary>
        MarkerRemoved,
    }

    private sealed record Linked(RemoteIssue Issue, Link Link, Option<IssueMarker> Marker);

    public static Plan Plan(
        ScanResult scan,
        EngineConfig config,
        ImmutableArray<RemoteIssue> issues,
        JournalView journal,
        PlanOptions options)
    {
        var tool = IssueBody.ToolLabel(scan.Run.Tool.Name);
        var index = Index(issues);
        var pending = GroupPendingCreates(journal.PendingCreates);
        var pendingReopens = GroupPendingReopens(journal.PendingReopens);

        var operations = ImmutableArray.CreateBuilder<PlanOperation>();
        foreach (var task in scan.Tasks.OrderBy(t => t.TaskId, StringComparer.Ordinal))
        {
            var linked = index.TryGetValue(task.TaskId, out var foundLinked) ? foundLinked : [];
            var waiting = pending.TryGetValue(task.TaskId, out var foundWaiting) ? foundWaiting : [];
            operations.AddRange(PlanDesired(scan, config, journal, tool, task, linked, waiting, pendingReopens));
        }

        var desired = scan.Tasks.Select(t => t.TaskId).ToImmutableHashSet(StringComparer.Ordinal);
        foreach (var (taskId, linked) in index
            .Where(p => !desired.Contains(p.Key) && !p.Value.IsEmpty)
            .OrderBy(p => p.Value is [var first, ..] ? first.Issue.Number : 0)
            .ThenBy(p => p.Key, StringComparer.Ordinal))
        {
            var waiting = pending.TryGetValue(taskId, out var foundWaiting) ? foundWaiting : [];
            operations.AddRange(PlanAbsent(scan, tool, options, taskId, linked, waiting, pendingReopens));
        }
        return new Plan(scan.Run.RunKey, scan.Run.Complete, operations.ToImmutable());
    }

    /// <summary>Everything the engine checks before a write: body, state, state reason and labels.</summary>
    public static string Snapshot(RemoteIssue issue)
    {
        var labels = string.Join("\n", issue.Labels.Order(StringComparer.Ordinal));
        var text = $"{IssueBody.BodyHash(issue.Body)}\n{issue.State}\n{issue.StateReason.Or("")}\n{labels}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    public static bool IsDismissed(RemoteIssue issue) =>
        issue.StateReason.Or("") == "not_planned" || issue.Labels.Contains(DismissedLabel, StringComparer.Ordinal);

    /// <summary>Pure pre-write guard check used by the shell before sending a GitHub issue update.</summary>
    public static Option<ApplyResult> CheckBeforeWrite(PlanOperation operation, RemoteIssue current, string expectedSnapshot)
    {
        var num = current.Number.ToString(CultureInfo.InvariantCulture);
        if (IsDismissed(current))
        {
            return new Some<ApplyResult>(new ApplyResult(
                operation, ApplyOutcome.Conflict, $"#{num} was dismissed since the plan; nothing written.", new Some<long>(current.Number)));
        }
        if (Snapshot(current) != expectedSnapshot)
        {
            return new Some<ApplyResult>(new ApplyResult(
                operation, ApplyOutcome.Conflict, $"#{num} changed since the plan; nothing written. Sync again.", new Some<long>(current.Number)));
        }
        return new None();
    }

    /// <summary>The issue GitHub answered with must carry the task's marker, or the write went wrong.</summary>
    public static ApplyResult VerifyWrittenIssue(PlanOperation operation, RemoteIssue issue, string successMessage)
    {
        var intact = IssueBody.Parse(issue.Body) switch
        {
            Some<IssueMarker> m when m.Value.TaskId == operation.TaskId => m.Value.Section switch
            {
                Some<ManagedSection> s => s.Value.Intact,
                None => false,
            },
            Some<IssueMarker> or None => false,
        };
        return intact
            ? new ApplyResult(operation, ApplyOutcome.Done, successMessage, new Some<long>(issue.Number))
            : new ApplyResult(operation, ApplyOutcome.Failed,
                $"#{issue.Number.ToString(CultureInfo.InvariantCulture)} does not carry the expected marker after the write.",
                new Some<long>(issue.Number));
    }

    private static ImmutableSortedDictionary<string, ImmutableArray<JournalEntry>> GroupPendingCreates(ImmutableArray<JournalEntry> entries) =>
        ImmutableSortedDictionary.Create<string, ImmutableArray<JournalEntry>>(StringComparer.Ordinal).SetItems(
            entries.GroupBy(e => e.TaskId, StringComparer.Ordinal)
                .Select(g => new KeyValuePair<string, ImmutableArray<JournalEntry>>(g.Key, [.. g])));

    private static ImmutableSortedDictionary<long, ImmutableArray<JournalEntry>> GroupPendingReopens(ImmutableArray<JournalEntry> entries) =>
        ImmutableSortedDictionary<long, ImmutableArray<JournalEntry>>.Empty.SetItems(
            entries.SelectMany(e => e.IssueNumber switch
                {
                    Some<long> n => [(Number: n.Value, Entry: e)],
                    None => Array.Empty<(long Number, JournalEntry Entry)>(),
                })
                .GroupBy(p => p.Number)
                .Select(g => new KeyValuePair<long, ImmutableArray<JournalEntry>>(g.Key, g.Select(p => p.Entry).ToImmutableArray())));

    private static ImmutableSortedDictionary<string, ImmutableArray<Linked>> Index(ImmutableArray<RemoteIssue> issues)
    {
        var pairs = ImmutableArray.CreateBuilder<(string TaskId, Linked Link)>();
        foreach (var issue in issues.OrderBy(i => i.Number))
        {
            var marked = IssueBody.MarkedTaskIds(issue.Body);
            if (marked is [var singleId])
            {
                pairs.Add((singleId, new Linked(issue, Link.Managed, IssueBody.Parse(issue.Body))));
            }
            else if (marked.Length > 1)
            {
                foreach (var id in marked)
                {
                    pairs.Add((id, new Linked(issue, Link.SeveralMarkers, new None())));
                }
            }
            else
            {
                foreach (var id in IssueBody.MentionedTaskIds(issue.Body))
                {
                    pairs.Add((id, new Linked(issue, Link.MarkerRemoved, new None())));
                }
            }
        }
        return ImmutableSortedDictionary.Create<string, ImmutableArray<Linked>>(StringComparer.Ordinal).SetItems(
            pairs.ToImmutable()
                .GroupBy(p => p.TaskId, StringComparer.Ordinal)
                .Select(g => new KeyValuePair<string, ImmutableArray<Linked>>(g.Key, g.Select(p => p.Link).ToImmutableArray())));
    }

    private static ImmutableArray<PlanOperation> PlanDesired(
        ScanResult scan,
        EngineConfig config,
        JournalView journal,
        string tool,
        TaskRecord task,
        ImmutableArray<Linked> linked,
        ImmutableArray<JournalEntry> waiting,
        ImmutableSortedDictionary<long, ImmutableArray<JournalEntry>> pendingReopens)
    {
        var ops = ImmutableArray.CreateBuilder<PlanOperation>();
        var key = task.ReadableKey;
        if (linked.FirstOrDefault(l => l.Link != Link.Managed) is { } firstUnclear)
        {
            var why = firstUnclear.Link == Link.SeveralMarkers
                ? "holds the markers of several tasks"
                : "names this task but its marker line is gone";
            ops.Add(new Conflict(task.TaskId, key,
                $"#{firstUnclear.Issue.Number.ToString(CultureInfo.InvariantCulture)} {why}; nothing is created or written until a person fixes it.",
                linked.Select(l => l.Issue.Number).Distinct().Order().ToImmutableArray()));
            return ops.ToImmutable();
        }
        if (linked.Length > 1)
        {
            ops.Add(new Conflict(task.TaskId, key, "Several issues carry this task's marker; nothing is written and nothing is deleted.",
                linked.Select(l => l.Issue.Number).ToImmutableArray()));
            return ops.ToImmutable();
        }

        if (!waiting.IsEmpty)
        {
            if (linked is not [var singleLinked, ..])
            {
                foreach (var entry in waiting)
                {
                    ops.Add(new Blocked(task.TaskId, key,
                        $"Create {entry.OpId} has an unknown outcome and its issue was not found. Retry or abandon it with `task-engine journal resolve`.",
                        entry.OpId));
                }
                return ops.ToImmutable();
            }
            var linkedNum = singleLinked.Issue.Number.ToString(CultureInfo.InvariantCulture);
            foreach (var entry in waiting)
            {
                ops.Add(new AdoptIssue(task.TaskId, key, $"Pending create {entry.OpId} reached GitHub as #{linkedNum}.",
                    entry.OpId, singleLinked.Issue.Number));
            }
        }

        var section = TaskRenderer.IssueSection(scan, task);
        if (linked is not [var primary, ..])
        {
            ops.Add(new CreateIssue(task.TaskId, key, "No issue has this task's marker.", task.Title,
                IssueBody.Create(task.TaskId, tool, task.EvidenceHash, section), config.EffectiveLabels));
            return ops.ToImmutable();
        }

        var issue = primary.Issue;
        var issueNum = issue.Number.ToString(CultureInfo.InvariantCulture);
        if (issue.IsOpen && pendingReopens.TryGetValue(issue.Number, out var openReopens))
        {
            foreach (var entry in openReopens)
            {
                ops.Add(new AdoptIssue(task.TaskId, key, $"Pending reopen {entry.OpId} reached GitHub on #{issueNum}.",
                    entry.OpId, issue.Number, OperationKind.Reopen));
            }
        }
        if (IsDismissed(issue))
        {
            ops.Add(new ReportOnly(task.TaskId, key, $"#{issueNum} was dismissed by a person; the engine does not reopen or recreate it.", new Some<long>(issue.Number)));
            return ops.ToImmutable();
        }

        var maybeSection = primary.Marker switch
        {
            Some<IssueMarker> m => m.Value.Section,
            None => new None(),
        };
        ops.Add(maybeSection switch
        {
            Some<ManagedSection> s when s.Value.Intact => PlanExistingIssue(config, journal, task, issue, issueNum, s.Value, section),
            Some<ManagedSection> => new Conflict(task.TaskId, key, $"#{issueNum} has a managed section a person edited; the engine does not overwrite it.", [issue.Number]),
            None => new Conflict(task.TaskId, key, $"#{issueNum} has no managed section; the engine does not overwrite it.", [issue.Number]),
        });
        return ops.ToImmutable();
    }

    private static PlanOperation PlanExistingIssue(
        EngineConfig config,
        JournalView journal,
        TaskRecord task,
        RemoteIssue issue,
        string issueNum,
        ManagedSection current,
        string section)
    {
        var key = task.ReadableKey;
        var bodyText = issue.Body.Or("");

        // The section shows more than the evidence (commit, scan state, criteria), so it is refreshed
        // whenever what it would show differs from what it shows.
        var stale = current.ContentHash != IssueBody.SectionHash(section);
        var refreshed = stale
            ? IssueBody.ReplaceSection(bodyText, task.EvidenceHash, section).Or(bodyText)
            : bodyText;

        if (!issue.IsOpen)
        {
            if (!journal.ResolvedByEngine.Contains(issue.Number))
            {
                return new ReportOnly(task.TaskId, key, $"#{issueNum} was closed by a person and the finding is back; the engine does not reopen it.", new Some<long>(issue.Number));
            }
            return config.EffectivePolicy.ReopenResolved
                ? new ReopenIssue(task.TaskId, key, $"#{issueNum} was resolved by the engine and the finding is back.", issue.Number, refreshed, Snapshot(issue))
                : new ReportOnly(task.TaskId, key, $"#{issueNum} is closed and the finding is back; the policy does not reopen.", new Some<long>(issue.Number));
        }

        return stale
            ? new UpdateIssue(task.TaskId, key, $"#{issueNum} shows an older state of the task.", issue.Number, refreshed, Snapshot(issue))
            : new NoChange(task.TaskId, key, $"#{issueNum} is current.", new Some<long>(issue.Number));
    }

    private static ImmutableArray<PlanOperation> PlanAbsent(
        ScanResult scan,
        string tool,
        PlanOptions options,
        string taskId,
        ImmutableArray<Linked> linked,
        ImmutableArray<JournalEntry> waiting,
        ImmutableSortedDictionary<long, ImmutableArray<JournalEntry>> pendingReopens)
    {
        var ops = ImmutableArray.CreateBuilder<PlanOperation>();

        // Only this scanner's issues are this scan's business; an issue whose markers are unclear is
        // reported only when this task already carries this scanner's marker.
        var ours = linked.Where(l => l.Link == Link.Managed && l.Marker switch
        {
            Some<IssueMarker> m => m.Value.Tool == tool,
            None => false,
        }).ToImmutableArray();
        if (ours is not [var firstOurs, ..])
        {
            return ops.ToImmutable();
        }

        var issue = firstOurs.Issue;
        var issueNum = issue.Number.ToString(CultureInfo.InvariantCulture);
        var key = $"#{issueNum} {issue.Title}";
        if (linked.FirstOrDefault(l => l.Link != Link.Managed) is { } firstUnclear)
        {
            var why = firstUnclear.Link == Link.SeveralMarkers
                ? "holds the markers of several tasks"
                : "names this task but its marker line is gone";
            ops.Add(new Conflict(taskId, key,
                $"#{firstUnclear.Issue.Number.ToString(CultureInfo.InvariantCulture)} {why}; nothing is written or resolved until a person fixes it.",
                linked.Select(l => l.Issue.Number).Distinct().Order().ToImmutableArray()));
            return ops.ToImmutable();
        }
        if (ours.Length > 1)
        {
            ops.Add(new Conflict(taskId, key, "Several issues carry this task's marker.", ours.Select(l => l.Issue.Number).ToImmutableArray()));
            return ops.ToImmutable();
        }

        foreach (var entry in waiting)
        {
            ops.Add(new AdoptIssue(taskId, key, $"Pending create {entry.OpId} reached GitHub as #{issueNum}.", entry.OpId, issue.Number));
        }
        if (issue.IsOpen && pendingReopens.TryGetValue(issue.Number, out var openReopens))
        {
            foreach (var entry in openReopens)
            {
                ops.Add(new AdoptIssue(taskId, key, $"Pending reopen {entry.OpId} reached GitHub on #{issueNum}.",
                    entry.OpId, issue.Number, OperationKind.Reopen));
            }
        }

        if (!issue.IsOpen || IsDismissed(issue))
        {
            return ops.ToImmutable();
        }
        if (!scan.Run.Complete)
        {
            ops.Add(new ReportOnly(taskId, key, $"#{issueNum} is absent from an incomplete scan; it stays open.", new Some<long>(issue.Number)));
        }
        else if (!options.Resolve)
        {
            ops.Add(new ReportOnly(taskId, key, $"#{issueNum} is absent from a complete scan. Close it with `sync --apply --resolve` once the fix is verified.", new Some<long>(issue.Number)));
        }
        else if (firstOurs.Marker switch
        {
            Some<IssueMarker> { Value.Section: Some<ManagedSection> s } => s.Value.Intact,
            Some<IssueMarker> or None => false,
        })
        {
            ops.Add(new ResolveIssue(taskId, key, $"#{issueNum} is absent from a complete scan.", issue.Number, issue.Body.Or(""), Snapshot(issue)));
        }
        else
        {
            ops.Add(new Conflict(taskId, key, $"#{issueNum} has a managed section a person edited or removed; resolve it by hand.", [issue.Number]));
        }
        return ops.ToImmutable();
    }
}
