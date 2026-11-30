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
        try
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = new StreamWriter(stream);
            writer.Write($"pid {Environment.ProcessId} host {Environment.MachineName} since {time.GetUtcNow():O}\n");
        }
        catch (IOException) when (File.Exists(path))
        {
            var holder = File.ReadAllText(path).Trim();
            throw new EngineException(
                $"Another writer holds {path} ({holder}). Wait for it to finish. If that process is gone, remove the file by hand.");
        }
        return new WriterLock(path);
    }

    public void Dispose() => File.Delete(path);
}
