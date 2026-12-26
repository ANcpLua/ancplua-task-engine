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
        var pending = ImmutableArray.CreateBuilder<JournalEntry>();
        var resolved = ImmutableHashSet.CreateBuilder<long>();
        var pendingReopens = new Dictionary<long, List<JournalEntry>>();
        var pendingReopenOrder = new List<long>();

        foreach (var entry in latest)
        {
            if (entry.Kind == OperationKind.Create && entry.State is OperationState.Prepared or OperationState.Ambiguous)
            {
                pending.Add(entry);
            }

            switch (entry.IssueNumber)
            {
                case Some<long> { Value: var number }:
                    if (entry.Kind == OperationKind.Resolve && entry.State == OperationState.Confirmed)
                    {
                        resolved.Add(number);
                        if (pendingReopens.Remove(number))
                        {
                            pendingReopenOrder.Remove(number);
                        }
                    }
                    else if (entry.Kind == OperationKind.Reopen && entry.State == OperationState.Confirmed)
                    {
                        resolved.Remove(number);
                        if (pendingReopens.Remove(number))
                        {
                            pendingReopenOrder.Remove(number);
                        }
                    }
                    else if (entry.Kind == OperationKind.Reopen && entry.State is OperationState.Prepared or OperationState.Ambiguous)
                    {
                        if (!pendingReopens.TryGetValue(number, out var list))
                        {
                            list = [];
                            pendingReopens[number] = list;
                            pendingReopenOrder.Add(number);
                        }
                        list.Add(entry);
                    }
                    break;
                case None:
                    break;
            }
        }

        var reopens = ImmutableArray.CreateBuilder<JournalEntry>();
        foreach (var number in pendingReopenOrder)
        {
            if (pendingReopens.TryGetValue(number, out var list))
            {
                reopens.AddRange(list);
            }
        }
        return new JournalView(pending.ToImmutable(), resolved.ToImmutable(), reopens.ToImmutable());
    }
}
