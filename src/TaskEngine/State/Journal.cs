using System.Text.Json.Serialization;

namespace Ancplua.TaskEngine.State;

[JsonConverter(typeof(StrictStringEnumConverter<OperationKind>))]
public enum OperationKind
{
    [JsonStringEnumMemberName("create")] Create,
    [JsonStringEnumMemberName("update")] Update,
    [JsonStringEnumMemberName("reopen")] Reopen,
    [JsonStringEnumMemberName("resolve")] Resolve,
}

[JsonConverter(typeof(StrictStringEnumConverter<OperationState>))]
public enum OperationState
{
    /// <summary>Recorded before the request is sent. Without a later entry, the outcome is unknown.</summary>
    [JsonStringEnumMemberName("prepared")] Prepared,
    [JsonStringEnumMemberName("confirmed")] Confirmed,
    /// <summary>GitHub rejected the request; nothing changed remotely.</summary>
    [JsonStringEnumMemberName("failed")] Failed,
    /// <summary>Timeout, lost connection or server error: the request may or may not have taken effect.</summary>
    [JsonStringEnumMemberName("ambiguous")] Ambiguous,
    /// <summary>A person decided not to retry an ambiguous create.</summary>
    [JsonStringEnumMemberName("abandoned")] Abandoned,
}

/// <summary>One line of <c>journal.jsonl</c>. The newest line for an <see cref="OpId"/> is its state.</summary>
public sealed record JournalEntry(
    string OpId,
    string TaskId,
    OperationKind Kind,
    OperationState State,
    long? IssueNumber,
    string? Detail,
    DateTimeOffset At);

/// <summary>What the reconciler needs from the journal.</summary>
/// <param name="PendingCreates">Creates with an unknown outcome; each blocks a new create for its task.</param>
/// <param name="ResolvedByEngine">Issues whose last confirmed state change by the engine closed them; only these may be reopened.</param>
/// <param name="PendingReopens">Reopens with an unknown outcome; reconciled against live GitHub state on the next sync.</param>
public sealed record JournalView(
    IReadOnlyList<JournalEntry> PendingCreates,
    IReadOnlySet<long> ResolvedByEngine,
    IReadOnlyList<JournalEntry> PendingReopens)
{
    public JournalView(IReadOnlyList<JournalEntry> pendingCreates, IReadOnlySet<long> resolvedByEngine)
        : this(pendingCreates, resolvedByEngine, [])
    {
    }

    public static readonly JournalView Empty = new([], new HashSet<long>(), []);

    public static JournalView From(IReadOnlyList<JournalEntry> entries)
    {
        var latest = entries
            .Select((entry, index) => (Entry: entry, Index: index))
            .GroupBy(x => x.Entry.OpId, StringComparer.Ordinal)
            .Select(g => g.Last())
            .OrderBy(x => x.Index)
            .Select(x => x.Entry)
            .ToList();
        var pending = latest.Where(e => e.Kind == OperationKind.Create && e.State is OperationState.Prepared or OperationState.Ambiguous).ToList();
        var resolved = new HashSet<long>();
        var pendingReopens = new Dictionary<long, List<JournalEntry>>();
        foreach (var entry in latest.Where(e => e.IssueNumber is not null))
        {
            var number = entry.IssueNumber!.Value;
            if (entry.Kind == OperationKind.Resolve && entry.State == OperationState.Confirmed)
            {
                resolved.Add(number);
                pendingReopens.Remove(number);
            }
            else if (entry.Kind == OperationKind.Reopen && entry.State == OperationState.Confirmed)
            {
                resolved.Remove(number);
                pendingReopens.Remove(number);
            }
            else if (entry.Kind == OperationKind.Reopen && entry.State is OperationState.Prepared or OperationState.Ambiguous)
            {
                if (!pendingReopens.TryGetValue(number, out var list)) pendingReopens[number] = list = [];
                list.Add(entry);
            }
        }
        return new JournalView(pending, resolved, pendingReopens.Values.SelectMany(list => list).ToList());
    }
}
