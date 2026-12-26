using System.Collections.Immutable;
using System.Text.Json;
using Ancplua.TaskEngine.Core.GitHub;
using Fprog;

namespace Ancplua.TaskEngine.GitHub;

/// <summary>Reads GitHub's REST issue objects, from the API or from a recorded snapshot.</summary>
public static class IssueJson
{
    /// <summary>
    /// Accepts one array of issues or an array of pages (what <c>gh api --paginate --slurp</c> prints)
    /// and drops pull requests, which the REST issue list returns too. An issue that appears on two
    /// pages, because something changed while the pages were read, is kept once (the later copy).
    /// </summary>
    public static Result<ImmutableArray<RemoteIssue>, string> ParseList(string json, string source)
    {
        switch (ParseDocument(json, source))
        {
            case Error<string> error:
                return new Error<string>(error.Reason);
            case Ok<JsonDocument> okDoc:
                using (okDoc.Value)
                {
                    return Collect(okDoc.Value.RootElement, source) switch
                    {
                        Error<string> error => new Error<string>(error.Reason),
                        Ok<ImmutableArray<RemoteIssue>> ok => new Ok<ImmutableArray<RemoteIssue>>(
                            ok.Value.GroupBy(i => i.Number).Select(g => g.Last()).OrderBy(i => i.Number).ToImmutableArray()),
                    };
                }
        }
        return new Error<string>($"{source}: failed to parse issue list.");
    }

    public static Result<RemoteIssue, string> ParseOne(string json, string source)
    {
        switch (ParseDocument(json, source))
        {
            case Error<string> error:
                return new Error<string>(error.Reason);
            case Ok<JsonDocument> okDoc:
                using (okDoc.Value)
                {
                    return ToIssue(okDoc.Value.RootElement, source) switch
                    {
                        Error<string> error => new Error<string>(error.Reason),
                        Ok<Option<RemoteIssue>> ok => ok.Value switch
                        {
                            Some<RemoteIssue> issue => new Ok<RemoteIssue>(issue.Value),
                            None => new Error<string>($"{source}: expected an issue, got a pull request."),
                        },
                    };
                }
        }
        return new Error<string>($"{source}: failed to parse issue.");
    }

    private static Result<ImmutableArray<RemoteIssue>, string> Collect(JsonElement element, string source)
    {
        if (element.ValueKind != JsonValueKind.Array)
        {
            return new Error<string>($"{source}: expected a JSON array of issues.");
        }
        var issues = ImmutableArray.CreateBuilder<RemoteIssue>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Array)
            {
                switch (Collect(item, source))
                {
                    case Ok<ImmutableArray<RemoteIssue>> nested:
                        issues.AddRange(nested.Value);
                        break;
                    case Error<string> error:
                        return new Error<string>(error.Reason);
                }
            }
            else
            {
                switch (ToIssue(item, source))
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
            }
        }
        return new Ok<ImmutableArray<RemoteIssue>>(issues.ToImmutable());
    }

    private static Result<Option<RemoteIssue>, string> ToIssue(JsonElement item, string source)
    {
        if (item.ValueKind != JsonValueKind.Object) return new Error<string>($"{source}: an issue entry is not an object.");
        if (item.TryGetProperty("pull_request", out _)) return new Ok<Option<RemoteIssue>>(new None());
        if (!item.TryGetProperty("number", out var numberElement) || numberElement.ValueKind != JsonValueKind.Number || !numberElement.TryGetInt64(out var number))
        {
            return new Error<string>($"{source}: an issue entry is missing a numeric 'number'.");
        }
        if (!item.TryGetProperty("state", out var stateElement) || stateElement.ValueKind != JsonValueKind.String)
        {
            return new Error<string>($"{source}: issue #{number} is missing a string 'state'.");
        }
        var labels = item.TryGetProperty("labels", out var labelArray) && labelArray.ValueKind == JsonValueKind.Array
            ? labelArray.EnumerateArray()
                .Select(l => l.ValueKind == JsonValueKind.String
                    ? l.GetString()
                    : l.ValueKind == JsonValueKind.Object && l.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                        ? n.GetString()
                        : null)
                .OfType<string>()
                .ToImmutableArray()
            : [];
        Option<string> stateReason = item.TryGetProperty("state_reason", out var reason) && reason.ValueKind == JsonValueKind.String && reason.GetString() is { } reasonText
            ? new Some<string>(reasonText)
            : new None();
        Option<string> body = item.TryGetProperty("body", out var bodyEl) && bodyEl.ValueKind == JsonValueKind.String && bodyEl.GetString() is { } bodyText
            ? new Some<string>(bodyText)
            : new None();
        var title = item.TryGetProperty("title", out var titleEl) && titleEl.ValueKind == JsonValueKind.String ? titleEl.GetString() ?? "" : "";
        return new Ok<Option<RemoteIssue>>(new Some<RemoteIssue>(new RemoteIssue(
            number, stateElement.GetString() ?? "open", stateReason, title, body, labels)));
    }

    private static Result<JsonDocument, string> ParseDocument(string json, string source)
    {
        try
        {
            return new Ok<JsonDocument>(JsonDocument.Parse(json));
        }
        catch (JsonException e)
        {
            return new Error<string>($"{source}: {e.Message}");
        }
    }
}
