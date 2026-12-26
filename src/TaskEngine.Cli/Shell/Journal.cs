using System.Text;
using System.Text.Json;

namespace Ancplua.TaskEngine.State;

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
