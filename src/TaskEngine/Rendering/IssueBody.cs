using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Fprog;

namespace Ancplua.TaskEngine.Core.Rendering;

public sealed record IssueMarker(string TaskId, string Tool, Option<ManagedSection> Section);

public sealed record ManagedSection(string Evidence, string ContentHash, string Content, bool Intact);

public static partial class IssueBody
{
    private const string EndMarker = "<!-- task-engine:managed:end -->";

    [GeneratedRegex(@"^<!-- task-engine:v1 task-id: (?<id>[0-9a-f]{64}) tool: (?<tool>[A-Za-z0-9._@/+-]+) -->$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex IdMarker();

    [GeneratedRegex(@"^<!-- task-engine:managed:begin evidence: (?<evidence>[0-9a-f]{64}) content: (?<content>[0-9a-f]{64}) -->$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex BeginMarker();

    [GeneratedRegex(@"^<!-- task-engine:managed:end -->$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex EndMarkerLine();

    [GeneratedRegex(@"^\| Task id \| `(?<id>[0-9a-f]{64})` \|$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex TaskIdRow();

    [GeneratedRegex("[^A-Za-z0-9._@/+-]", RegexOptions.CultureInvariant)]
    private static partial Regex ToolUnsafe();

    public static string ToolLabel(string toolName) => ToolUnsafe().Replace(toolName, "-");

    public static string Create(string taskId, string toolName, string evidence, string section) =>
        $"<!-- task-engine:v1 task-id: {taskId} tool: {ToolLabel(toolName)} -->\n{Section(evidence, section)}\n";

    public static Option<IssueMarker> Parse(Option<string> body) => body.Bind(Parse);

    public static Option<IssueMarker> Parse(string body)
    {
        if (string.IsNullOrEmpty(body)) return new None();
        var text = Normalize(body);
        var id = IdMarker().Match(text);
        if (!id.Success) return new None();

        var begin = BeginMarker().Match(text, id.Index + id.Length);
        if (!begin.Success) return new Some<IssueMarker>(new IssueMarker(id.Groups["id"].Value, id.Groups["tool"].Value, new None()));

        var contentStart = begin.Index + begin.Length + 1;
        var endMatch = EndMarkerLine().Match(text, begin.Index + begin.Length);
        if (endMatch.Success && contentStart >= 0 && contentStart <= endMatch.Index && endMatch.Index <= text.Length)
        {
            var content = text.Substring(contentStart, endMatch.Index - contentStart);
            var recordedHash = begin.Groups["content"].Value;
            var section = new ManagedSection(begin.Groups["evidence"].Value, recordedHash, content, ContentHash(content) == recordedHash);
            return new Some<IssueMarker>(new IssueMarker(id.Groups["id"].Value, id.Groups["tool"].Value, new Some<ManagedSection>(section)));
        }
        return new Some<IssueMarker>(new IssueMarker(id.Groups["id"].Value, id.Groups["tool"].Value, new None()));
    }

    public static ImmutableArray<string> MarkedTaskIds(Option<string> body) => MarkedTaskIds(body.Or(""));

    public static ImmutableArray<string> MarkedTaskIds(string body) => DistinctMatches(IdMarker(), body);

    public static ImmutableArray<string> MentionedTaskIds(Option<string> body) =>
        DistinctMatches(TaskIdRow(), body.Or(""));

    public static Option<string> ReplaceSection(string body, string evidence, string section)
    {
        var text = Normalize(body);
        var id = IdMarker().Match(text);
        if (!id.Success) return new None();
        var begin = BeginMarker().Match(text, id.Index + id.Length);
        if (!begin.Success) return new None();
        var afterBegin = begin.Index + begin.Length;
        var endMatch = EndMarkerLine().Match(text, afterBegin);
        var afterEnd = endMatch.Index + endMatch.Length;
        if (!endMatch.Success || afterBegin + 1 > endMatch.Index || begin.Index < 0 || begin.Index > text.Length || afterEnd < 0 || afterEnd > text.Length) return new None();
        return new Some<string>(text.Substring(0, begin.Index) + Section(evidence, section) + text.Substring(afterEnd));
    }

    public static string SectionHash(string section) => ContentHash(SectionContent(section));

    public static string ContentHash(string content) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(content))));

    public static string BodyHash(Option<string> body) => ContentHash(body.Or(""));

    private static ImmutableArray<string> DistinctMatches(Regex pattern, string body) =>
        string.IsNullOrEmpty(body)
            ? []
            : pattern.Matches(Normalize(body)).Select(m => m.Groups["id"].Value).Distinct(StringComparer.Ordinal).ToImmutableArray();

    private static string SectionContent(string section)
    {
        var content = Normalize(section);
        return content.EndsWith('\n') ? content : content + "\n";
    }

    private static string Section(string evidence, string section)
    {
        var content = SectionContent(section);
        return $"<!-- task-engine:managed:begin evidence: {evidence} content: {ContentHash(content)} -->\n{content}{EndMarker}";
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
}
