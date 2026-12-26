using System.Collections.Immutable;
using System.Globalization;
using Ancplua.TaskEngine.Core.Model;
using Ancplua.TaskEngine.Core.Rendering;
using Fprog;

namespace Ancplua.TaskEngine.Core.Import;

/// <summary>A scan report and the input files it came from.</summary>
public sealed class LoadedScan(ScanReport report, ImmutableArray<InputFile> inputs)
{
    public ScanReport Report { get; } = report;
    public ImmutableArray<InputFile> Inputs { get; } = inputs;
}

public sealed record SarifSuppression(Option<string> Status);

public sealed record SarifLocation(
    bool HasPhysicalLocation,
    Option<string> ArtifactUri,
    Option<int> StartLine,
    Option<int> StartColumn,
    Option<int> EndLine,
    Option<int> EndColumn,
    Option<string> LogicalName);

public sealed class SarifResult(
    Option<string> ruleId,
    Option<string> kind,
    Option<string> level,
    Option<string> message,
    ImmutableArray<SarifSuppression> suppressions,
    ImmutableArray<SarifLocation> locations,
    ImmutableDictionary<string, string> partialFingerprints)
{
    public Option<string> RuleId { get; } = ruleId;
    public Option<string> Kind { get; } = kind;
    public Option<string> Level { get; } = level;
    public Option<string> Message { get; } = message;
    public ImmutableArray<SarifSuppression> Suppressions { get; } = suppressions;
    public ImmutableArray<SarifLocation> Locations { get; } = locations;
    public ImmutableDictionary<string, string> PartialFingerprints { get; } = partialFingerprints;
}

public sealed record SarifInvocation(bool ExecutionSuccessful, bool HasErrorNotification);

public sealed class SarifRun(
    Option<ToolRef> tool,
    Option<string> provenanceCommit,
    ImmutableArray<SarifInvocation> invocations,
    ImmutableArray<SarifResult> results)
{
    public Option<ToolRef> Tool { get; } = tool;
    public Option<string> ProvenanceCommit { get; } = provenanceCommit;
    public ImmutableArray<SarifInvocation> Invocations { get; } = invocations;
    public ImmutableArray<SarifResult> Results { get; } = results;
}

public sealed class SarifLog(Option<string> version, ImmutableArray<SarifRun> runs)
{
    public Option<string> Version { get; } = version;
    public ImmutableArray<SarifRun> Runs { get; } = runs;
}

/// <summary>Pure validation, SARIF mapping and repository-relative path normalization.</summary>
public static class ScanInputs
{
    public static Result<LoadedScan, string> ValidateScanReport(ScanReport report, InputFile input, string source)
    {
        if (report.SchemaVersion != 1)
        {
            return new Error<string>($"{source}: schemaVersion {report.SchemaVersion.ToString(CultureInfo.InvariantCulture)} is not supported (expected 1).");
        }
        if (report.Kind != ScanReport.KindName)
        {
            return new Error<string>($"{source}: kind must be \"{ScanReport.KindName}\", not \"{report.Kind}\".");
        }
        return Validate(report, source) switch
        {
            Ok<ScanReport> ok => new Ok<LoadedScan>(new LoadedScan(ok.Value, [input])),
            Error<string> error => new Error<string>(error.Reason),
        };
    }

    public static Result<LoadedScan, string> MapSarif(
        SarifLog log,
        InputFile input,
        string source,
        Option<string> commitOverride,
        ImmutableDictionary<string, string> resolvedFileUris)
    {
        if (log.Runs.IsEmpty)
        {
            return new Error<string>($"{source}: not a SARIF log with runs.");
        }
        switch (log.Version)
        {
            case Some<string> ver when ver.Value != "2.1.0":
                return new Error<string>($"{source}: SARIF version \"{ver.Value}\" is not supported (expected 2.1.0; for Roslyn pass ErrorLog=file.sarif,version=2.1).");
            case Some<string> or None:
                break;
        }

        Option<ToolRef> tool = new None();
        var commit = commitOverride;
        var complete = true;
        var findings = ImmutableArray.CreateBuilder<Finding>();

        foreach (var run in log.Runs)
        {
            switch (MergeRunTool(tool, run.Tool, source))
            {
                case Ok<ToolRef> okTool:
                    tool = new Some<ToolRef>(okTool.Value);
                    break;
                case Error<string> error:
                    return new Error<string>(error.Reason);
            }

            switch (MergeRunCommit(commitOverride, commit, run.ProvenanceCommit, source))
            {
                case Ok<Option<string>> okCommit:
                    commit = okCommit.Value;
                    break;
                case Error<string> error:
                    return new Error<string>(error.Reason);
            }

            foreach (var invocation in run.Invocations)
            {
                if (!invocation.ExecutionSuccessful || invocation.HasErrorNotification)
                {
                    complete = false;
                }
            }

            foreach (var result in run.Results)
            {
                var isNonFail = result.Kind switch
                {
                    Some<string> k => k.Value != "fail",
                    None => false,
                };
                if (isNonFail || IsSuppressed(result)) continue;
                switch (ToFinding(result, source, resolvedFileUris))
                {
                    case Ok<Finding> ok:
                        findings.Add(ok.Value);
                        break;
                    case Error<string> error:
                        return new Error<string>(error.Reason);
                }
            }
        }

        return (commit, tool) switch
        {
            (None, Some<ToolRef>) or (None, None) => new Error<string>($"{source}: no commit in versionControlProvenance; pass --commit SHA."),
            (Some<string>, None) => new Error<string>($"{source}: not a SARIF log with runs."),
            (Some<string> someCommit, Some<ToolRef> someTool) =>
                Validate(new ScanReport(1, ScanReport.KindName, someTool.Value, someCommit.Value.ToLowerInvariant(), complete, findings.ToImmutable()), source) switch
                {
                    Ok<ScanReport> ok => new Ok<LoadedScan>(new LoadedScan(ok.Value, [input])),
                    Error<string> error => new Error<string>(error.Reason),
                },
        };
    }

