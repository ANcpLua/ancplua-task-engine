namespace Ancplua.TaskEngine.State;

/// <summary>
/// One writer per state directory: the lock file is created exclusively and removed on dispose. A lock
/// left by a crashed process stays until a person removes it, because guessing that its owner is gone
/// could let two writers publish at once.
/// </summary>
public sealed class WriterLock : IDisposable
{
    private readonly string path;

    private WriterLock(string path) => this.path = path;

    public static WriterLock Acquire(string path, TimeProvider time)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        }
        catch (IOException) when (File.Exists(path))
        {
            string holder;
            try
            {
                holder = File.ReadAllText(path).Trim();
            }
            catch (IOException)
            {
                holder = "";
            }
            var detail = holder.Length > 0 ? $" ({holder})" : "";
            throw new EngineException(
                $"Another writer holds {path}{detail}. Wait for it to finish. If that process is gone, remove the file by hand.");
        }

        try
        {
            using (stream)
            using (var writer = new StreamWriter(stream))
            {
                writer.Write($"pid {Environment.ProcessId} host {Environment.MachineName} since {time.GetUtcNow():O}\n");
            }
        }
        catch
        {
            if (File.Exists(path)) File.Delete(path);
            throw;
        }
        return new WriterLock(path);
    }

    public void Dispose() => File.Delete(path);
}
