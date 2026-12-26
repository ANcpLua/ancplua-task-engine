using System.Collections.Immutable;
using System.Globalization;
using Ancplua.TaskEngine.Core.Canonical;
using Ancplua.TaskEngine.Core.Config;
using Ancplua.TaskEngine.Core.Import;
using Ancplua.TaskEngine.Core.Model;
using Fprog;

namespace Ancplua.TaskEngine.Core.Discovery;

public static class TaskBuilder
{
    public static readonly ImmutableArray<string> DefaultAcceptanceCriteria =
    [
        "Reproduce every finding listed above at the base commit, or show with a concrete argument why it is a false positive.",
        "Fix the cause in the code or in the rule so the finding no longer applies; do not suppress or baseline it.",
        "Add a regression test for each verified finding, with a positive and a negative case where the rule has both.",
        "Run the repository's own build and test gates and report the exact commands and their results.",
        "Leave the task open if any finding is unverified or any test is missing, and say what is missing.",
    ];

    public static Result<ScanResult, string> Build(LoadedScan scan, EngineConfig config)
    {
        var repository = config.Repository;
        var report = scan.Report;
        var grouped = report.Findings.Select(f => Normalize(f, config))
            .GroupBy(n => (n.Finding.RuleId, n.Finding.DefectKind, n.ScopeKey))
            .OrderBy(g => g.Key.RuleId, StringComparer.Ordinal)
            .ThenBy(g => g.Key.DefectKind, StringComparer.Ordinal)
            .ThenBy(g => g.Key.ScopeKey, StringComparer.Ordinal);

        var builtTasks = ImmutableArray.CreateBuilder<TaskRecord>();
        foreach (var group in grouped)
        {
            switch (BuildTask(repository, config, report.Tool.Name, group.Key.RuleId, group.Key.DefectKind, group.Key.ScopeKey, group.Select(n => n.Finding)))
            {
                case Ok<TaskRecord> ok: builtTasks.Add(ok.Value); break;
                case Error<string> error: return error;
            }
        }
        var tasks = builtTasks.ToImmutable().OrderBy(t => t.TaskId, StringComparer.Ordinal).ToImmutableArray();
        var inputs = scan.Inputs.OrderBy(i => i.Name, StringComparer.Ordinal).ThenBy(i => i.Sha256, StringComparer.Ordinal).ToImmutableArray();

        return Identity.Inputs(inputs)
            .Bind(inputsHash => config.Hash()
                .Bind(configHash => Identity.Run(repository.StableId, report.Commit, inputsHash, report.Tool.ToString(), configHash))
                .Map(runKey => new ScanResult(
                    ScanResult.CurrentSchemaVersion, repository, report.Commit,
                    new RunInfo(runKey, report.Complete, report.Tool, inputs), tasks)));
    }

    private static (NormalizedFinding Finding, string ScopeKey) Normalize(Finding finding, EngineConfig config)
    {
        var path = ScanInputs.NormalizePath(finding.Location.Path);
        var ruleDefectKind = config.RuleFor(finding.RuleId).Bind(static r => r.DefectKind);
        var defectKind = finding.DefectKind.Or(ruleDefectKind.Or(finding.RuleId));
        var scopeKey = finding.ScopeKey.Or(config.Grouping == EngineConfig.GroupByFile ? path : "");
        return (new NormalizedFinding("", finding.RuleId, defectKind, finding.Severity, NormalizeText(finding.Message),
            finding.Location with { Path = path }, finding.Anchor, finding.Fingerprint), scopeKey);
    }

