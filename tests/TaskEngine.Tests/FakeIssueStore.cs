using System.Collections.Immutable;
using Ancplua.TaskEngine.Core.GitHub;
using Ancplua.TaskEngine.GitHub;
using Fprog;

namespace Ancplua.TaskEngine.Tests;

/// <summary>What the fake does with the next write, to simulate GitHub and network failures.</summary>
internal enum Fault
{
    None,
    /// <summary>GitHub answers 4xx: nothing changes.</summary>
    Reject,
    /// <summary>The request never reaches GitHub, but the client only sees a timeout.</summary>
    TimeoutBeforeWrite,
    /// <summary>GitHub performs the write, then the response is lost.</summary>
    TimeoutAfterWrite,
}

/// <summary>An in-memory GitHub issue list with fault injection for writes.</summary>
internal sealed class FakeIssueStore : IIssueStore
{
    private readonly List<RemoteIssue> issues = [];

    public Queue<Fault> Faults { get; } = new();

    public int Creates { get; private set; }

    public int Updates { get; private set; }

    public IReadOnlyList<RemoteIssue> Issues => issues;

    /// <summary>What GitHub reports as the repository's id; the fixture configuration says 1.</summary>
    public long RepositoryId { get; set; } = 1;

    public Task<long> RepositoryIdAsync(CancellationToken cancellationToken) => Task.FromResult(RepositoryId);

    public void Add(RemoteIssue issue) => issues.Add(issue);

    /// <summary>A person's edit or a concurrent writer, between plan and apply.</summary>
    public void Edit(long number, Func<RemoteIssue, RemoteIssue> change)
    {
        var index = issues.FindIndex(i => i.Number == number);
        issues[index] = change(issues[index]);
    }

    public Task<ImmutableArray<RemoteIssue>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult<ImmutableArray<RemoteIssue>>([.. issues]);

    public Task<RemoteIssue> GetAsync(long number, CancellationToken cancellationToken) =>
        Task.FromResult(issues.Single(i => i.Number == number));

    public Task<RemoteIssue> CreateAsync(string title, string body, ImmutableArray<string> labels, CancellationToken cancellationToken)
    {
        var fault = NextFault();
        var issue = new RemoteIssue(
            issues.Count == 0 ? 1 : issues.Max(i => i.Number) + 1,
            "open",
            new None(),
            title,
            new Some<string>(body),
            labels);
        return Write(fault, () =>
        {
            Creates++;
            issues.Add(issue);
            return issue;
        });
    }

    public Task<RemoteIssue> UpdateAsync(long number, string body, string? state, string? stateReason, CancellationToken cancellationToken)
    {
        var fault = NextFault();
        return Write(fault, () =>
        {
            Updates++;
            var index = issues.FindIndex(i => i.Number == number);
            var current = issues[index];
            Option<string> nextReason = state == "open"
                ? new Some<string>("reopened")
                : stateReason is not null ? new Some<string>(stateReason) : current.StateReason;
            var updated = new RemoteIssue(
                current.Number,
                state ?? current.State,
                nextReason,
                current.Title,
                new Some<string>(body),
                current.Labels);
            issues[index] = updated;
            return updated;
        });
    }

    private Fault NextFault() => Faults.Count > 0 ? Faults.Dequeue() : Fault.None;

    private static Task<RemoteIssue> Write(Fault fault, Func<RemoteIssue> perform)
    {
        switch (fault)
        {
            case Fault.Reject:
                throw new RemoteRejectedException("HTTP 422: Validation Failed");
            case Fault.TimeoutBeforeWrite:
                throw new RemoteAmbiguousException("timed out");
            case Fault.TimeoutAfterWrite:
                perform();
                throw new RemoteAmbiguousException("timed out");
            default:
                return Task.FromResult(perform());
        }
    }
}
