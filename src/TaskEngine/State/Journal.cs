using System.Text;
using System.Text.Json;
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

/// <summary>
/// Append-only record of every remote write (docs/architecture.md, "Reconciliation"). Each line is
/// flushed to disk before the request it records is sent, so a crash can never hide a write.
/// </summary>
public sealed class Journal(string path, TimeProvider time)
{
    private static readonly JsonSerializerOptions LineOptions = new(EngineJson.Options) { WriteIndented = false };

    public string Path { get; } = path;

    public JournalEntry Append(string opId, string taskId, OperationKind kind, OperationState state, long? issueNumber = null, string? detail = null)
    {
        var entry = new JournalEntry(opId, taskId, kind, state, issueNumber, detail, time.GetUtcNow());
        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
        using var stream = new FileStream(Path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
        // A crash during an earlier append can leave a torn last line without its newline. Start on a
        // fresh line, or this entry would be glued to the torn one and lost with it.
        var prefix = "";
        if (stream.Length > 0)
        {
            stream.Seek(-1, SeekOrigin.End);
            if (stream.ReadByte() != '\n') prefix = "\n";
        }
        stream.Seek(0, SeekOrigin.End);
        var line = prefix + JsonSerializer.Serialize(entry, LineOptions) + "\n";
        stream.Write(Encoding.UTF8.GetBytes(line));
        stream.Flush(flushToDisk: true);
        return entry;
    }

    public IReadOnlyList<JournalEntry> ReadAll()
    {
        if (!File.Exists(Path)) return [];
        var entries = new List<JournalEntry>();
        foreach (var line in File.ReadAllLines(Path))
        {
            if (line.Length == 0) continue;
            try
            {
                if (JsonSerializer.Deserialize<JournalEntry>(line, LineOptions) is { } entry) entries.Add(entry);
            }
            catch (JsonException)
            {
                // Only a crash during an append leaves an unreadable line, and every append starts on a
                // fresh line. A torn "prepared" line means the request was never sent (the flush comes
                // first); a torn outcome line leaves the operation "prepared", which the next sync
                // reconciles. Either way the line carries nothing to act on.
            }
        }
        return entries;
    }

    /// <summary>The newest entry of each operation.</summary>
    public IReadOnlyList<JournalEntry> Latest() =>
        ReadAll().GroupBy(e => e.OpId, StringComparer.Ordinal).Select(g => g.Last()).ToList();

    /// <summary>Creates whose outcome is unknown: they block a new create for the same task.</summary>
    public IReadOnlyList<JournalEntry> PendingCreates() => View().PendingCreates;

    public JournalView View() => JournalView.From(ReadAll());
}

/// <summary>What the reconciler needs from the journal.</summary>
/// <param name="PendingCreates">Creates with an unknown outcome; each blocks a new create for its task.</param>
/// <param name="ResolvedByEngine">Issues whose last confirmed state change by the engine closed them; only these may be reopened.</param>
public sealed record JournalView(IReadOnlyList<JournalEntry> PendingCreates, IReadOnlySet<long> ResolvedByEngine)
{
    public static readonly JournalView Empty = new([], new HashSet<long>());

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
        foreach (var entry in latest.Where(e => e.IssueNumber is not null))
        {
            if (entry.Kind == OperationKind.Resolve && entry.State == OperationState.Confirmed)
            {
                resolved.Add(entry.IssueNumber!.Value);
            }
            else if (entry.Kind == OperationKind.Reopen
                && entry.State is OperationState.Prepared or OperationState.Ambiguous or OperationState.Confirmed)
            {
                // Fail-safe: an ambiguous or prepared reopen may have succeeded remotely, so if a person
                // later closes the issue, the engine must not treat it as still engine-resolved.
                resolved.Remove(entry.IssueNumber!.Value);
            }
        }
        return new JournalView(pending, resolved);
    }
}
