using System.Collections.Immutable;
using System.Globalization;
using Ancplua.TaskEngine.Core.Canonical;
using Fprog;

namespace Ancplua.TaskEngine.Core.GitHub;

/// <summary>An issue as observed from GitHub's REST API or a recorded JSON snapshot.</summary>
public sealed class RemoteIssue(
    long number, string state, Option<string> stateReason, string title, Option<string> body, ImmutableArray<string> labels)
{
    public long Number { get; } = number;
    public string State { get; } = state;
    public Option<string> StateReason { get; } = stateReason;
    public string Title { get; } = title;
    public Option<string> Body { get; } = body;
    public ImmutableArray<string> Labels { get; } = labels;
    public bool IsOpen => string.Equals(State, "open", StringComparison.OrdinalIgnoreCase);

    public static Result<ImmutableArray<RemoteIssue>, string> ParseList(CanonicalValue root, string source) =>
        Collect(root, source) switch
        {
            Error<string> e => new Error<string>(e.Reason),
            Ok<ImmutableArray<RemoteIssue>> ok => new Ok<ImmutableArray<RemoteIssue>>(
                ok.Value.GroupBy(i => i.Number)
                    .SelectMany(g => g.ToImmutableArray() is [.., var last] ? [last] : Array.Empty<RemoteIssue>())
                    .OrderBy(i => i.Number)
                    .ToImmutableArray()),
        };

    public static Result<RemoteIssue, string> ParseOne(CanonicalValue root, string source) =>
        ParseEntry(root, source) switch
        {
            Error<string> e => new Error<string>(e.Reason),
            Ok<Option<RemoteIssue>> ok => ok.Value switch
            {
                Some<RemoteIssue> issue => new Ok<RemoteIssue>(issue.Value),
                None => new Error<string>($"{source}: expected an issue, got a pull request."),
            },
        };

    private static Result<ImmutableArray<RemoteIssue>, string> Collect(CanonicalValue value, string source) => value switch
    {
        CanonicalArray array => CollectItems(array.Items, source),
        CanonicalNull or CanonicalString or CanonicalBool or CanonicalInt or CanonicalNumber or CanonicalObject
            => new Error<string>($"{source}: expected a JSON array of issues."),
    };

    private static Result<ImmutableArray<RemoteIssue>, string> CollectItems(ImmutableArray<CanonicalValue> items, string source)
    {
        var issues = ImmutableArray.CreateBuilder<RemoteIssue>();
        foreach (var item in items)
        {
            switch (item)
            {
                case CanonicalArray nested:
                    switch (CollectItems(nested.Items, source)) { case Ok<ImmutableArray<RemoteIssue>> ok: issues.AddRange(ok.Value); break; case Error<string> e: return new Error<string>(e.Reason); }
                    break;
                case CanonicalNull or CanonicalString or CanonicalBool or CanonicalInt or CanonicalNumber or CanonicalObject:
                    switch (ParseEntry(item, source))
                    {
                        case Error<string> e: return new Error<string>(e.Reason);
                        case Ok<Option<RemoteIssue>> ok: switch (ok.Value) { case Some<RemoteIssue> i: issues.Add(i.Value); break; case None: break; } break;
                    }
                    break;
            }
        }
        return new Ok<ImmutableArray<RemoteIssue>>(issues.ToImmutable());
    }

    private static Result<Option<RemoteIssue>, string> ParseEntry(CanonicalValue item, string source) => item switch
    {
        CanonicalObject obj when obj.Prop("pull_request").IsSome() => new Ok<Option<RemoteIssue>>(new None()),
        CanonicalObject obj => (obj.Prop("number") switch { Some<CanonicalValue> v => v.Value.AsInt(), None => new None() }) switch
        {
            None => new Error<string>($"{source}: an issue entry is missing a numeric 'number'."),
            Some<long> num => obj.Str("state") switch
            {
                None => new Error<string>($"{source}: issue #{num.Value.ToString(CultureInfo.InvariantCulture)} is missing a string 'state'."),
                Some<string> state => new Ok<Option<RemoteIssue>>(new Some<RemoteIssue>(new RemoteIssue(
                    num.Value, state.Value, obj.Str("state_reason"), obj.Str("title").Or(""), obj.Str("body"),
                    obj.Arr("labels").Select(LabelName).SelectMany(n => n switch { Some<string> s => [s.Value], None => Array.Empty<string>() }).ToImmutableArray()))),
            },
        },
        CanonicalNull or CanonicalString or CanonicalBool or CanonicalInt or CanonicalNumber or CanonicalArray
            => new Error<string>($"{source}: an issue entry is not an object."),
    };

    private static Option<string> LabelName(CanonicalValue item) => item switch
    {
        CanonicalString s => new Some<string>(s.Value),
        CanonicalObject o => o.Str("name"),
        CanonicalNull or CanonicalBool or CanonicalInt or CanonicalNumber or CanonicalArray => new None(),
    };
}
