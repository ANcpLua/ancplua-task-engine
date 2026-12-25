using Ancplua.TaskEngine.Canonical;
using Ancplua.TaskEngine.Config;
using Ancplua.TaskEngine.Import;
using Ancplua.TaskEngine.Model;

namespace Ancplua.TaskEngine.Discovery;

/// <summary>Turns a scan report into tasks with stable identities (docs/architecture.md, "Identity").</summary>
public static class TaskBuilder
{
    public static readonly IReadOnlyList<string> DefaultAcceptanceCriteria =
    [
        "Reproduce every finding listed above at the base commit, or show with a concrete argument why it is a false positive.",
        "Fix the cause in the code or in the rule so the finding no longer applies; do not suppress or baseline it.",
        "Add a regression test for each verified finding, with a positive and a negative case where the rule has both.",
        "Run the repository's own build and test gates and report the exact commands and their results.",
        "Leave the task open if any finding is unverified or any test is missing, and say what is missing.",
    ];

    public static ScanResult Build(LoadedScan scan, EngineConfig config)
    {
        var repository = config.Repository;
        var report = scan.Report;

        var normalized = report.Findings.Select(f => Normalize(f, config)).ToList();
        var tasks = normalized
            .GroupBy(n => (n.Finding.RuleId, n.Finding.DefectKind, n.ScopeKey))
            .Select(group => BuildTask(repository, config, report.Tool.Name, group.Key.RuleId, group.Key.DefectKind, group.Key.ScopeKey, group.Select(n => n.Finding)))
            .OrderBy(t => t.TaskId, StringComparer.Ordinal)
            .ToList();

        var inputs = scan.Inputs.OrderBy(i => i.Name, StringComparer.Ordinal).ThenBy(i => i.Sha256, StringComparer.Ordinal).ToList();
        var runKey = Identity.Run(
            repository.StableId,
            report.Commit,
            Identity.Inputs(inputs.Select(i => (i.Name, i.Sha256))),
            report.Tool.ToString(),
            config.Hash());
        var run = new RunInfo(runKey, report.Complete, report.Tool, inputs);
        return new ScanResult(ScanResult.CurrentSchemaVersion, repository, report.Commit, run, tasks);
    }

    private static (NormalizedFinding Finding, string ScopeKey) Normalize(Finding finding, EngineConfig config)
    {
        var path = ScanInputs.NormalizePath(finding.Location.Path);
        var defectKind = finding.DefectKind ?? config.RuleFor(finding.RuleId)?.DefectKind ?? finding.RuleId;
        var scopeKey = finding.ScopeKey ?? (config.Grouping == EngineConfig.GroupByFile ? path : "");
        var message = NormalizeText(finding.Message);
        var location = finding.Location with { Path = path };
        // The id is filled in by BuildTask, once the occurrence among identical findings is known.
        return (new NormalizedFinding("", finding.RuleId, defectKind, finding.Severity, message, location, finding.Anchor, finding.Fingerprint), scopeKey);
    }

    private static TaskRecord BuildTask(
        RepositoryRef repository, EngineConfig config, string scanner, string ruleId, string defectKind, string scopeKey,
        IEnumerable<NormalizedFinding> group)
    {
        // Every field takes part in the order, so findings the scanner emits in a different order
        // (parallel analyzers do) get the same occurrence numbers and the same evidence hash.
        var ordered = group
            .OrderBy(f => f.Location.Path, StringComparer.Ordinal)
            .ThenBy(f => f.Location.StartLine)
            .ThenBy(f => f.Location.StartColumn ?? 0)
            .ThenBy(f => f.Location.EndLine ?? 0)
            .ThenBy(f => f.Location.EndColumn ?? 0)
            .ThenBy(f => f.Severity)
            .ThenBy(f => f.Message, StringComparer.Ordinal)
            .ThenBy(f => f.Anchor is null ? 0 : 1)
            .ThenBy(f => f.Anchor ?? "", StringComparer.Ordinal)
            .ThenBy(f => f.Fingerprint is null ? 0 : 1)
            .ThenBy(f => f.Fingerprint ?? "", StringComparer.Ordinal)
            .ToList();

        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        var findings = new List<NormalizedFinding>(ordered.Count);
        foreach (var f in ordered)
        {
            var baseId = Identity.Finding(f.RuleId, f.DefectKind, f.Location.Path, f.Anchor, f.Fingerprint, f.Message, f.Location.StartLine, f.Location.StartColumn, 0);
            var occurrence = occurrences.GetValueOrDefault(baseId);
            occurrences[baseId] = occurrence + 1;
            var id = occurrence == 0
                ? baseId
                : Identity.Finding(f.RuleId, f.DefectKind, f.Location.Path, f.Anchor, f.Fingerprint, f.Message, f.Location.StartLine, f.Location.StartColumn, occurrence);
            findings.Add(f with { FindingId = id });
        }

        var evidence = Identity.Evidence(findings
            .OrderBy(f => f.FindingId, StringComparer.Ordinal)
            .Select(f => new object?[]
            {
                f.FindingId, SeverityName(f.Severity), f.Message, f.Location.Path, f.Location.StartLine,
                f.Location.StartColumn, f.Location.EndLine, f.Location.EndColumn, f.Anchor, f.Fingerprint,
            }));

        var rule = config.RuleFor(ruleId);
        var readableKey = defectKind == ruleId ? $"{repository.Name}/{ruleId}" : $"{repository.Name}/{ruleId}/{defectKind}";
        if (scopeKey.Length > 0) readableKey += $"/{scopeKey}";

        return new TaskRecord(
            Identity.Task(repository.StableId, scanner, ruleId, defectKind, scopeKey),
            readableKey,
            ruleId,
            defectKind,
            scopeKey,
            rule?.Title ?? DefaultTitle(ruleId, defectKind, findings),
            evidence,
            findings,
            rule?.AcceptanceCriteria is { Count: > 0 } criteria ? criteria : DefaultAcceptanceCriteria);
    }

    private static string DefaultTitle(string ruleId, string defectKind, IReadOnlyList<NormalizedFinding> findings)
    {
        if (findings.Count > 1)
        {
            return defectKind == ruleId ? $"{ruleId}: {findings.Count} findings" : $"{ruleId}: {findings.Count} findings ({defectKind})";
        }
        var firstLine = findings[0].Message.Split('\n')[0].Trim();
        if (firstLine.Length <= 100) return $"{ruleId}: {firstLine}";
        var cut = char.IsHighSurrogate(firstLine[98]) ? 98 : 99;
        return $"{ruleId}: {firstLine[..cut]}…";
    }

    public static string SeverityName(Severity severity) => severity switch
    {
        Severity.Error => "error",
        Severity.Warning => "warning",
        Severity.Note => "note",
        _ => throw new ArgumentOutOfRangeException(nameof(severity), severity, null),
    };

    /// <summary>Line endings to <c>\n</c>, trailing whitespace off; scanners differ in both.</summary>
    internal static string NormalizeText(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd();
}
