using System.Text.RegularExpressions;

namespace Ancplua.TaskEngine.Core.Rendering;

internal static partial class Markdown
{
    [GeneratedRegex("`+", RegexOptions.CultureInvariant)]
    private static partial Regex BacktickRuns();

    public static string FencedText(string text)
    {
        var run = LongestRun(text);
        var fence = run >= 2 ? new string('`', run + 1) : "```";
        return $"{fence}text\n{text}\n{fence}";
    }

    public static string InlineCode(string text)
    {
        var singleLine = text.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' ');
        var run = LongestRun(singleLine);
        var ticks = run >= 1 ? new string('`', run + 1) : "`";
        var pad = singleLine.StartsWith('`') || singleLine.EndsWith('`') ? " " : "";
        return $"{ticks}{pad}{singleLine}{pad}{ticks}";
    }

    private static int LongestRun(string text) =>
        BacktickRuns().Matches(text).Select(m => (int?)m.Length).Max() ?? 0;
}
