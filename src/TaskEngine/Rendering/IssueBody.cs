using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Ancplua.TaskEngine.Core.Import;
using Fprog;

namespace Ancplua.TaskEngine.Core.Rendering;

/// <summary>What the engine finds in an issue body it manages.</summary>
public sealed record IssueMarker(string TaskId, string Tool, Option<ManagedSection> Section);

/// <summary>The generated section between the begin and end markers.</summary>
/// <param name="Intact">False when the text no longer matches the hash the engine wrote, i.e. a person edited it.</param>
public sealed record ManagedSection(string Evidence, string ContentHash, string Content, bool Intact);

/// <summary>
/// The machine markers and the managed section of an engine issue (docs/architecture.md,
/// "Reconciliation"). Everything outside the section belongs to people and is kept as it is.
/// </summary>
public static class IssueBody
{
    private const string IdPrefix = "<!-- task-engine:v1 task-id: ";
    private const string IdToolSeparator = " tool: ";
    private const string CommentSuffix = " -->";
    private const string BeginPrefix = "<!-- task-engine:managed:begin evidence: ";
    private const string BeginContentSeparator = " content: ";
    private const string EndMarker = "<!-- task-engine:managed:end -->";
    private const string TaskIdRowPrefix = "| Task id | `";
    private const string TaskIdRowSuffix = "` |";

    private sealed record LineSlice(int Start, int End, string Line);

    private sealed record ParsedIdLine(string TaskId, string Tool, int End);

    private sealed record ParsedBeginLine(string Evidence, string ContentHash, int Start, int End);

    public static string ToolLabel(string toolName)
    {
        var builder = new StringBuilder(toolName.Length);
        foreach (var c in toolName)
        {
            builder.Append(IsToolChar(c) ? c : '-');
        }
        return builder.ToString();
    }

    public static string Create(string taskId, string toolName, string evidence, string section) =>
        $"<!-- task-engine:v1 task-id: {taskId} tool: {ToolLabel(toolName)} -->\n{Section(evidence, section)}\n";

    /// <summary>The first marker and its section. <see cref="MarkedTaskIds(Option{string})"/> tells whether there are more.</summary>
    public static Option<IssueMarker> Parse(Option<string> body) => body switch
    {
        None => new None(),
        Some<string> some => Parse(some.Value),
    };

    /// <summary>The first marker and its section. <see cref="MarkedTaskIds(string)"/> tells whether there are more.</summary>
    public static Option<IssueMarker> Parse(string body)
    {
        if (string.IsNullOrEmpty(body)) return new None();
        var text = Normalize(body);
        var lines = SplitLines(text);

        return FindFirstIdMarker(lines) switch
        {
            None => new None(),
            Some<ParsedIdLine> id => ParseSection(text, lines, id.Value),
        };
    }

    private static Option<IssueMarker> ParseSection(string text, ImmutableArray<LineSlice> lines, ParsedIdLine id) =>
        FindFirstBeginMarkerAfter(lines, id.End) switch
        {
            None => new Some<IssueMarker>(new IssueMarker(id.TaskId, id.Tool, new None())),
            Some<ParsedBeginLine> begin => ExtractManagedSection(text, lines, id, begin.Value),
        };

    private static Option<IssueMarker> ExtractManagedSection(
        string text, ImmutableArray<LineSlice> lines, ParsedIdLine id, ParsedBeginLine begin)
    {
        var contentStart = begin.End + 1;
        return FindFirstEndMarkerAfter(lines, begin.End) switch
        {
            Some<LineSlice> endLine when contentStart >= 0 && contentStart <= endLine.Value.Start && endLine.Value.Start <= text.Length =>
                BuildMarker(id, begin, text.Substring(contentStart, endLine.Value.Start - contentStart)),
            Some<LineSlice> or None => new Some<IssueMarker>(new IssueMarker(id.TaskId, id.Tool, new None())),
        };
    }

    private static Option<IssueMarker> BuildMarker(ParsedIdLine id, ParsedBeginLine begin, string content)
    {
        var section = new ManagedSection(begin.Evidence, begin.ContentHash, content, ContentHash(content) == begin.ContentHash);
        return new Some<IssueMarker>(new IssueMarker(id.TaskId, id.Tool, new Some<ManagedSection>(section)));
    }