    public static Result<ScanReport, string> Validate(ScanReport report, string source)
    {
        if (string.IsNullOrWhiteSpace(report.Tool.Name) || string.IsNullOrEmpty(IssueBody.ToolLabel(report.Tool.Name)))
        {
            return new Error<string>($"{source}: tool.name is empty.");
        }
        if (string.IsNullOrWhiteSpace(report.Tool.Version))
        {
            return new Error<string>($"{source}: tool.version is empty.");
        }
        if (!IsLowerHex(report.Commit, 40, 40))
        {
            return new Error<string>($"{source}: commit must be 40 lowercase hex digits, not \"{report.Commit}\".");
        }
        for (var i = 0; i < report.Findings.Length; i++)
        {
            var f = report.Findings[i];
            var where = $"{source}: findings[{i.ToString(CultureInfo.InvariantCulture)}]";
            if (string.IsNullOrWhiteSpace(f.RuleId)) return new Error<string>($"{where}: ruleId is empty.");
            if (f.RuleId.Length > 200) return new Error<string>($"{where}: ruleId exceeds 200 characters.");
            switch (f.DefectKind)
            {
                case Some<string> dk when string.IsNullOrWhiteSpace(dk.Value) || dk.Value.Length > 200:
                    return new Error<string>($"{where}: defectKind must be 1..200 non-whitespace characters.");
                case Some<string> or None:
                    break;
            }
            if (string.IsNullOrWhiteSpace(f.Message)) return new Error<string>($"{where}: message is empty.");
            if (string.IsNullOrWhiteSpace(f.Location.Path)) return new Error<string>($"{where}: location.path is empty.");
            if (f.Location.StartLine < 1) return new Error<string>($"{where}: location.startLine must be at least 1.");
            switch (f.Location.StartColumn)
            {
                case Some<int> col when col.Value < 1:
                    return new Error<string>($"{where}: location.startColumn must be at least 1.");
                case Some<int> or None:
                    break;
            }
            switch (f.Location.EndLine)
            {
                case Some<int> line when line.Value < 1:
                    return new Error<string>($"{where}: location.endLine must be at least 1.");
                case Some<int> or None:
                    break;
            }
            switch (f.Location.EndColumn)
            {
                case Some<int> col when col.Value < 1:
                    return new Error<string>($"{where}: location.endColumn must be at least 1.");
                case Some<int> or None:
                    break;
            }
            var normalized = NormalizePath(f.Location.Path);
            if (normalized.Length == 0
                || normalized.StartsWith('/')
                || normalized == ".."
                || normalized.StartsWith("../", StringComparison.Ordinal)
                || normalized.Contains(":/", StringComparison.Ordinal)
                || HasDrivePrefix(normalized))
            {
                return new Error<string>($"{where}: location.path must be relative to the repository root, not \"{f.Location.Path}\".");
            }
        }
        return new Ok<ScanReport>(report);
    }

