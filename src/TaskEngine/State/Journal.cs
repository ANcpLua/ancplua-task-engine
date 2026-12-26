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
    /// <summary>Recorded before the request is sent. Without a later entry, the outcome is unknown.</summary>
    Prepared,
    Confirmed,
    /// <summary>GitHub rejected the request; nothing changed remotely.</summary>
    Failed,
    /// <summary>Timeout, lost connection or server error: the request may or may not have taken effect.</summary>
    Ambiguous,
    /// <summary>A person decided not to retry an ambiguous create.</summary>
    Abandoned,
}

/// <summary>One line of <c>journal.jsonl</c>. The newest line for an <see cref="OpId"/> is its state.</summary>
public sealed record JournalEntry(
    string OpId,
    string TaskId,
    OperationKind Kind,
    OperationState State,
    Option<long> IssueNumber,
    Option<string> Detail,
    DateTimeOffset At);

/// <summary>What the reconciler needs from the journal.</summary>
/// <param name="pendingCreates">Creates with an unknown outcome; each blocks a new create for its task.</param>
/// <param name="resolvedByEngine">Issues whose last confirmed state change by the engine closed them; only these may be reopened.</param>
/// <param name="pendingReopens">Reopens with an unknown outcome; reconciled against live GitHub state on the next sync.</param>
public sealed class JournalView(
    ImmutableArray<JournalEntry> pendingCreates,
    ImmutableHashSet<long> resolvedByEngine,
    ImmutableArray<JournalEntry> pendingReopens)
{
    public static readonly JournalView Empty = new([], [], []);

    public ImmutableArray<JournalEntry> PendingCreates { get; } = pendingCreates;
    public ImmutableHashSet<long> ResolvedByEngine { get; } = resolvedByEngine;
    public ImmutableArray<JournalEntry> PendingReopens { get; } = pendingReopens;

    /// <summary>The newest entry of each operation, in the order each operation first appeared.</summary>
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

    public static JournalView From(ImmutableArray<JournalEntry> entries)
    {
        var latest = Latest(entries);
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
