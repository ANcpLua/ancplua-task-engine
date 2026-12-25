using System.ComponentModel;
using System.Diagnostics;
using Ancplua.TaskEngine.Canonical;
using Ancplua.TaskEngine.Model;
using Ancplua.TaskEngine.Rendering;
using Ancplua.TaskEngine.State;

namespace Ancplua.TaskEngine.Execution;

public sealed record JobRecord(string JobId, string TaskId, string EvidenceHash, string Commit, string Worktree, string PromptFile, DateTimeOffset CreatedAt);

/// <summary>
/// Prepares one execution of a task by Claude Code (docs/architecture.md, "Execution with Claude
/// Code"): a Git worktree at the pinned commit and the full prompt as a file. The job's identity
/// covers the task, its evidence and the commit, so the same job is refused a second time unless the
/// person asks for it again.
/// </summary>
public static class ClaudeCodeJob
{
    public static JobRecord Prepare(
        string repositoryRoot, StateStore state, ScanResult scan, TaskRecord task, string worktreeRoot, bool again, TimeProvider time)
    {
        var jobId = Identity.Job(task.TaskId, task.EvidenceHash, scan.Commit);
        var jobDirectory = Path.Combine(state.JobsDirectory, jobId);
        var recordPath = Path.Combine(jobDirectory, "job.json");
        if (File.Exists(recordPath) && !again)
        {
            var existing = EngineJson.Deserialize<JobRecord>(File.ReadAllText(recordPath), recordPath);
            throw new EngineException(
                $"Job {Identity.Short(jobId)} for this task, evidence and commit exists since {existing.CreatedAt:u} (worktree {existing.Worktree}). Pass --again to run it once more.");
        }

        var suffix = File.Exists(recordPath) ? $"-{time.GetUtcNow():yyyyMMddHHmmss}-{Guid.CreateVersion7().ToString("N")[..6]}" : "";
        var worktree = Path.Combine(worktreeRoot, $"{task.ShortId}-{Identity.Short(jobId)}{suffix}");
        if (Directory.Exists(worktree)) throw new EngineException($"{worktree} exists already; remove it or pass a different --worktree-root.");

        Git(repositoryRoot, "cat-file", "-e", $"{scan.Commit}^{{commit}}");
        Git(repositoryRoot, "worktree", "add", "--detach", worktree, scan.Commit);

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
            return record;
        }
        catch
        {
            TryRemoveWorktree(repositoryRoot, worktree);
            throw;
        }
    }

    /// <summary>Starts an interactive Claude Code session in the worktree with the prompt as its first message.</summary>
    public static int Launch(JobRecord job, string claudePath = "claude")
    {
        var start = new ProcessStartInfo(claudePath) { WorkingDirectory = job.Worktree, UseShellExecute = false };
        start.ArgumentList.Add(File.ReadAllText(job.PromptFile));
        Process? started;
        try
        {
            started = Process.Start(start);
        }
        catch (Win32Exception e)
        {
            throw new EngineException($"Could not start {claudePath}: {e.Message}", e);
        }
        using var process = started ?? throw new EngineException($"Could not start {claudePath}.");
        process.WaitForExit();
        return process.ExitCode;
    }

    private static void TryRemoveWorktree(string repositoryRoot, string worktree)
    {
        try
        {
            Git(repositoryRoot, "worktree", "remove", "--force", worktree);
        }
        catch (EngineException)
        {
            // Best-effort cleanup of an orphaned worktree when a subsequent write fails; original exception propagates.
        }
    }

    private static void Git(string repositoryRoot, params string[] arguments)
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
            throw new EngineException($"Could not start git: {e.Message}", e);
        }
        using var process = started ?? throw new EngineException("Could not start git.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        _ = stdout.Result;
        if (process.ExitCode != 0) throw new EngineException($"git {string.Join(' ', arguments)} failed: {stderr.Trim()}");
    }
}
