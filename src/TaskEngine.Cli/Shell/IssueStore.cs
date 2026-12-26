using System.Collections.Immutable;
using Ancplua.TaskEngine.Core.Canonical;
using Ancplua.TaskEngine.Core.GitHub;
using Fprog;

namespace Ancplua.TaskEngine.GitHub;

public sealed class RemoteRejectedException(string message) : EngineException(message);

public sealed class RemoteAmbiguousException(string message) : EngineException(message);

public static class IssueJson
{
    public static Result<ImmutableArray<RemoteIssue>, string> ParseList(string json, string source) =>
        EngineJson.ParseTree(json, source).Bind(tree => RemoteIssue.ParseList(tree, source));

    public static Result<RemoteIssue, string> ParseOne(string json, string source) =>
        EngineJson.ParseTree(json, source).Bind(tree => RemoteIssue.ParseOne(tree, source));
}

public interface IIssueStore
{
    Task<ImmutableArray<RemoteIssue>> ListAsync(CancellationToken cancellationToken);

    Task<long> RepositoryIdAsync(CancellationToken cancellationToken);

    Task<RemoteIssue> GetAsync(long number, CancellationToken cancellationToken);

    Task<RemoteIssue> CreateAsync(string title, string body, ImmutableArray<string> labels, CancellationToken cancellationToken);

    Task<RemoteIssue> UpdateAsync(long number, string body, string? state, string? stateReason, CancellationToken cancellationToken);
}

public sealed class SnapshotIssueStore : IIssueStore
{
    private readonly string path;
    private readonly ImmutableArray<RemoteIssue> issues;

    public SnapshotIssueStore(string path)
    {
        this.path = path;
        issues = IssueJson.ParseList(File.ReadAllText(path), path) switch
        {
            Ok<ImmutableArray<RemoteIssue>> ok => ok.Value,
            Error<string> error => throw new EngineException(error.Reason),
        };
    }

    public Task<ImmutableArray<RemoteIssue>> ListAsync(CancellationToken cancellationToken) => Task.FromResult(issues);

    public Task<RemoteIssue> GetAsync(long number, CancellationToken cancellationToken) =>
        Task.FromResult(issues.FirstOrDefault(i => i.Number == number) ?? throw new EngineException($"Issue {number} is not in {path}."));

    public Task<long> RepositoryIdAsync(CancellationToken cancellationToken) =>
        throw new EngineException("A recorded snapshot names no repository; apply against GitHub.");

    public Task<RemoteIssue> CreateAsync(string title, string body, ImmutableArray<string> labels, CancellationToken cancellationToken) =>
        throw new EngineException("A recorded snapshot cannot be written to; apply against GitHub.");

    public Task<RemoteIssue> UpdateAsync(long number, string body, string? state, string? stateReason, CancellationToken cancellationToken) =>
        throw new EngineException("A recorded snapshot cannot be written to; apply against GitHub.");
}
