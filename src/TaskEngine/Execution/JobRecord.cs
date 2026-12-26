namespace Ancplua.TaskEngine.Execution;

public sealed record JobRecord(string JobId, string TaskId, string EvidenceHash, string Commit, string Worktree, string PromptFile, DateTimeOffset CreatedAt);
