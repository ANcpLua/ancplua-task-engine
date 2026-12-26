using System.ComponentModel;
using System.Diagnostics;
using Ancplua.TaskEngine.Core.Canonical;
using Ancplua.TaskEngine.Core.Execution;
using Ancplua.TaskEngine.Core.Model;
using Ancplua.TaskEngine.Core.Rendering;
using Ancplua.TaskEngine.State;
using Fprog;

namespace Ancplua.TaskEngine.Execution;

/// <summary>
/// Prepares one execution of a task by Claude Code (docs/architecture.md, "Execution with Claude
/// Code"): a Git worktree at the pinned commit and the full prompt as a file. The job's identity
/// covers the task, its evidence and the commit, so the same job is refused a second time unless the
/// person asks for it again.
/// </summary>
public static class ClaudeCodeJob
{
    public static async Task<Result<JobRecord, string>> PrepareAsync(
        string repositoryRoot, StateStore state, ScanResult scan, TaskRecord task, string worktreeRoot, bool again,
        TimeProvider time, CancellationToken cancellationToken)
    {
        var jobIdResult = Identity.Job(task.TaskId, task.EvidenceHash, scan.Commit);
        if (jobIdResult is not Ok<string> okJobId)
        {
            return new Error<string>(jobIdResult is Error<string> err ? err.Reason : "Could not compute job id.");
        }
        var jobId = okJobId.Value;

        var jobDirectory = Path.Combine(state.JobsDirectory, jobId);
        var recordPath = Path.Combine(jobDirectory, "job.json");
        if (File.Exists(recordPath) && !again)
        {
            return EngineJson.Deserialize<JobRecord>(File.ReadAllText(recordPath), recordPath) switch
            {
                Ok<JobRecord> existing => new Error<string>(
                    $"Job {Identity.Short(jobId)} for this task, evidence and commit exists since {existing.Value.CreatedAt:u} (worktree {existing.Value.Worktree}). Pass --again to run it once more."),
                Error<string> error => new Error<string>(error.Reason),
            };
        }

        var suffix = File.Exists(recordPath) ? $"-{time.GetUtcNow():yyyyMMddHHmmss}-{Guid.CreateVersion7().ToString("N")[..6]}" : "";
        var worktree = Path.Combine(worktreeRoot, $"{task.ShortId}-{Identity.Short(jobId)}{suffix}");
        if (Directory.Exists(worktree))
        {
            return new Error<string>($"{worktree} exists already; remove it or pass a different --worktree-root.");
        }

        if (await GitAsync(repositoryRoot, cancellationToken, "cat-file", "-e", $"{scan.Commit}^{{commit}}") is Error<string> catError)
        {
            return new Error<string>(catError.Reason);
        }
        if (await GitAsync(repositoryRoot, cancellationToken, "worktree", "add", "--detach", worktree, scan.Commit) is Error<string> addError)
        {
            return new Error<string>(addError.Reason);
        }

        try
        {
            var promptFile = Path.Combine(jobDirectory, "prompt.md");
            StateFiles.WriteAtomic(promptFile, TaskRenderer.Prompt(scan, task));
            var record = new JobRecord(jobId, task.TaskId, task.EvidenceHash, scan.Commit, worktree, promptFile, time.GetUtcNow());
            if (suffix.Length > 0)
            {
                StateFiles.WriteAtomic(Path.Combine(jobDirectory, $"job{suffix}.json"), EngineJson.Serialize(record));
            }
            StateFiles.WriteAtomic(recordPath, EngineJson.Serialize(record));
            return new Ok<JobRecord>(record);
        }
        catch
        {
            await TryRemoveWorktreeAsync(repositoryRoot, worktree);
            throw;
        }
    }

    /// <summary>Starts an interactive Claude Code session in the worktree with the prompt as its first message.</summary>
    public static async Task<Result<int, string>> LaunchAsync(JobRecord job, CancellationToken cancellationToken, string claudePath = "claude")
    {
        var start = new ProcessStartInfo(claudePath) { WorkingDirectory = job.Worktree, UseShellExecute = false };
        start.ArgumentList.Add(await File.ReadAllTextAsync(job.PromptFile, cancellationToken));
        Process? started;
        try
        {
            started = Process.Start(start);
        }
        catch (Win32Exception e)
        {
            return new Error<string>($"Could not start {claudePath}: {e.Message}");
        }
        if (started is null) return new Error<string>($"Could not start {claudePath}.");
        using var process = started;
        await process.WaitForExitAsync(cancellationToken);
        return new Ok<int>(process.ExitCode);
    }

    private static async Task TryRemoveWorktreeAsync(string repositoryRoot, string worktree)
    {
        _ = await GitAsync(repositoryRoot, CancellationToken.None, "worktree", "remove", "--force", worktree);
    }

    private static async Task<Result<int, string>> GitAsync(string repositoryRoot, CancellationToken cancellationToken, params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        start.ArgumentList.Add("-C");
        start.ArgumentList.Add(repositoryRoot);
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        Process? started;
        try
        {
            started = Process.Start(start);
        }
        catch (Win32Exception e)
        {
            return new Error<string>($"Could not start git: {e.Message}");
        }
        if (started is null) return new Error<string>("Could not start git.");
        using var process = started;
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        _ = await stdout;
        var errorText = await stderr;
        return process.ExitCode == 0
            ? new Ok<int>(0)
            : new Error<string>($"git {string.Join(' ', arguments)} failed: {errorText.Trim()}");
    }
}