    /// <summary>Every distinct task id in a marker line of the body.</summary>
    public static ImmutableArray<string> MarkedTaskIds(Option<string> body) => body switch
    {
        None => [],
        Some<string> some => MarkedTaskIds(some.Value),
    };

    /// <summary>Every distinct task id in a marker line of the body.</summary>
    public static ImmutableArray<string> MarkedTaskIds(string body)
    {
        if (string.IsNullOrEmpty(body)) return [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = ImmutableArray.CreateBuilder<string>();
        foreach (var slice in SplitLines(Normalize(body)))
        {
            switch (TryParseIdMarker(slice))
            {
                case Some<ParsedIdLine> parsed when seen.Add(parsed.Value.TaskId):
                    result.Add(parsed.Value.TaskId);
                    break;
                case Some<ParsedIdLine> or None:
                    break;
            }
        }
        return result.ToImmutable();
    }

    /// <summary>Every distinct task id named in a "Task id" row, with or without a marker line.</summary>
    public static ImmutableArray<string> MentionedTaskIds(Option<string> body) => body switch
    {
        None => [],
        Some<string> some => MentionedTaskIds(some.Value),
    };

    /// <summary>Every distinct task id named in a "Task id" row, with or without a marker line.</summary>
    public static ImmutableArray<string> MentionedTaskIds(string body)
    {
        if (string.IsNullOrEmpty(body)) return [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = ImmutableArray.CreateBuilder<string>();
        foreach (var slice in SplitLines(Normalize(body)))
        {
            switch (TryParseTaskIdRow(slice.Line))
            {
                case Some<string> id when seen.Add(id.Value):
                    result.Add(id.Value);
                    break;
                case Some<string> or None:
                    break;
            }
        }
        return result.ToImmutable();
    }

    /// <summary>The body with only the managed section replaced; None when the body has no section.</summary>
    public static Option<string> ReplaceSection(string body, string evidence, string section)
    {
        var text = Normalize(body);
        var lines = SplitLines(text);

        return FindFirstIdMarker(lines) switch
        {
            None => new None(),
            Some<ParsedIdLine> id => FindFirstBeginMarkerAfter(lines, id.Value.End) switch
            {
                None => new None(),
                Some<ParsedBeginLine> begin => FindFirstEndMarkerAfter(lines, begin.Value.End) switch
                {
                    Some<LineSlice> endLine when begin.Value.Start >= 0
                        && begin.Value.End + 1 <= endLine.Value.Start
                        && begin.Value.Start <= text.Length
                        && endLine.Value.End >= 0
                        && endLine.Value.End <= text.Length =>
                        new Some<string>(
                            text.Substring(0, begin.Value.Start)
                            + Section(evidence, section)
                            + text.Substring(endLine.Value.End)),
                    Some<LineSlice> or None => new None(),
                },
            },
        };
    }

    /// <summary>The content hash the begin marker records for a freshly rendered section.</summary>
    public static string SectionHash(string section) => ContentHash(SectionContent(section));

    public static string ContentHash(string content) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(content))));

    /// <summary>The SHA-256 of a whole body.</summary>
    public static string BodyHash(Option<string> body) => body switch
    {
        Some<string> some => ContentHash(some.Value),
        None => ContentHash(""),
    };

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

    /// <summary>GitHub returns bodies edited in its web editor with CRLF, and a lone CR can come from scanner text; compare on LF.</summary>
    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');

    private static ImmutableArray<LineSlice> SplitLines(string text)
    {
        var lines = ImmutableArray.CreateBuilder<LineSlice>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                if (start >= 0 && start <= i)
                {
                    lines.Add(new LineSlice(start, i, text.Substring(start, i - start)));
                }
                start = i + 1;
            }
        }
        if (start >= 0 && start <= text.Length)
        {
            lines.Add(new LineSlice(start, text.Length, text.Substring(start)));
        }
        return lines.ToImmutable();
    }

    private static Option<ParsedIdLine> FindFirstIdMarker(ImmutableArray<LineSlice> lines)
    {
        foreach (var slice in lines)
        {
            switch (TryParseIdMarker(slice))
            {
                case Some<ParsedIdLine> found:
                    return found;
                case None:
                    break;
            }
        }
        return new None();
    }

    private static Option<ParsedBeginLine> FindFirstBeginMarkerAfter(ImmutableArray<LineSlice> lines, int minStart)
    {
        foreach (var slice in lines)
        {
            if (slice.Start < minStart) continue;
            switch (TryParseBeginMarker(slice))
            {
                case Some<ParsedBeginLine> found:
                    return found;
                case None:
                    break;
            }
        }
        return new None();
    }

    private static Option<LineSlice> FindFirstEndMarkerAfter(ImmutableArray<LineSlice> lines, int minStart)
    {
        foreach (var slice in lines)
        {
            if (slice.Start >= minStart && slice.Line == EndMarker)
            {
                return new Some<LineSlice>(slice);
            }
        }
        return new None();
    }

    private static Option<ParsedIdLine> TryParseIdMarker(LineSlice slice)
    {
        var line = slice.Line;
        const int idStart = 29; // "<!-- task-engine:v1 task-id: ".Length
        const int sepStart = idStart + 64;
        const int toolStart = sepStart + 7; // " tool: ".Length
        const int minLength = toolStart + 1 + 4; // >= 1 tool char + " -->"
        if (line.Length < minLength
            || !line.StartsWith(IdPrefix, StringComparison.Ordinal)
            || !line.EndsWith(CommentSuffix, StringComparison.Ordinal))
        {
            return new None();
        }
        var id = line.Substring(idStart, 64);
        if (!ScanInputs.IsLowerHex(id, 64, 64)) return new None();
        if (line.Substring(sepStart, 7) != IdToolSeparator) return new None();
        var toolLength = line.Length - CommentSuffix.Length - toolStart;
        if (toolLength <= 0 || toolStart + toolLength > line.Length) return new None();
        var tool = line.Substring(toolStart, toolLength);
        foreach (var c in tool)
        {
            if (!IsToolChar(c)) return new None();
        }
        return new Some<ParsedIdLine>(new ParsedIdLine(id, tool, slice.End));
    }

    private static Option<ParsedBeginLine> TryParseBeginMarker(LineSlice slice)
    {
        var line = slice.Line;
        const int evStart = 41; // "<!-- task-engine:managed:begin evidence: ".Length
        const int sepStart = evStart + 64;
        const int contentStart = sepStart + 10; // " content: ".Length
        const int suffixStart = contentStart + 64;
        const int exactLength = suffixStart + 4; // " -->"
        if (line.Length != exactLength
            || !line.StartsWith(BeginPrefix, StringComparison.Ordinal)
            || !line.EndsWith(CommentSuffix, StringComparison.Ordinal)
            || line.Substring(sepStart, 10) != BeginContentSeparator)
        {
            return new None();
        }
        var evidence = line.Substring(evStart, 64);
        var contentHash = line.Substring(contentStart, 64);
        if (!ScanInputs.IsLowerHex(evidence, 64, 64) || !ScanInputs.IsLowerHex(contentHash, 64, 64))
        {
            return new None();
        }
        return new Some<ParsedBeginLine>(new ParsedBeginLine(evidence, contentHash, slice.Start, slice.End));
    }

    private static Option<string> TryParseTaskIdRow(string line)
    {
        const int idStart = 13; // "| Task id | `".Length
        const int idEnd = idStart + 64;
        const int exactLength = idEnd + 3; // "` |"
        if (line.Length != exactLength
            || !line.StartsWith(TaskIdRowPrefix, StringComparison.Ordinal)
            || !line.EndsWith(TaskIdRowSuffix, StringComparison.Ordinal))
        {
            return new None();
        }
        var id = line.Substring(idStart, 64);
        return ScanInputs.IsLowerHex(id, 64, 64) ? new Some<string>(id) : new None();
    }

    private static bool IsToolChar(char c) =>
        c is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '@' or '/' or '+' or '-';
}
