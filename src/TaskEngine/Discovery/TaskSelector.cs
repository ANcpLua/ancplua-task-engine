using System.Text.RegularExpressions;
using Ancplua.TaskEngine.Model;

namespace Ancplua.TaskEngine.Discovery;

/// <summary>
/// Resolves a selector to exactly one task: a full TaskId, a TaskId prefix of at least 6 hex digits,
/// a readable key or a rule id. More than one match is an error that lists them; it never picks one.
/// </summary>
public static partial class TaskSelector
{
    [GeneratedRegex("^[0-9a-f]{6,64}$")]
    private static partial Regex HexPrefix();

    public static TaskRecord Select(ScanResult scan, string selector)
    {
        var matches = Match(scan, selector);
        return matches.Count switch
        {
            1 => matches[0],
            0 => throw new EngineException($"No task matches \"{selector}\". `task-engine suggest` lists them."),
            _ => throw new EngineException(
                $"\"{selector}\" matches {matches.Count} tasks; use a longer id or the readable key:\n"
                + string.Join("\n", matches.Select(t => $"  {t.ShortId}  {t.ReadableKey}"))),
        };
    }

    public static IReadOnlyList<TaskRecord> Match(ScanResult scan, string selector)
    {
        var exact = scan.Tasks.Where(t => t.TaskId == selector || t.ReadableKey == selector).ToList();
        if (exact.Count > 0) return exact;
        if (HexPrefix().IsMatch(selector))
        {
            var byPrefix = scan.Tasks.Where(t => t.TaskId.StartsWith(selector, StringComparison.Ordinal)).ToList();
            if (byPrefix.Count > 0) return byPrefix;
        }
        return scan.Tasks.Where(t => string.Equals(t.RuleId, selector, StringComparison.OrdinalIgnoreCase)).ToList();
    }
}
