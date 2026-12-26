using System.Security.Cryptography;
using System.Text;
using Ancplua.TaskEngine.Config;
using Ancplua.TaskEngine.GitHub;
using Ancplua.TaskEngine.Model;
using Ancplua.TaskEngine.Rendering;
using Ancplua.TaskEngine.State;

namespace Ancplua.TaskEngine.Reconciliation;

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

    private sealed record Linked(RemoteIssue Issue, Link Link, IssueMarker? Marker);

    public static Plan Plan(ScanResult scan, EngineConfig config, IReadOnlyList<RemoteIssue> issues, JournalView journal, PlanOptions options)
    {
        var tool = IssueBody.ToolLabel(scan.Run.Tool.Name);
        var index = Index(issues);
        var pending = journal.PendingCreates
            .GroupBy(e => e.TaskId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        var pendingReopens = journal.PendingReopens
            .Where(e => e.IssueNumber is not null)
            .GroupBy(e => e.IssueNumber!.Value)
            .ToDictionary(g => g.Key, g => g.ToList());

        var operations = new List<PlanOperation>();
        foreach (var task in scan.Tasks.OrderBy(t => t.TaskId, StringComparer.Ordinal))
        {
            operations.AddRange(PlanDesired(scan, config, journal, tool, task,
                index.GetValueOrDefault(task.TaskId) ?? [],
                pending.GetValueOrDefault(task.TaskId) ?? [],
                pendingReopens));
        }

        var desired = scan.Tasks.Select(t => t.TaskId).ToHashSet(StringComparer.Ordinal);
        foreach (var (taskId, linked) in index.OrderBy(p => p.Value[0].Issue.Number))
        {
            if (!desired.Contains(taskId))
            {
                operations.AddRange(PlanAbsent(scan, tool, options, taskId, linked,
                    pending.GetValueOrDefault(taskId) ?? [],
                    pendingReopens));
            }
        }
        return new Plan(scan.Run.RunKey, scan.Run.Complete, operations);
    }

    /// <summary>Everything the engine checks before a write: body, state, state reason and labels.</summary>
    public static string Snapshot(RemoteIssue issue)
    {
        var labels = string.Join("\n", issue.Labels.Order(StringComparer.Ordinal));
        var text = $"{IssueBody.BodyHash(issue.Body)}\n{issue.State}\n{issue.StateReason}\n{labels}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    public static bool IsDismissed(RemoteIssue issue) =>
        issue.StateReason == "not_planned" || issue.Labels.Contains(DismissedLabel, StringComparer.Ordinal);

    private static Dictionary<string, List<Linked>> Index(IReadOnlyList<RemoteIssue> issues)
    {
        var index = new Dictionary<string, List<Linked>>(StringComparer.Ordinal);
        void Add(string taskId, Linked linked)
        {
            if (!index.TryGetValue(taskId, out var list)) index[taskId] = list = [];
            list.Add(linked);
        }

        foreach (var issue in issues.OrderBy(i => i.Number))
        {
            var marked = IssueBody.MarkedTaskIds(issue.Body);
            if (marked.Count == 1)
            {
                Add(marked[0], new Linked(issue, Link.Managed, IssueBody.Parse(issue.Body)));
            }
            else if (marked.Count > 1)
            {
                foreach (var id in marked) Add(id, new Linked(issue, Link.SeveralMarkers, null));
            }
            else
            {
                foreach (var id in IssueBody.MentionedTaskIds(issue.Body)) Add(id, new Linked(issue, Link.MarkerRemoved, null));
            }
        }
        return index;
    }

    private static IEnumerable<PlanOperation> PlanDesired(
        ScanResult scan, EngineConfig config, JournalView journal, string tool, TaskRecord task,
        IReadOnlyList<Linked> linked, IReadOnlyList<JournalEntry> waiting,
        IReadOnlyDictionary<long, List<JournalEntry>> pendingReopens)
    {
        var key = task.ReadableKey;
        var unclear = linked.Where(l => l.Link != Link.Managed).ToList();
        if (unclear.Count > 0)
        {
            var why = unclear[0].Link == Link.SeveralMarkers
                ? "holds the markers of several tasks"
                : "names this task but its marker line is gone";
            yield return new Conflict(task.TaskId, key, $"#{unclear[0].Issue.Number} {why}; nothing is created or written until a person fixes it.",
                linked.Select(l => l.Issue.Number).Distinct().Order().ToList());
            yield break;
        }
        if (linked.Count > 1)
        {
            yield return new Conflict(task.TaskId, key, "Several issues carry this task's marker; nothing is written and nothing is deleted.",
                linked.Select(l => l.Issue.Number).ToList());
            yield break;
        }

        if (waiting.Count > 0)
        {
            if (linked.Count == 0)
            {
                foreach (var entry in waiting)
                {
                    yield return new Blocked(task.TaskId, key,
                        $"Create {entry.OpId} has an unknown outcome and its issue was not found. Retry or abandon it with `task-engine journal resolve`.",
                        entry.OpId);
                }
                yield break;
            }
            foreach (var entry in waiting)
            {
                yield return new AdoptIssue(task.TaskId, key, $"Pending create {entry.OpId} reached GitHub as #{linked[0].Issue.Number}.",
                    entry.OpId, linked[0].Issue.Number);
            }
        }

        var section = TaskRenderer.IssueSection(scan, task);
        if (linked.Count == 0)
        {
            yield return new CreateIssue(task.TaskId, key, "No issue has this task's marker.", task.Title,
                IssueBody.Create(task.TaskId, tool, task.EvidenceHash, section), config.EffectiveLabels);
            yield break;
        }

        var (issue, _, marker) = linked[0];
        if (issue.IsOpen && pendingReopens.TryGetValue(issue.Number, out var openReopens))
        {
            foreach (var entry in openReopens)
            {
                yield return new AdoptIssue(task.TaskId, key, $"Pending reopen {entry.OpId} reached GitHub on #{issue.Number}.",
                    entry.OpId, issue.Number, OperationKind.Reopen);
            }
        }
        if (IsDismissed(issue))
        {
            yield return new ReportOnly(task.TaskId, key, $"#{issue.Number} was dismissed by a person; the engine does not reopen or recreate it.", issue.Number);
            yield break;
        }
        if (marker!.Section is not { Intact: true } current)
        {
            var why = marker.Section is null ? "has no managed section" : "has a managed section a person edited";
            yield return new Conflict(task.TaskId, key, $"#{issue.Number} {why}; the engine does not overwrite it.", [issue.Number]);
            yield break;
        }

        // The section shows more than the evidence (commit, scan state, criteria), so it is refreshed
        // whenever what it would show differs from what it shows.
        var stale = current.ContentHash != IssueBody.SectionHash(section);
        var refreshed = stale ? IssueBody.ReplaceSection(issue.Body!, task.EvidenceHash, section)! : issue.Body!;
        if (!issue.IsOpen)
        {
            if (!journal.ResolvedByEngine.Contains(issue.Number))
            {
                yield return new ReportOnly(task.TaskId, key, $"#{issue.Number} was closed by a person and the finding is back; the engine does not reopen it.", issue.Number);
            }
            else if (config.EffectivePolicy.ReopenResolved)
            {
                yield return new ReopenIssue(task.TaskId, key, $"#{issue.Number} was resolved by the engine and the finding is back.", issue.Number, refreshed, Snapshot(issue));
            }
            else
            {
                yield return new ReportOnly(task.TaskId, key, $"#{issue.Number} is closed and the finding is back; the policy does not reopen.", issue.Number);
            }
            yield break;
        }

        yield return stale
            ? new UpdateIssue(task.TaskId, key, $"#{issue.Number} shows an older state of the task.", issue.Number, refreshed, Snapshot(issue))
            : new NoChange(task.TaskId, key, $"#{issue.Number} is current.", issue.Number);
    }

    private static IEnumerable<PlanOperation> PlanAbsent(
        ScanResult scan, string tool, PlanOptions options, string taskId, IReadOnlyList<Linked> linked,
        IReadOnlyList<JournalEntry> waiting,
        IReadOnlyDictionary<long, List<JournalEntry>> pendingReopens)
    {
        // Only this scanner's issues are this scan's business; an issue whose markers are unclear is
        // reported only when this task already carries this scanner's marker.
        var ours = linked.Where(l => l.Link == Link.Managed && l.Marker!.Tool == tool).ToList();
        if (ours.Count == 0) yield break;
        var first = ours[0].Issue;
        var key = $"#{first.Number} {first.Title}";
        var unclear = linked.Where(l => l.Link != Link.Managed).ToList();
        if (unclear.Count > 0)
        {
            var why = unclear[0].Link == Link.SeveralMarkers
                ? "holds the markers of several tasks"
                : "names this task but its marker line is gone";
            yield return new Conflict(taskId, key, $"#{unclear[0].Issue.Number} {why}; nothing is written or resolved until a person fixes it.",
                linked.Select(l => l.Issue.Number).Distinct().Order().ToList());
            yield break;
        }
        if (ours.Count > 1)
        {
            yield return new Conflict(taskId, key, "Several issues carry this task's marker.", ours.Select(l => l.Issue.Number).ToList());
            yield break;
        }

        var (issue, _, marker) = ours[0];
        foreach (var entry in waiting)
        {
            yield return new AdoptIssue(taskId, key, $"Pending create {entry.OpId} reached GitHub as #{issue.Number}.",
                entry.OpId, issue.Number);
        }
        if (issue.IsOpen && pendingReopens.TryGetValue(issue.Number, out var openReopens))
        {
            foreach (var entry in openReopens)
            {
                yield return new AdoptIssue(taskId, key, $"Pending reopen {entry.OpId} reached GitHub on #{issue.Number}.",
                    entry.OpId, issue.Number, OperationKind.Reopen);
            }
        }
        if (!issue.IsOpen || IsDismissed(issue)) yield break;
        if (!scan.Run.Complete)
        {
            yield return new ReportOnly(taskId, key, $"#{issue.Number} is absent from an incomplete scan; it stays open.", issue.Number);
            yield break;
        }
        if (!options.Resolve)
        {
            yield return new ReportOnly(taskId, key, $"#{issue.Number} is absent from a complete scan. Close it with `sync --apply --resolve` once the fix is verified.", issue.Number);
            yield break;
        }
        if (marker!.Section is not { Intact: true })
        {
            yield return new Conflict(taskId, key, $"#{issue.Number} has a managed section a person edited or removed; resolve it by hand.", [issue.Number]);
            yield break;
        }
        yield return new ResolveIssue(taskId, key, $"#{issue.Number} is absent from a complete scan.", issue.Number, issue.Body!, Snapshot(issue));
    }
}
