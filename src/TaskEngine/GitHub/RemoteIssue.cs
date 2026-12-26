using System.Collections.Immutable;
using System.Globalization;
using Ancplua.TaskEngine.Core.Canonical;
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

    /// <summary>
    /// Accepts one array of issues or an array of pages (what <c>gh api --paginate --slurp</c> prints)
    /// and drops pull requests, which the REST issue list returns too. An issue that appears on two
    /// pages, because something changed while the pages were read, is kept once (the later copy).
    /// </summary>
    public static Result<ImmutableArray<RemoteIssue>, string> ParseList(CanonicalValue root, string source) =>
        Collect(root, source) switch
        {
            Error<string> error => new Error<string>(error.Reason),
            Ok<ImmutableArray<RemoteIssue>> ok => new Ok<ImmutableArray<RemoteIssue>>(
                ok.Value.GroupBy(i => i.Number)
                    .SelectMany(g => g.ToImmutableArray() is [.., var last] ? [last] : Array.Empty<RemoteIssue>())
                    .OrderBy(i => i.Number)
                    .ToImmutableArray()),
        };

    public static Result<RemoteIssue, string> ParseOne(CanonicalValue root, string source) =>
        ParseEntry(root, source) switch
        {
            Error<string> error => new Error<string>(error.Reason),
            Ok<Option<RemoteIssue>> ok => ok.Value switch
            {
                Some<RemoteIssue> issue => new Ok<RemoteIssue>(issue.Value),
                None => new Error<string>($"{source}: expected an issue, got a pull request."),
            },
        };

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
                            return new Error<string>(error.Reason);
                    }
                    break;
                case CanonicalNull or CanonicalString or CanonicalInvalidString or CanonicalBool or CanonicalInt or CanonicalNumber or CanonicalObject:
                    switch (ParseEntry(item, source))
                    {
                        case Error<string> error:
                            return new Error<string>(error.Reason);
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
        if (obj.Prop("pull_request").IsSome())
        {
            return new Ok<Option<RemoteIssue>>(new None());
        }

        var numberOpt = obj.Prop("number") switch
        {
            Some<CanonicalValue> v => v.Value.AsInt(),
            None => new None(),
        };

        return numberOpt switch
        {
            None => new Error<string>($"{source}: an issue entry is missing a numeric 'number'."),
            Some<long> num => ParseIssueFields(obj, num.Value, source),
        };
    }

    private static Result<Option<RemoteIssue>, string> ParseIssueFields(CanonicalObject obj, long number, string source) =>
        obj.ReadStr("state", source) switch
        {
            Error<string> error => new Error<string>(error.Reason),
            Ok<Option<string>> stateOpt => stateOpt.Value switch
            {
                None => new Error<string>($"{source}: issue #{number.ToString(CultureInfo.InvariantCulture)} is missing a string 'state'."),
                Some<string> state => obj.ReadStr("state_reason", source) switch
                {
                    Error<string> error => new Error<string>(error.Reason),
                    Ok<Option<string>> reason => obj.ReadStr("title", source) switch
                    {
                        Error<string> error => new Error<string>(error.Reason),
                        Ok<Option<string>> title => obj.ReadStr("body", source) switch
                        {
                            Error<string> error => new Error<string>(error.Reason),
                            Ok<Option<string>> body => ParseLabels(obj.Arr("labels"), source) switch
                            {
                                Error<string> error => new Error<string>(error.Reason),
                                Ok<ImmutableArray<string>> labels => new Ok<Option<RemoteIssue>>(new Some<RemoteIssue>(
                                    new RemoteIssue(number, state.Value, reason.Value, title.Value.Or(""), body.Value, labels.Value))),
                            },
                        },
                    },
                },
            },
        };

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
                            return new Error<string>(error.Reason);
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
