namespace Ancplua.TaskEngine.Core.Rendering;

/// <summary>Quoting of untrusted text so it renders as data and cannot end the block it sits in.</summary>
internal static class Markdown
{
    /// <summary>A fenced block whose fence is longer than any backtick run in the text.</summary>
    public static string FencedText(string text)
    {
        var run = LongestRun(text);
        var fence = run >= 2 ? new string('`', run + 1) : "```";
        return $"{fence}text\n{text}\n{fence}";
    }

    /// <summary>An inline code span that holds any text, including backticks.</summary>
    public static string InlineCode(string text)
    {
        var singleLine = text.Replace("\r\n", " ", StringComparison.Ordinal).Replace('\r', ' ').Replace('\n', ' ');
        var count = LongestRun(singleLine) + 1;
        var ticks = count >= 1 ? new string('`', count) : "`";
        var pad = singleLine.StartsWith('`') || singleLine.EndsWith('`') ? " " : "";
        return $"{ticks}{pad}{singleLine}{pad}{ticks}";
    }

    private static int LongestRun(string text)
    {
        var longest = 0;
        var current = 0;
        foreach (var c in text)
        {
            if (c == '`')
            {
                current++;
                if (current > longest) longest = current;
            }
            else
            {
                current = 0;
            }
        }
        return longest;
    }
}
