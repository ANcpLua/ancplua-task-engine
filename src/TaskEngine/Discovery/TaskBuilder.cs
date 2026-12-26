using System.Collections.Immutable;
using System.Globalization;
using Ancplua.TaskEngine.Core.Canonical;
using Ancplua.TaskEngine.Core.Config;
using Ancplua.TaskEngine.Core.Import;
using Ancplua.TaskEngine.Core.Model;
using Fprog;

namespace Ancplua.TaskEngine.Core.Discovery;

/// <summary>Turns a scan report into tasks with stable identities (docs/architecture.md, "Identity").</summary>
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

        var normalized = report.Findings.Select(f => Normalize(f, config)).ToImmutableArray();
        var grouped = normalized
            .GroupBy(n => (n.Finding.RuleId, n.Finding.DefectKind, n.ScopeKey))
            .OrderBy(g => g.Key.RuleId, StringComparer.Ordinal)
            .ThenBy(g => g.Key.DefectKind, StringComparer.Ordinal)
            .ThenBy(g => g.Key.ScopeKey, StringComparer.Ordinal);

        var builtTasks = ImmutableArray.CreateBuilder<TaskRecord>();
        foreach (var group in grouped)
        {
            switch (BuildTask(repository, config, report.Tool.Name, group.Key.RuleId, group.Key.DefectKind, group.Key.ScopeKey, group.Select(n => n.Finding)))
            {
                case Ok<TaskRecord> ok:
                    builtTasks.Add(ok.Value);
                    break;
                case Error<string> error:
                    return new Error<string>(error.Reason);
            }
        }
        var tasks = builtTasks.ToImmutable().OrderBy(t => t.TaskId, StringComparer.Ordinal).ToImmutableArray();

        var inputs = scan.Inputs
            .OrderBy(i => i.Name, StringComparer.Ordinal)
            .ThenBy(i => i.Sha256, StringComparer.Ordinal)
            .ToImmutableArray();

        return Identity.Inputs(inputs) switch
        {
            Error<string> error => new Error<string>(error.Reason),
            Ok<string> inputsHash => config.Hash() switch
            {
                Error<string> error => new Error<string>(error.Reason),
                Ok<string> configHash => Identity.Run(repository.StableId, report.Commit, inputsHash.Value, report.Tool.ToString(), configHash.Value) switch
                {
                    Error<string> error => new Error<string>(error.Reason),
                    Ok<string> runKey => new Ok<ScanResult>(new ScanResult(
                        ScanResult.CurrentSchemaVersion,
                        repository,
                        report.Commit,
                        new RunInfo(runKey.Value, report.Complete, report.Tool, inputs),
                        tasks)),
                },
            },
        };
    }

    private static (NormalizedFinding Finding, string ScopeKey) Normalize(Finding finding, EngineConfig config)
    {
        var path = ScanInputs.NormalizePath(finding.Location.Path);
        var ruleDefectKind = config.RuleFor(finding.RuleId) switch
        {
            Some<RuleConfig> r => r.Value.DefectKind,
            None => new None(),
        };
        var defectKind = finding.DefectKind switch
        {
            Some<string> dk => dk.Value,
            None => ruleDefectKind switch
            {
                Some<string> rdk => rdk.Value,
                None => finding.RuleId,
            },
        };
        var scopeKey = finding.ScopeKey switch
        {
            Some<string> sk => sk.Value,
            None => config.Grouping == EngineConfig.GroupByFile ? path : "",
        };
        var message = NormalizeText(finding.Message);
        var location = finding.Location with { Path = path };
        return (new NormalizedFinding("", finding.RuleId, defectKind, finding.Severity, message, location, finding.Anchor, finding.Fingerprint), scopeKey);
    }

    private static Result<TaskRecord, string> BuildTask(
        RepositoryRef repository, EngineConfig config, string scanner, string ruleId, string defectKind, string scopeKey,
        IEnumerable<NormalizedFinding> group)
    {
        var ordered = group
            .OrderBy(f => f.Location.Path, StringComparer.Ordinal)
            .ThenBy(f => f.Location.StartLine)
            .ThenBy(f => OptionIntOrZero(f.Location.StartColumn))
            .ThenBy(f => OptionIntOrZero(f.Location.EndLine))
            .ThenBy(f => OptionIntOrZero(f.Location.EndColumn))
            .ThenBy(f => f.Severity)
            .ThenBy(f => f.Message, StringComparer.Ordinal)
            .ThenBy(f => OptionOrder(f.Anchor))
            .ThenBy(f => OptionStringOrEmpty(f.Anchor), StringComparer.Ordinal)
            .ThenBy(f => OptionOrder(f.Fingerprint))
            .ThenBy(f => OptionStringOrEmpty(f.Fingerprint), StringComparer.Ordinal)
            .ToImmutableArray();

        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        var findingsBuilder = ImmutableArray.CreateBuilder<NormalizedFinding>(ordered.Length);
        foreach (var f in ordered)
        {
            switch (Identity.Finding(f.RuleId, f.DefectKind, f.Location.Path, f.Anchor, f.Fingerprint, f.Message, f.Location.StartLine, f.Location.StartColumn, 0))
            {
                case Error<string> error:
                    return new Error<string>(error.Reason);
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
                            case Ok<string> okId:
                                findingsBuilder.Add(f with { FindingId = okId.Value });
                                break;
                            case Error<string> error:
                                return new Error<string>(error.Reason);
                        }
                    }
                    break;
            }
        }
        var findings = findingsBuilder.ToImmutable();

        var evidenceEntries = findings
            .OrderBy(f => f.FindingId, StringComparer.Ordinal)
            .Select(f => CanonicalJson.Array(
                new CanonicalString(f.FindingId),
                new CanonicalString(SeverityName(f.Severity)),
                new CanonicalString(f.Message),
                new CanonicalString(f.Location.Path),
                new CanonicalInt(f.Location.StartLine),
                CanonicalJson.OptionalInt(f.Location.StartColumn),
                CanonicalJson.OptionalInt(f.Location.EndLine),
                CanonicalJson.OptionalInt(f.Location.EndColumn),
                CanonicalJson.OptionalString(f.Anchor),
                CanonicalJson.OptionalString(f.Fingerprint)))
            .ToImmutableArray();

        var rule = config.RuleFor(ruleId);
        var readableKey = defectKind == ruleId ? $"{repository.Name}/{ruleId}" : $"{repository.Name}/{ruleId}/{defectKind}";
        if (scopeKey.Length > 0) readableKey += $"/{scopeKey}";

        var title = rule switch
        {
            Some<RuleConfig> r => r.Value.Title switch
            {
                Some<string> configured => configured.Value,
                None => DefaultTitle(ruleId, defectKind, findings),
            },
            None => DefaultTitle(ruleId, defectKind, findings),
        };

        var criteria = rule switch
        {
            Some<RuleConfig> r => r.Value.AcceptanceCriteria switch
            {
                Some<ImmutableArray<string>> list when !list.Value.IsEmpty => list.Value,
                Some<ImmutableArray<string>> or None => DefaultAcceptanceCriteria,
            },
            None => DefaultAcceptanceCriteria,
        };

        return Identity.Evidence(evidenceEntries) switch
        {
            Error<string> error => new Error<string>(error.Reason),
            Ok<string> evidence => Identity.Task(repository.StableId, scanner, ruleId, defectKind, scopeKey) switch
            {
                Error<string> error => new Error<string>(error.Reason),
                Ok<string> taskId => new Ok<TaskRecord>(new TaskRecord(
                    taskId.Value, readableKey, ruleId, defectKind, scopeKey, title, evidence.Value, findings, criteria)),
            },
        };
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
        var newline = text.IndexOf('\n');
        return newline >= 0 ? text[..newline] : text;
    }

    public static string SeverityName(Severity severity) => severity switch
    {
        Severity.Error => "error",
        Severity.Warning => "warning",
        Severity.Note => "note",
        _ => "warning",
    };

    /// <summary>Line endings to <c>\n</c>, trailing whitespace off; scanners differ in both.</summary>
    internal static string NormalizeText(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').TrimEnd();

    private static int OptionIntOrZero(Option<int> value) => value switch
    {
        Some<int> some => some.Value,
        None => 0,
    };

    private static int OptionOrder(Option<string> value) => value switch
    {
        Some<string> => 1,
        None => 0,
    };

    private static string OptionStringOrEmpty(Option<string> value) => value switch
    {
        Some<string> some => some.Value,
        None => "",
    };
}
