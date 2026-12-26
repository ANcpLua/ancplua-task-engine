using System.Text.Json;

namespace Ancplua.TaskEngine.GitHub;

/// <summary>An issue as GitHub reports it. Pull requests never get this far.</summary>
public sealed record RemoteIssue(
    long Number,
    string State,
    string? StateReason,
    string Title,
    string? Body,
    IReadOnlyList<string> Labels)
{
    public bool IsOpen => State == "open";
}

/// <summary>Reads GitHub's REST issue objects, from the API or from a recorded snapshot.</summary>
public static class IssueJson
{
    /// <summary>
    /// Accepts one array of issues or an array of pages (what <c>gh api --paginate --slurp</c> prints)
    /// and drops pull requests, which the REST issue list returns too. An issue that appears on two
    /// pages, because something changed while the pages were read, is kept once (the later copy).
    /// </summary>
    public static IReadOnlyList<RemoteIssue> ParseList(string json, string source)
    {
        using var document = Parse(json, source);
        var issues = new List<RemoteIssue>();
        Collect(document.RootElement, issues, source);
        return issues.GroupBy(i => i.Number).Select(g => g.Last()).OrderBy(i => i.Number).ToList();
    }

    public static RemoteIssue ParseOne(string json, string source)
    {
        using var document = Parse(json, source);
        return ToIssue(document.RootElement, source)
            ?? throw new EngineException($"{source}: expected an issue, got a pull request.");
    }

    private static void Collect(JsonElement element, List<RemoteIssue> issues, string source)
    {
        if (element.ValueKind != JsonValueKind.Array) throw new EngineException($"{source}: expected a JSON array of issues.");
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.Array)
            {
                Collect(item, issues, source);
            }
            else if (ToIssue(item, source) is { } issue)
            {
                issues.Add(issue);
            }
        }
    }

    private static RemoteIssue? ToIssue(JsonElement item, string source)
    {
        if (item.ValueKind != JsonValueKind.Object) throw new EngineException($"{source}: an issue entry is not an object.");
        if (item.TryGetProperty("pull_request", out _)) return null;
        if (!item.TryGetProperty("number", out var numberElement) || numberElement.ValueKind != JsonValueKind.Number || !numberElement.TryGetInt64(out var number))
        {
            throw new EngineException($"{source}: an issue entry is missing a numeric 'number'.");
        }
        if (!item.TryGetProperty("state", out var stateElement) || stateElement.ValueKind != JsonValueKind.String)
        {
            throw new EngineException($"{source}: issue #{number} is missing a string 'state'.");
        }
        var labels = item.TryGetProperty("labels", out var labelArray) && labelArray.ValueKind == JsonValueKind.Array
            ? labelArray.EnumerateArray()
                .Select(l => l.ValueKind == JsonValueKind.String
                    ? l.GetString()
                    : l.ValueKind == JsonValueKind.Object && l.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String
                        ? n.GetString()
                        : null)
                .OfType<string>()
                .ToList()
            : [];
        return new RemoteIssue(
            number,
            stateElement.GetString() ?? "open",
            item.TryGetProperty("state_reason", out var reason) && reason.ValueKind == JsonValueKind.String ? reason.GetString() : null,
            item.TryGetProperty("title", out var title) && title.ValueKind == JsonValueKind.String ? title.GetString() ?? "" : "",
            item.TryGetProperty("body", out var body) && body.ValueKind == JsonValueKind.String ? body.GetString() : null,
            labels);
    }

    private static JsonDocument Parse(string json, string source)
    {
        try
        {
            return JsonDocument.Parse(json);
        }
        catch (JsonException e)
        {
            throw new EngineException($"{source}: {e.Message}", e);
        }
    }
}
