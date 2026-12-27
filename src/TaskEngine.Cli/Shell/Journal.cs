using System.Collections.Immutable;
using System.Text;
using Ancplua.TaskEngine.Core.State;
using Ward;

namespace Ancplua.TaskEngine.State;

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
            switch (EngineJson.TryDeserializeLine<JournalEntry>(line))
            {
                case Some<JournalEntry> entry:
                    entries.Add(entry.Value);
                    break;
                case None:
                    break;
            }
        }
        return entries.ToImmutable();
    }

    public ImmutableArray<JournalEntry> Latest() => JournalView.Latest(ReadAll());

    public ImmutableArray<JournalEntry> PendingCreates() => View().PendingCreates;

    public JournalView View() => JournalView.From(ReadAll());
}
