using System.Collections.Immutable;
using Fprog;

namespace Ancplua.TaskEngine.Core.GitHub;

/// <summary>An issue as GitHub reports it. Pull requests never get this far.</summary>
public sealed class RemoteIssue(
    long number,
    string state,
    Option<string> stateReason,
    string title,
    Option<string> body,
    ImmutableArray<string> labels)
{
    public long Number { get; } = number;
    public string State { get; } = state;
    public Option<string> StateReason { get; } = stateReason;
    public string Title { get; } = title;
    public Option<string> Body { get; } = body;
    public ImmutableArray<string> Labels { get; } = labels;

    public bool IsOpen => State == "open";
}
