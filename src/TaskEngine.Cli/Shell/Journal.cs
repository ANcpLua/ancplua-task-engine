using System.Collections.Immutable;
using System.Text;
using Ancplua.TaskEngine.Core.State;
using Fprog;

namespace Ancplua.TaskEngine.State;

/// <summary>
/// Append-only record of every remote write (docs/architecture.md, "Reconciliation"). Each line is
/// flushed to disk before the request it records is sent, so a crash can never hide a write.
/// </summary>
public sealed class Journal(string path, TimeProvider time)
{
    public string Path { get; } = path;

    public JournalEntry Append(string opId, string taskId, OperationKind kind, OperationState state, long? issueNumber = null, string? detail = null)
    {
        var entry = new JournalEntry(
            opId,
            taskId,
            kind,
            state,
            issueNumber.HasValue ? new Some<long>(issueNumber.Value) : new None(),
            detail is not null ? new Some<string>(detail) : new None(),
            time.GetUtcNow());
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
        using var stream = new FileStream(Path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);

        // A crash during an earlier append can leave a torn last line without its newline. Start on a
        // fresh line, or this entry would be glued to the torn one and lost with it.
        var prefix = "";
        if (stream.Length > 0)
        {
            stream.Seek(-1, SeekOrigin.End);
            if (stream.ReadByte() != '\n')
            {
                prefix = "\n";
            }
        }
        stream.Seek(0, SeekOrigin.End);
        stream.Write(Encoding.UTF8.GetBytes(prefix + EngineJson.SerializeLine(entry) + "\n"));
        stream.Flush(flushToDisk: true);
        return entry;
    }

    public ImmutableArray<JournalEntry> ReadAll()
    {
        if (!File.Exists(Path))
        {
            return [];
        }
        var entries = ImmutableArray.CreateBuilder<JournalEntry>();
        foreach (var line in File.ReadAllLines(Path))
        {
            if (line.Length == 0) continue;
            if (EngineJson.TryDeserializeLine<JournalEntry>(line) is Some<JournalEntry> entry)
            {
                entries.Add(entry.Value);
            }
            // Only a crash during an append leaves an unreadable line, and every append starts on a
            // fresh line. A torn "prepared" line means the request was never sent (the flush comes
            // first); a torn outcome line leaves the operation "prepared", which the next sync
            // reconciles. Either way the line carries nothing to act on.
        }
        return entries.ToImmutable();
    }

    /// <summary>The newest entry of each operation.</summary>
    public ImmutableArray<JournalEntry> Latest() => JournalView.Latest(ReadAll());

    /// <summary>Creates whose outcome is unknown: they block a new create for the same task.</summary>
    public ImmutableArray<JournalEntry> PendingCreates() => View().PendingCreates;

    public JournalView View() => JournalView.From(ReadAll());
}
