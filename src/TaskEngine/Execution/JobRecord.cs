namespace Ancplua.TaskEngine.Core.Execution;

public sealed record JobRecord(
    string JobId,
    string TaskId,
    string EvidenceHash,
    string Commit,
    string Worktree,
    string PromptFile,
    DateTimeOffset CreatedAt);
