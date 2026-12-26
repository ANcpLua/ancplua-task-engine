using System.Collections.Immutable;
using Ancplua.TaskEngine.Core.Canonical;
using Ancplua.TaskEngine.Core.GitHub;
using Fprog;

namespace Ancplua.TaskEngine.GitHub;

/// <summary>GitHub refused the request; nothing changed remotely.</summary>
public sealed class RemoteRejectedException(string message) : EngineException(message);

/// <summary>The request may or may not have taken effect: timeout, lost connection or server error.</summary>
public sealed class RemoteAmbiguousException(string message) : EngineException(message);

/// <summary>Reads GitHub's REST issue objects, from the API or from a recorded snapshot.</summary>
public static class IssueJson
{
    /// <summary>
    /// Accepts one array of issues or an array of pages (what <c>gh api --paginate --slurp</c> prints)
    /// and drops pull requests, which the REST issue list returns too. An issue that appears on two
    /// pages, because something changed while the pages were read, is kept once (the later copy).
    /// </summary>
    public static Result<ImmutableArray<RemoteIssue>, string> ParseList(string json, string source) =>
        EngineJson.ParseTree(json, source) switch
        {
            Ok<CanonicalValue> ok => RemoteIssue.ParseList(ok.Value, source),
            Error<string> error => new Error<string>(error.Reason),
        };

    public static Result<RemoteIssue, string> ParseOne(string json, string source) =>
        EngineJson.ParseTree(json, source) switch
        {
            Ok<CanonicalValue> ok => RemoteIssue.ParseOne(ok.Value, source),
            Error<string> error => new Error<string>(error.Reason),
        };
}

/// <summary>Issue access for reconciliation and publishing. Writes are only called by <c>sync --apply</c>.</summary>
public interface IIssueStore
{
    /// <summary>Every open and closed issue, all pages, pull requests excluded.</summary>
    Task<ImmutableArray<RemoteIssue>> ListAsync(CancellationToken cancellationToken);

    /// <summary>The numeric id of the repository the store writes to; checked against the configuration before any write.</summary>
    Task<long> RepositoryIdAsync(CancellationToken cancellationToken);

    Task<RemoteIssue> GetAsync(long number, CancellationToken cancellationToken);

    Task<RemoteIssue> CreateAsync(string title, string body, ImmutableArray<string> labels, CancellationToken cancellationToken);

    /// <summary>Changes the body and, when given, the state (<c>open</c> or <c>closed</c>) and state reason.</summary>
    Task<RemoteIssue> UpdateAsync(long number, string body, string? state, string? stateReason, CancellationToken cancellationToken);
}

/// <summary>A recorded issue list, for offline plans and demonstrations. It cannot write.</summary>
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