    public static string NormalizePath(string path)
    {
        var normalized = path.Replace('\\', '/');
        var rooted = normalized.StartsWith('/');
        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var stack = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            if (part == ".") continue;
            if (part == "..")
            {
                if (stack.Count > 0 && stack[^1] != "..")
                {
                    stack.RemoveAt(stack.Count - 1);
                }
                else if (!rooted)
                {
                    stack.Add("..");
                }
            }
            else
            {
                stack.Add(part);
            }
        }
        var joined = string.Join("/", stack);
        return rooted ? "/" + joined : joined;
    }

    public static bool IsLowerHex(string text, int minLength, int maxLength)
    {
        if (text.Length < minLength || text.Length > maxLength) return false;
        foreach (var c in text)
        {
            if (c is not ((>= '0' and <= '9') or (>= 'a' and <= 'f'))) return false;
        }
        return true;
    }

    private static Result<ToolRef, string> MergeRunTool(Option<ToolRef> current, Option<ToolRef> next, string source) => next switch
    {
        None => new Error<string>($"{source}: SARIF run is missing tool.driver (expected SARIF 2.1.0)."),
        Some<ToolRef> runTool => current switch
        {
            Some<ToolRef> existing when existing.Value != runTool.Value
                => new Error<string>($"{source}: runs from different tools ({existing.Value}, {runTool.Value}); import one tool per scan."),
            Some<ToolRef> or None => new Ok<ToolRef>(runTool.Value),
        },
    };

    private static Result<Option<string>, string> MergeRunCommit(
        Option<string> commitOverride, Option<string> current, Option<string> runCommitOpt, string source) =>
        (commitOverride, runCommitOpt) switch
        {
            (None, Some<string> runCommit) => current switch
            {
                Some<string> existing when !string.Equals(existing.Value, runCommit.Value, StringComparison.OrdinalIgnoreCase)
                    => new Error<string>($"{source}: runs carry different commits ({existing.Value}, {runCommit.Value}); import one commit per scan."),
                Some<string> or None => new Ok<Option<string>>(new Some<string>(runCommit.Value)),
            },
            (Some<string>, Some<string>) or (Some<string>, None) or (None, None) => new Ok<Option<string>>(current),
        };

    private static bool HasDrivePrefix(string path) =>
        path.Length >= 2 && path[1] == ':' && path[0] is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z');

    /// <summary>SARIF 2.1.0 §3.27.23: a suppression whose status is absent or "accepted" suppresses the result.</summary>
    private static bool IsSuppressed(SarifResult result)
    {
        foreach (var suppression in result.Suppressions)
        {
            var suppressed = suppression.Status switch
            {
                None => true,
                Some<string> s => s.Value == "accepted",
            };
            if (suppressed) return true;
        }
        return false;
    }

    private static Result<Finding, string> ToFinding(
        SarifResult result, string source, ImmutableDictionary<string, string> resolvedFileUris) =>
        result.RuleId switch
        {
            None => new Error<string>($"{source}: a result has no ruleId."),
            Some<string> someRule => ToFindingWithRule(result, someRule.Value, source, resolvedFileUris),
        };

    private static Result<Finding, string> ToFindingWithRule(
        SarifResult result, string ruleId, string source, ImmutableDictionary<string, string> resolvedFileUris)
    {
        var message = result.Message switch
        {
            Some<string> someMessage => someMessage.Value,
            None => ruleId,
        };
        var severity = result.Level switch
        {
            Some<string> { Value: "error" } => Severity.Error,
            Some<string> { Value: "note" or "none" } => Severity.Note,
            Some<string> or None => Severity.Warning,
        };

        if (result.Locations is not [var first, ..])
        {
            return new Error<string>($"{source}: result for {ruleId} has no location.");
        }
        if (!first.HasPhysicalLocation)
        {
            return new Error<string>($"{source}: result for {ruleId} has no physical location; the engine needs a file and line.");
        }
        return first.ArtifactUri switch
        {
            None => new Error<string>($"{source}: result for {ruleId} has no artifact URI."),
            Some<string> someUri => BuildFinding(ruleId, severity, message, first, someUri.Value, result.PartialFingerprints, resolvedFileUris),
        };
    }

    private static Result<Finding, string> BuildFinding(
        string ruleId,
        Severity severity,
        string message,
        SarifLocation first,
        string uri,
        ImmutableDictionary<string, string> partialFingerprints,
        ImmutableDictionary<string, string> resolvedFileUris)
    {
        var startLine = first.StartLine switch
        {
            Some<int> line => line.Value,
            None => 1,
        };
        var path = ResolveArtifactUri(uri, resolvedFileUris);
        var location = new SourceLocation(path, startLine, first.StartColumn, first.EndLine, first.EndColumn);

        Option<string> fingerprint;
        if (partialFingerprints.IsEmpty)
        {
            fingerprint = new None();
        }
        else
        {
            var parts = partialFingerprints
                .OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => $"{p.Key}={p.Value}")
                .ToImmutableArray();
            fingerprint = new Some<string>(string.Join(";", parts));
        }

        return new Ok<Finding>(new Finding(
            ruleId, severity, message, location, new None(), first.LogicalName, fingerprint, new None()));
    }

    private static string ResolveArtifactUri(string uri, ImmutableDictionary<string, string> resolvedFileUris) =>
        resolvedFileUris.TryGetValue(uri, out var resolved)
            ? resolved
            : NormalizePath(Uri.UnescapeDataString(uri));
}
