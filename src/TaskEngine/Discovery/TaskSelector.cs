using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Ancplua.TaskEngine.Core.Model;
using Fprog;

namespace Ancplua.TaskEngine.Core.Discovery;

/// <summary>
/// Resolves a selector to exactly one task: a full TaskId, a TaskId prefix of at least 6 hex digits,
/// a readable key or a rule id. More than one match is an error that lists them; it never picks one.
/// </summary>
public static partial class TaskSelector
{
    [GeneratedRegex("^[0-9a-f]{6,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex HexPrefix();

    public static Result<TaskRecord, string> Select(ScanResult scan, string selector)
    {
        var matches = Match(scan, selector);
        return matches switch
        {
            [var one] => new Ok<TaskRecord>(one),
            [] => new Error<string>($"No task matches \"{selector}\". `task-engine suggest` lists them."),
            _ => new Error<string>(
                $"\"{selector}\" matches {matches.Length.ToString(CultureInfo.InvariantCulture)} tasks; use a longer id or the readable key:\n"
                + string.Join("\n", matches.Select(t => $"  {t.ShortId}  {t.ReadableKey}"))),
        };
    }

    public static ImmutableArray<TaskRecord> Match(ScanResult scan, string selector)
    {
        var exact = scan.Tasks.Where(t => t.TaskId == selector || t.ReadableKey == selector).ToImmutableArray();
        if (!exact.IsEmpty) return exact;
        if (HexPrefix().IsMatch(selector))
        {
            var byPrefix = scan.Tasks.Where(t => t.TaskId.StartsWith(selector, StringComparison.Ordinal)).ToImmutableArray();
            if (!byPrefix.IsEmpty) return byPrefix;
        }
        return scan.Tasks.Where(t => string.Equals(t.RuleId, selector, StringComparison.OrdinalIgnoreCase)).ToImmutableArray();
    }
}
