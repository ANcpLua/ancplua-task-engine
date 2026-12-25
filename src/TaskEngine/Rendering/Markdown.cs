using System.Text.RegularExpressions;

namespace Ancplua.TaskEngine.Rendering;

/// <summary>Quoting of untrusted text so it renders as data and cannot end the block it sits in.</summary>
internal static partial class Markdown
{
    [GeneratedRegex("`+")]
    private static partial Regex BacktickRuns();

    /// <summary>A fenced block whose fence is longer than any backtick run in the text.</summary>
    public static string FencedText(string text)
    {
        var fence = new string('`', Math.Max(3, LongestRun(text) + 1));
        return $"{fence}text\n{text}\n{fence}";
    }

    /// <summary>An inline code span that holds any text, including backticks.</summary>
    public static string InlineCode(string text)
    {
        var singleLine = text.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' ');
        var ticks = new string('`', LongestRun(singleLine) + 1);
        var pad = singleLine.StartsWith('`') || singleLine.EndsWith('`') ? " " : "";
        return $"{ticks}{pad}{singleLine}{pad}{ticks}";
    }

    private static int LongestRun(string text) => BacktickRuns().Matches(text).Select(m => m.Length).DefaultIfEmpty(0).Max();
}
