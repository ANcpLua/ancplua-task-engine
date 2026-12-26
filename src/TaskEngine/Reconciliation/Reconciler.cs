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

    private enum Link
    {
        Managed,
        SeveralMarkers,
        MarkerRemoved,
    }

    private sealed record Linked(RemoteIssue Issue, Link Link, Option<IssueMarker> Marker);

    public static Plan Plan(
        ScanResult scan, EngineConfig config, ImmutableArray<RemoteIssue> issues, JournalView journal, PlanOptions options)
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
        var absentEntries = index
            .Where(p => !desired.Contains(p.Key) && !p.Value.IsEmpty)
            .OrderBy(p => FirstIssueNumber(p.Value))
            .ThenBy(p => p.Key, StringComparer.Ordinal);
        foreach (var (taskId, linked) in absentEntries)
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
        var stateReason = issue.StateReason switch
        {
            Some<string> r => r.Value,
            None => "",
        };
        var text = $"{IssueBody.BodyHash(issue.Body)}\n{issue.State}\n{stateReason}\n{labels}";
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    public static bool IsDismissed(RemoteIssue issue)
    {
        var notPlanned = issue.StateReason switch
        {
            Some<string> r => r.Value == "not_planned",
            None => false,
        };
        return notPlanned || issue.Labels.Contains(DismissedLabel, StringComparer.Ordinal);
    }

    /// <summary>Pure pre-write guard check used by the shell before sending a GitHub issue update.</summary>
    public static Option<ApplyResult> CheckBeforeWrite(PlanOperation operation, RemoteIssue current, string expectedSnapshot)
    {
        var number = current.Number;
        var num = number.ToString(CultureInfo.InvariantCulture);
        if (IsDismissed(current))
        {
            return new Some<ApplyResult>(new ApplyResult(
                operation, ApplyOutcome.Conflict, $"#{num} was dismissed since the plan; nothing written.", new Some<long>(number)));
        }
        if (Snapshot(current) != expectedSnapshot)
        {
            return new Some<ApplyResult>(new ApplyResult(
                operation, ApplyOutcome.Conflict, $"#{num} changed since the plan; nothing written. Sync again.", new Some<long>(number)));
        }
        return new None();
    }

    /// <summary>The issue GitHub answered with must carry the task's marker, or the write went wrong.</summary>
    public static ApplyResult VerifyWrittenIssue(PlanOperation operation, RemoteIssue issue, string successMessage)
    {
        var intact = IssueBody.Parse(issue.Body) switch
        {
            Some<IssueMarker> marker when marker.Value.TaskId == operation.TaskId => marker.Value.Section switch
            {
                Some<ManagedSection> section => section.Value.Intact,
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

    private static long FirstIssueNumber(ImmutableArray<Linked> linked) => linked is [var first, ..] ? first.Issue.Number : 0;

    private static ImmutableSortedDictionary<string, ImmutableArray<JournalEntry>> GroupPendingCreates(ImmutableArray<JournalEntry> entries)
    {
        var result = ImmutableSortedDictionary.CreateBuilder<string, ImmutableArray<JournalEntry>>(StringComparer.Ordinal);
        foreach (var group in entries.GroupBy(e => e.TaskId, StringComparer.Ordinal))
        {
            result[group.Key] = [.. group];
        }
        return result.ToImmutable();
    }

    private static ImmutableSortedDictionary<long, ImmutableArray<JournalEntry>> GroupPendingReopens(ImmutableArray<JournalEntry> entries)
    {
        var pairs = ImmutableArray.CreateBuilder<(long Number, JournalEntry Entry)>();
        foreach (var entry in entries)
        {
            switch (entry.IssueNumber)
            {
                case Some<long> someNumber:
                    pairs.Add((someNumber.Value, entry));
                    break;
                case None:
                    break;
            }
        }
        var result = ImmutableSortedDictionary.CreateBuilder<long, ImmutableArray<JournalEntry>>();
        foreach (var group in pairs.ToImmutable().GroupBy(p => p.Number))
        {
            result[group.Key] = group.Select(p => p.Entry).ToImmutableArray();
        }
        return result.ToImmutable();
    }

    private static ImmutableSortedDictionary<string, ImmutableArray<Linked>> Index(ImmutableArray<RemoteIssue> issues)
    {
        var mutable = new Dictionary<string, ImmutableArray<Linked>.Builder>(StringComparer.Ordinal);
        foreach (var issue in issues.OrderBy(i => i.Number))
        {
            var marked = IssueBody.MarkedTaskIds(issue.Body);
            if (marked is [var singleId])
            {
                if (!mutable.TryGetValue(singleId, out var builder))
                {
                    builder = ImmutableArray.CreateBuilder<Linked>();
                    mutable[singleId] = builder;
                }
                builder.Add(new Linked(issue, Link.Managed, IssueBody.Parse(issue.Body)));
            }
            else if (marked.Length > 1)
            {
                foreach (var id in marked)
                {
                    if (!mutable.TryGetValue(id, out var builder))
                    {
                        builder = ImmutableArray.CreateBuilder<Linked>();
                        mutable[id] = builder;
                    }
                    builder.Add(new Linked(issue, Link.SeveralMarkers, new None()));
                }
            }
            else
            {
                foreach (var id in IssueBody.MentionedTaskIds(issue.Body))
                {
                    if (!mutable.TryGetValue(id, out var builder))
                    {
                        builder = ImmutableArray.CreateBuilder<Linked>();
                        mutable[id] = builder;
                    }
                    builder.Add(new Linked(issue, Link.MarkerRemoved, new None()));
                }
            }
        }
        var result = ImmutableSortedDictionary.CreateBuilder<string, ImmutableArray<Linked>>(StringComparer.Ordinal);
        foreach (var (id, builder) in mutable.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            result[id] = builder.ToImmutable();
        }
        return result.ToImmutable();
    }

    private static ImmutableArray<PlanOperation> PlanDesired(
        ScanResult scan, EngineConfig config, JournalView journal, string tool, TaskRecord task,
        ImmutableArray<Linked> linked, ImmutableArray<JournalEntry> waiting,
        ImmutableSortedDictionary<long, ImmutableArray<JournalEntry>> pendingReopens)
    {
        var ops = ImmutableArray.CreateBuilder<PlanOperation>();
        var key = task.ReadableKey;
        var unclear = linked.Where(l => l.Link != Link.Managed).ToImmutableArray();
        if (unclear is [var firstUnclear, ..])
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

        Option<ManagedSection> maybeSection = primary.Marker switch
        {
            Some<IssueMarker> m => m.Value.Section,
            None => new None(),
        };
        ops.Add(maybeSection switch
        {
            Some<ManagedSection> someSection when someSection.Value.Intact => PlanExistingIssue(config, journal, task, issue, issueNum, someSection.Value, section),
            Some<ManagedSection> => new Conflict(task.TaskId, key, $"#{issueNum} has a managed section a person edited; the engine does not overwrite it.", [issue.Number]),
            None => new Conflict(task.TaskId, key, $"#{issueNum} has no managed section; the engine does not overwrite it.", [issue.Number]),
        });
        return ops.ToImmutable();
    }

    private static PlanOperation PlanExistingIssue(
        EngineConfig config, JournalView journal, TaskRecord task, RemoteIssue issue, string issueNum, ManagedSection current, string section)
    {
        var key = task.ReadableKey;
        var bodyText = issue.Body switch
        {
            Some<string> b => b.Value,
            None => "",
        };
        var stale = current.ContentHash != IssueBody.SectionHash(section);
        var refreshed = stale
            ? IssueBody.ReplaceSection(bodyText, task.EvidenceHash, section) switch
            {
                Some<string> replaced => replaced.Value,
                None => bodyText,
            }
            : bodyText;

        if (!issue.IsOpen)
        {
            if (!journal.ResolvedByEngine.Contains(issue.Number))
            {
                return new ReportOnly(task.TaskId, key, $"#{issueNum} was closed by a person and the finding is back; the engine does not reopen it.", new Some<long>(issue.Number));
            }
            if (config.EffectivePolicy.ReopenResolved)
            {
                return new ReopenIssue(task.TaskId, key, $"#{issueNum} was resolved by the engine and the finding is back.", issue.Number, refreshed, Snapshot(issue));
            }
            return new ReportOnly(task.TaskId, key, $"#{issueNum} is closed and the finding is back; the policy does not reopen.", new Some<long>(issue.Number));
        }

        return stale
            ? new UpdateIssue(task.TaskId, key, $"#{issueNum} shows an older state of the task.", issue.Number, refreshed, Snapshot(issue))
            : new NoChange(task.TaskId, key, $"#{issueNum} is current.", new Some<long>(issue.Number));
    }

    private static ImmutableArray<PlanOperation> PlanAbsent(
        ScanResult scan, string tool, PlanOptions options, string taskId, ImmutableArray<Linked> linked,
        ImmutableArray<JournalEntry> waiting,
        ImmutableSortedDictionary<long, ImmutableArray<JournalEntry>> pendingReopens)
    {
        var ops = ImmutableArray.CreateBuilder<PlanOperation>();
        var ours = linked.Where(l => l.Link == Link.Managed && l.Marker switch
        {
            Some<IssueMarker> m => m.Value.Tool == tool,
            None => false,
        }).ToImmutableArray();
        if (ours is not [var firstOurs, ..]) return ops.ToImmutable();

        var first = firstOurs.Issue;
        var key = $"#{first.Number.ToString(CultureInfo.InvariantCulture)} {first.Title}";
        var unclear = linked.Where(l => l.Link != Link.Managed).ToImmutableArray();
        if (unclear is [var firstUnclear, ..])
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

        var issue = firstOurs.Issue;
        var issueNum = issue.Number.ToString(CultureInfo.InvariantCulture);
        foreach (var entry in waiting)
        {
            ops.Add(new AdoptIssue(taskId, key, $"Pending create {entry.OpId} reached GitHub as #{issueNum}.",
                entry.OpId, issue.Number));
        }
        if (issue.IsOpen && pendingReopens.TryGetValue(issue.Number, out var openReopens))
        {
            foreach (var entry in openReopens)
            {
                ops.Add(new AdoptIssue(taskId, key, $"Pending reopen {entry.OpId} reached GitHub on #{issueNum}.",
                    entry.OpId, issue.Number, OperationKind.Reopen));
            }
        }
        if (!issue.IsOpen || IsDismissed(issue)) return ops.ToImmutable();
        if (!scan.Run.Complete)
        {
            ops.Add(new ReportOnly(taskId, key, $"#{issueNum} is absent from an incomplete scan; it stays open.", new Some<long>(issue.Number)));
            return ops.ToImmutable();
        }
        if (!options.Resolve)
        {
            ops.Add(new ReportOnly(taskId, key, $"#{issueNum} is absent from a complete scan. Close it with `sync --apply --resolve` once the fix is verified.", new Some<long>(issue.Number)));
            return ops.ToImmutable();
        }
        var intact = firstOurs.Marker switch
        {
            Some<IssueMarker> m => m.Value.Section switch
            {
                Some<ManagedSection> s => s.Value.Intact,
                None => false,
            },
            None => false,
        };
        if (!intact)
        {
            ops.Add(new Conflict(taskId, key, $"#{issueNum} has a managed section a person edited or removed; resolve it by hand.", [issue.Number]));
            return ops.ToImmutable();
        }
        var body = issue.Body switch
        {
            Some<string> b => b.Value,
            None => "",
        };
        ops.Add(new ResolveIssue(taskId, key, $"#{issueNum} is absent from a complete scan.", issue.Number, body, Snapshot(issue)));
        return ops.ToImmutable();
    }
}
