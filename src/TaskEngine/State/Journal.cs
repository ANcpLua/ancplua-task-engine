using System.Collections.Immutable;
using Fprog;

namespace Ancplua.TaskEngine.Core.State;

public enum OperationKind
{
    Create,
    Update,
    Reopen,
    Resolve,
}

public enum OperationState
{
    Prepared,
    Confirmed,
    Failed,
    Ambiguous,
    Abandoned,
}

public sealed record JournalEntry(
    string OpId,
    string TaskId,
    OperationKind Kind,
    OperationState State,
    Option<long> IssueNumber,
    Option<string> Detail,
    DateTimeOffset At);

public sealed class JournalView(
    ImmutableArray<JournalEntry> pendingCreates,
    ImmutableHashSet<long> resolvedByEngine,
    ImmutableArray<JournalEntry> pendingReopens)
{
    public static readonly JournalView Empty = new([], [], []);

    public ImmutableArray<JournalEntry> PendingCreates { get; } = pendingCreates;
    public ImmutableHashSet<long> ResolvedByEngine { get; } = resolvedByEngine;
    public ImmutableArray<JournalEntry> PendingReopens { get; } = pendingReopens;

    public static ImmutableArray<JournalEntry> Latest(ImmutableArray<JournalEntry> entries)
    {
        var firstOrder = new List<string>();
        var byOp = new Dictionary<string, JournalEntry>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!byOp.ContainsKey(entry.OpId))
            {
                firstOrder.Add(entry.OpId);
            }
            byOp[entry.OpId] = entry;
        }

        var result = ImmutableArray.CreateBuilder<JournalEntry>(firstOrder.Count);
        foreach (var opId in firstOrder)
        {
            if (byOp.TryGetValue(opId, out var entry))
            {
                result.Add(entry);
            }
        }
        return result.ToImmutable();
    }

    private static ImmutableArray<JournalEntry> LatestByLastEntry(ImmutableArray<JournalEntry> entries)
    {
        var byOp = new Dictionary<string, (JournalEntry Entry, int Index)>(StringComparer.Ordinal);
        for (var i = 0; i < entries.Length; i++)
        {
            byOp[entries[i].OpId] = (entries[i], i);
        }

        return byOp.Values
            .OrderBy(static item => item.Index)
            .Select(static item => item.Entry)
            .ToImmutableArray();
    }

    public static JournalView From(ImmutableArray<JournalEntry> entries)
    {
        var latest = LatestByLastEntry(entries);
        var pending = latest.Where(IsPendingCreate).ToImmutableArray();
        var byIssue = EntriesWithIssueNumber(latest);
        return new JournalView(pending, ResolvedIssues(byIssue), OpenReopens(byIssue));
    }

    private static bool IsPendingCreate(JournalEntry entry) =>
        entry.Kind == OperationKind.Create
        && entry.State is OperationState.Prepared or OperationState.Ambiguous;

    private static bool IsResolutionDecision(JournalEntry entry) =>
        entry.State == OperationState.Confirmed
        && entry.Kind is OperationKind.Resolve or OperationKind.Reopen;

    private static bool IsPendingReopen(JournalEntry entry) =>
        entry.Kind == OperationKind.Reopen
        && entry.State is OperationState.Prepared or OperationState.Ambiguous;

    private static ImmutableArray<(long Number, JournalEntry Entry)> EntriesWithIssueNumber(ImmutableArray<JournalEntry> latest)
    {
        var result = ImmutableArray.CreateBuilder<(long Number, JournalEntry Entry)>();
        foreach (var entry in latest)
        {
            switch (entry.IssueNumber)
            {
                case Some<long> { Value: var number }:
                    result.Add((number, entry));
                    break;
                case None:
                    break;
            }
        }
        return result.ToImmutable();
    }

    private static ImmutableHashSet<long> ResolvedIssues(ImmutableArray<(long Number, JournalEntry Entry)> byIssue) =>
        byIssue.GroupBy(static item => item.Number)
            .Where(static group => LastConfirmedKind(group) == OperationKind.Resolve)
            .Select(static group => group.Key)
            .ToImmutableHashSet();

    private static OperationKind LastConfirmedKind(IEnumerable<(long Number, JournalEntry Entry)> entries)
    {
        var kind = OperationKind.Update;
        foreach (var (_, entry) in entries)
        {
            if (IsResolutionDecision(entry))
            {
                kind = entry.Kind;
            }
        }
        return kind;
    }

    private static ImmutableDictionary<long, int> LastConfirmedIndices(ImmutableArray<(long Number, JournalEntry Entry)> byIssue)
    {
        var lastConfirmed = ImmutableDictionary.CreateBuilder<long, int>();
        for (var i = 0; i < byIssue.Length; i++)
        {
            if (IsResolutionDecision(byIssue[i].Entry))
            {
                lastConfirmed[byIssue[i].Number] = i;
            }
        }
        return lastConfirmed.ToImmutable();
    }

    private static ImmutableArray<JournalEntry> OpenReopens(ImmutableArray<(long Number, JournalEntry Entry)> byIssue)
    {
        var lastConfirmed = LastConfirmedIndices(byIssue);
        return byIssue
            .Select(static (item, index) => (item.Number, item.Entry, Index: index))
            .Where(item => IsPendingReopen(item.Entry)
                && (!lastConfirmed.TryGetValue(item.Number, out var confirmedAt) || item.Index > confirmedAt))
            .GroupBy(static item => item.Number)
            .SelectMany(static group => group.Select(static item => item.Entry))
            .ToImmutableArray();
    }
}