    private static Result<TaskRecord, string> BuildTask(
        RepositoryRef repository, EngineConfig config, string scanner, string ruleId, string defectKind, string scopeKey,
        IEnumerable<NormalizedFinding> group)
    {
        var ordered = group
            .OrderBy(f => f.Location.Path, StringComparer.Ordinal)
            .ThenBy(f => f.Location.StartLine).ThenBy(f => f.Location.StartColumn.Or(0))
            .ThenBy(f => f.Location.EndLine.Or(0)).ThenBy(f => f.Location.EndColumn.Or(0))
            .ThenBy(f => f.Severity).ThenBy(f => f.Message, StringComparer.Ordinal)
            .ThenBy(f => f.Anchor.IsSome).ThenBy(f => f.Anchor.Or(""), StringComparer.Ordinal)
            .ThenBy(f => f.Fingerprint.IsSome).ThenBy(f => f.Fingerprint.Or(""), StringComparer.Ordinal)
            .ToImmutableArray();

        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        var findingsBuilder = ImmutableArray.CreateBuilder<NormalizedFinding>(ordered.Length);
        foreach (var f in ordered)
        {
            switch (Identity.Finding(f.RuleId, f.DefectKind, f.Location.Path, f.Anchor, f.Fingerprint, f.Message, f.Location.StartLine, f.Location.StartColumn, 0))
            {
                case Error<string> e: return e;
                case Ok<string> baseId:
                    var occurrence = occurrences.GetValueOrDefault(baseId.Value);
                    occurrences[baseId.Value] = occurrence + 1;
                    if (occurrence == 0)
                    {
                        findingsBuilder.Add(f with { FindingId = baseId.Value });
                    }
                    else
                    {
                        switch (Identity.Finding(f.RuleId, f.DefectKind, f.Location.Path, f.Anchor, f.Fingerprint, f.Message, f.Location.StartLine, f.Location.StartColumn, occurrence))
                        {
                            case Ok<string> okId: findingsBuilder.Add(f with { FindingId = okId.Value }); break;
                            case Error<string> e: return e;
                        }
                    }
                    break;
            }
        }
        var findings = findingsBuilder.ToImmutable();

        var evidenceEntries = findings.OrderBy(f => f.FindingId, StringComparer.Ordinal)
            .Select(f => CanonicalJson.Array(
                CanonicalJson.Str(f.FindingId), CanonicalJson.Str(SeverityName(f.Severity)), CanonicalJson.Str(f.Message),
                CanonicalJson.Str(f.Location.Path), CanonicalJson.Int(f.Location.StartLine),
                CanonicalJson.OptionalInt(f.Location.StartColumn), CanonicalJson.OptionalInt(f.Location.EndLine),
                CanonicalJson.OptionalInt(f.Location.EndColumn), CanonicalJson.OptionalString(f.Anchor), CanonicalJson.OptionalString(f.Fingerprint)))
            .ToImmutableArray();

        var rule = config.RuleFor(ruleId);
        var baseKey = defectKind == ruleId ? $"{repository.Name}/{ruleId}" : $"{repository.Name}/{ruleId}/{defectKind}";
        var readableKey = scopeKey.Length > 0 ? $"{baseKey}/{scopeKey}" : baseKey;

        var title = rule.Bind(static r => r.Title).Or(DefaultTitle(ruleId, defectKind, findings));
        var configuredCriteria = rule.Bind(static r => r.AcceptanceCriteria).Or([]);
        var criteria = configuredCriteria.IsEmpty ? DefaultAcceptanceCriteria : configuredCriteria;

        return Identity.Evidence(evidenceEntries)
            .Bind(evidence => Identity.Task(repository.StableId, scanner, ruleId, defectKind, scopeKey)
                .Map(taskId => new TaskRecord(
                    taskId, readableKey, ruleId, defectKind, scopeKey, title, evidence, findings, criteria)));
    }

    private static string DefaultTitle(string ruleId, string defectKind, ImmutableArray<NormalizedFinding> findings)
    {
        if (findings.Length > 1)
        {
            var count = findings.Length.ToString(CultureInfo.InvariantCulture);
            return defectKind == ruleId ? $"{ruleId}: {count} findings" : $"{ruleId}: {count} findings ({defectKind})";
        }
        if (findings is not [var only, ..]) return ruleId;
        var firstLine = FirstLine(only.Message).Trim();
        if (firstLine.Length <= 100) return $"{ruleId}: {firstLine}";
        return char.IsHighSurrogate(firstLine[98]) ? $"{ruleId}: {firstLine[..98]}…" : $"{ruleId}: {firstLine[..99]}…";
    }

    public static string FirstLine(string text)
    {
        var nl = text.IndexOf('\n');
        return nl >= 0 ? text[..nl] : text;
    }

    public static string SeverityName(Severity severity) => severity switch
    {
        Severity.Error => "error",
        Severity.Warning => "warning",
        Severity.Note => "note",
        _ => "warning",
    };

    internal static string NormalizeText(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd();
}
