using System.Globalization;
using System.Text;
using Ancplua.TaskEngine.Core.Model;
using Fprog;

namespace Ancplua.TaskEngine.State;

public static class StateFiles
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    /// <summary>Writes a temporary file next to the target, flushes it to disk, then renames it into place.</summary>
    public static void WriteAtomic(string path, string content)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(Utf8.GetBytes(content));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }
}

/// <summary>
/// Local state (docs/task-engine-spec.md, "Local state"). Scans and jobs live in the clone
/// (<c>.taskengine/state/</c>, ignored by Git). The journal and the writer lock live once per
/// repository in the user's state directory, so two clones on one machine share one lock and one
/// journal. <c>--state DIR</c> puts everything in DIR, which isolates a test or a demonstration.
/// </summary>
public sealed class StateStore(string directory, string writerDirectory)
{
    public const string DefaultRelativePath = ".taskengine/state";

    public string Directory { get; } = Path.GetFullPath(directory);

    public string WriterDirectory { get; } = Path.GetFullPath(writerDirectory);

    public string JournalPath => Path.Combine(WriterDirectory, "journal.jsonl");

    public string LockPath => Path.Combine(WriterDirectory, "writer.lock");

    public string JobsDirectory => Path.Combine(Directory, "jobs");

    private string ScansDirectory => Path.Combine(Directory, "scans");

    private string LatestPath => Path.Combine(Directory, "latest.json");

    /// <param name="repository">Needed for the journal and lock location; commands that never write may pass null.</param>
    /// <param name="variable">Reads XDG_STATE_HOME and HOME.</param>
    public static StateStore For(string repositoryRoot, string? overrideDirectory, RepositoryRef? repository, Func<string, string?> variable)
    {
        if (overrideDirectory is not null)
        {
            return new StateStore(overrideDirectory, overrideDirectory);
        }
        var scans = Path.Combine(repositoryRoot, DefaultRelativePath);
        if (repository is null)
        {
            return new StateStore(scans, scans);
        }
        var home = variable("HOME") is { Length: > 0 } h ? h : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var stateHome = variable("XDG_STATE_HOME") is { Length: > 0 } xdg ? xdg : Path.Combine(home, ".local", "state");
        return new StateStore(scans, Path.Combine(stateHome, "ancplua-task-engine", repository.Host, repository.Id.ToString(CultureInfo.InvariantCulture)));
    }

    public void SaveScan(ScanResult scan)
    {
        StateFiles.WriteAtomic(Path.Combine(ScansDirectory, $"{scan.Run.RunKey}.json"), EngineJson.Serialize(scan));
        StateFiles.WriteAtomic(LatestPath, EngineJson.Serialize(new LatestPointer(scan.Run.RunKey)));
    }

    public Result<ScanResult, string> LoadLatestScan()
    {
        if (!File.Exists(LatestPath))
        {
            return new Error<string>($"No scan in {Directory}. Run `task-engine scan --input FILE` first.");
        }
        return EngineJson.Deserialize<LatestPointer>(File.ReadAllText(LatestPath), LatestPath) switch
        {
            Error<string> error => new Error<string>(error.Reason),
            Ok<LatestPointer> pointer => LoadScanFile(Path.Combine(ScansDirectory, $"{pointer.Value.RunKey}.json"), pointer.Value.RunKey),
        };
    }

    private Result<ScanResult, string> LoadScanFile(string path, string runKey)
    {
        if (!File.Exists(path))
        {
            return new Error<string>($"{LatestPath} points at {runKey}, but {path} is missing.");
        }
        return EngineJson.DeserializeScanResult(File.ReadAllText(path), path) switch
        {
            Error<string> error => new Error<string>(error.Reason),
            Ok<ScanResult> ok when ok.Value.SchemaVersion != ScanResult.CurrentSchemaVersion =>
                new Error<string>($"{path}: stored scan version {ok.Value.SchemaVersion} is not supported; run the scan again."),
            Ok<ScanResult> ok => new Ok<ScanResult>(ok.Value),
        };
    }

    private sealed record LatestPointer(string RunKey);
}
