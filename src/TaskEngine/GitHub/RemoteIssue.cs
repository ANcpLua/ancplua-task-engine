using System.Collections.Immutable;
using System.Globalization;
using Ancplua.TaskEngine.Core.Canonical;
using Fprog;

namespace Ancplua.TaskEngine.Core.GitHub;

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

    public static Result<ImmutableArray<RemoteIssue>, string> ParseList(CanonicalValue root, string source) =>
        Collect(root, source).Map(static issues =>
            issues.GroupBy(i => i.Number)
                .SelectMany(g => g.ToImmutableArray() is [.., var last] ? [last] : Array.Empty<RemoteIssue>())
                .OrderBy(i => i.Number)
                .ToImmutableArray());

    public static Result<RemoteIssue, string> ParseOne(CanonicalValue root, string source) =>
        ParseEntry(root, source)
            .Bind(opt => opt.OkOr($"{source}: expected an issue, got a pull request."));

    private static Result<ImmutableArray<RemoteIssue>, string> Collect(CanonicalValue value, string source) => value switch
    {
        CanonicalArray array => CollectItems(array.Items, source),
        CanonicalNull or CanonicalString or CanonicalInvalidString or CanonicalBool or CanonicalInt or CanonicalNumber or CanonicalObject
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
                    switch (CollectItems(nested.Items, source))
                    {
                        case Ok<ImmutableArray<RemoteIssue>> ok:
                            issues.AddRange(ok.Value);
                            break;
                        case Error<string> error:
                            return error;
                    }
                    break;
                case CanonicalNull or CanonicalString or CanonicalInvalidString or CanonicalBool or CanonicalInt or CanonicalNumber or CanonicalObject:
                    switch (ParseEntry(item, source))
                    {
                        case Error<string> error:
                            return error;
                        case Ok<Option<RemoteIssue>> ok:
                            switch (ok.Value)
                            {
                                case Some<RemoteIssue> issue:
                                    issues.Add(issue.Value);
                                    break;
                                case None:
                                    break;
                            }
                            break;
                    }
                    break;
            }
        }
        return new Ok<ImmutableArray<RemoteIssue>>(issues.ToImmutable());
    }

    private static Result<Option<RemoteIssue>, string> ParseEntry(CanonicalValue item, string source) => item switch
    {
        CanonicalObject obj => ParseObject(obj, source),
        CanonicalNull or CanonicalString or CanonicalInvalidString or CanonicalBool or CanonicalInt or CanonicalNumber or CanonicalArray
            => new Error<string>($"{source}: an issue entry is not an object."),
    };

    private static Result<Option<RemoteIssue>, string> ParseObject(CanonicalObject obj, string source)
    {
        if (obj.Prop("pull_request").IsSome)
        {
            return new Ok<Option<RemoteIssue>>(new None());
        }

        return obj.Prop("number")
            .Bind(static v => v.AsInt())
            .OkOr($"{source}: an issue entry is missing a numeric 'number'.")
            .Bind(num => ParseIssueFields(obj, num, source));
    }

    private static Result<Option<RemoteIssue>, string> ParseIssueFields(CanonicalObject obj, long number, string source) =>
        obj.ReadStr("state", source)
            .Bind(stateOpt => stateOpt.OkOr($"{source}: issue #{number.ToString(CultureInfo.InvariantCulture)} is missing a string 'state'."))
            .Bind(state => obj.ReadStr("state_reason", source)
                .Bind(reason => obj.ReadStr("title", source)
                    .Bind(title => obj.ReadStr("body", source)
                        .Bind(body => ParseLabels(obj.Arr("labels"), source)
                            .Map<Option<RemoteIssue>>(labels => new Some<RemoteIssue>(
                                new RemoteIssue(number, state, reason, title.Or(""), body, labels)))))));

    private static Result<ImmutableArray<string>, string> ParseLabels(ImmutableArray<CanonicalValue> items, string source)
    {
        var labels = ImmutableArray.CreateBuilder<string>();
        foreach (var item in items)
        {
            switch (item)
            {
                case CanonicalString s:
                    labels.Add(s.Value);
                    break;
                case CanonicalInvalidString:
                    return new Error<string>($"{source}: a label contains an unpaired UTF-16 surrogate.");
                case CanonicalObject o:
                    switch (o.ReadStr("name", source))
                    {
                        case Error<string> error:
                            return error;
                        case Ok<Option<string>> ok:
                            switch (ok.Value)
                            {
                                case Some<string> name:
                                    labels.Add(name.Value);
                                    break;
                                case None:
                                    break;
                            }
                            break;
                    }
                    break;
                case CanonicalNull or CanonicalBool or CanonicalInt or CanonicalNumber or CanonicalArray:
                    break;
            }
        }
        return new Ok<ImmutableArray<string>>(labels.ToImmutable());
    }
}
