using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
using Ancplua.TaskEngine.Core.Canonical;
using Ancplua.TaskEngine.Core.Model;
using Ancplua.TaskEngine.Core.Rendering;
using Fprog;

namespace Ancplua.TaskEngine.Core.Import;

public sealed class LoadedScan(ScanReport report, ImmutableArray<InputFile> inputs)
{
    public ScanReport Report { get; } = report;
    public ImmutableArray<InputFile> Inputs { get; } = inputs;
}

public static partial class ScanInputs
{
    [GeneratedRegex("^[0-9a-f]{40}$", RegexOptions.CultureInvariant)]
    private static partial Regex CommitPattern();

    [GeneratedRegex("^[A-Za-z]:", RegexOptions.CultureInvariant)]
    private static partial Regex DrivePrefixPattern();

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
        return Validate(report, source).Map(ok => new LoadedScan(ok, [input]));
    }

    public static ImmutableArray<string> SarifArtifactUris(CanonicalValue root)
    {
        var uris = ImmutableArray.CreateBuilder<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var run in root.Arr("runs"))
        {
            foreach (var result in run.Arr("results"))
            {
                if (result.Arr("locations") is not [var first, ..]) continue;
                var uri = first.PropObj("physicalLocation")
                    .Bind(static p => p.PropObj("artifactLocation"))
                    .Bind(static a => a.Str("uri"));
                switch (uri)
                {
                    case Some<string> s when seen.Add(s.Value):
                        uris.Add(s.Value);
                        break;
                    case Some<string> or None:
                        break;
                }
            }
        }
        return uris.ToImmutable();
    }

    public static Result<LoadedScan, string> MapSarif(
        CanonicalValue root,
        InputFile input,
        string source,
        Option<string> commitOverride,
        ImmutableDictionary<string, string> resolvedFileUris)
    {
        var runs = root.Arr("runs");
        if (runs.IsEmpty)
        {
            return new Error<string>($"{source}: not a SARIF log with runs.");
        }
        var version = root.Str("version").Or("2.1.0");
        if (version != "2.1.0")
        {
            return new Error<string>($"{source}: SARIF version \"{version}\" is not supported (expected 2.1.0; for Roslyn pass ErrorLog=file.sarif,version=2.1).");
        }

        Option<ToolRef> tool = new None();
        var commit = commitOverride;
        var complete = true;
        var findings = ImmutableArray.CreateBuilder<Finding>();

        foreach (var run in runs)
        {
            var runToolOpt = run.PropObj("tool")
                .Bind(static t => t.PropObj("driver"))
                .Map(static d => new ToolRef(
                    NonEmpty(d.Str("name")).Or("unknown"),
                    NonEmpty(d.Str("semanticVersion")).Or(NonEmpty(d.Str("version")).Or("unknown"))));
            switch (MergeRunTool(tool, runToolOpt, source))
            {
                case Ok<ToolRef> okTool:
                    tool = new Some<ToolRef>(okTool.Value);
                    break;
                case Error<string> error:
                    return error;
            }

            var provenanceCommit = run.Arr("versionControlProvenance") is [var firstProv, ..]
                ? firstProv.Str("revisionId")
                : new None();
            switch (MergeRunCommit(commitOverride, commit, provenanceCommit, source))
            {
                case Ok<Option<string>> okCommit:
                    commit = okCommit.Value;
                    break;
                case Error<string> error:
                    return error;
            }

            foreach (var invocation in run.Arr("invocations"))
            {
                if (!invocation.Bool("executionSuccessful").Or(true)
                    || HasErrorNotification(invocation, "toolExecutionNotifications")
                    || HasErrorNotification(invocation, "toolConfigurationNotifications"))
                {
                    complete = false;
                }
            }

            foreach (var result in run.Arr("results"))
            {
                if (!result.IsObject() || result.Str("kind").Or("fail") != "fail" || IsSuppressed(result))
                {
                    continue;
                }
                switch (ToFinding(result, source, resolvedFileUris))
                {
                    case Ok<Finding> ok:
                        findings.Add(ok.Value);
                        break;
                    case Error<string> error:
                        return error;
                }
            }
        }

        return (commit, tool) switch
        {
            (None, Some<ToolRef>) or (None, None) => new Error<string>($"{source}: no commit in versionControlProvenance; pass --commit SHA."),
            (Some<string>, None) => new Error<string>($"{source}: not a SARIF log with runs."),
            (Some<string> someCommit, Some<ToolRef> someTool) =>
                Validate(new ScanReport(1, ScanReport.KindName, someTool.Value, someCommit.Value.ToLowerInvariant(), complete, findings.ToImmutable()), source)
                    .Map(ok => new LoadedScan(ok, [input])),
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
        if (!CommitPattern().IsMatch(report.Commit))
        {
            return new Error<string>($"{source}: commit must be 40 lowercase hex digits, not \"{report.Commit}\".");
        }

        for (var i = 0; i < report.Findings.Length; i++)
        {
            var f = report.Findings[i];
            var where = $"{source}: findings[{i.ToString(CultureInfo.InvariantCulture)}]";
            if (f is null) return new Error<string>($"{where}: finding must not be null.");
            if (string.IsNullOrWhiteSpace(f.RuleId)) return new Error<string>($"{where}: ruleId is empty.");
            if (f.RuleId.Length > 200) return new Error<string>($"{where}: ruleId exceeds 200 characters.");
            if (f.DefectKind.IsSome
                && (string.IsNullOrWhiteSpace(f.DefectKind.Or("")) || f.DefectKind.Or("").Length > 200))
            {
                return new Error<string>($"{where}: defectKind must be 1..200 non-whitespace characters.");
            }
            if (string.IsNullOrWhiteSpace(f.Message)) return new Error<string>($"{where}: message is empty.");
            if (string.IsNullOrWhiteSpace(f.Location.Path)) return new Error<string>($"{where}: location.path is empty.");
            if (f.Location.StartLine < 1) return new Error<string>($"{where}: location.startLine must be at least 1.");
            if (f.Location.StartColumn.Or(1) < 1) return new Error<string>($"{where}: location.startColumn must be at least 1.");
            if (f.Location.EndLine.Or(1) < 1) return new Error<string>($"{where}: location.endLine must be at least 1.");
            if (f.Location.EndColumn.Or(1) < 1) return new Error<string>($"{where}: location.endColumn must be at least 1.");

            var normalized = NormalizePath(f.Location.Path);
            if (normalized.Length == 0
                || normalized.StartsWith('/')
                || normalized == ".."
                || normalized.StartsWith("../", StringComparison.Ordinal)
                || normalized.Contains(":/", StringComparison.Ordinal)
                || DrivePrefixPattern().IsMatch(normalized))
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
        var stack = new List<string>();
        foreach (var part in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries))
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

    private static bool HasErrorNotification(CanonicalValue invocation, string prop) =>
        invocation.Arr(prop).Any(n => n.Str("level").Or("") == "error");

    private static bool IsSuppressed(CanonicalValue result) =>
        result.Arr("suppressions").Any(s => s.IsObject() && s.Str("status").Or("accepted") == "accepted");

    private static Result<Finding, string> ToFinding(
        CanonicalValue result, string source, ImmutableDictionary<string, string> resolvedFileUris) =>
        ReadRuleId(result, source)
            .Bind(ruleId => ReadMessage(result, source)
                .Bind(message => ToFindingWithMessage(result, ruleId, message.Or(ruleId), source, resolvedFileUris)));

    private static Result<string, string> ReadRuleId(CanonicalValue result, string source) =>
        result.ReadStr("ruleId", source).Bind(direct => direct switch
        {
            Some<string> ruleId => new Ok<string>(ruleId.Value),
            None => result.PropObj("rule")
                .OkOr($"{source}: a result has no ruleId.")
                .Bind(rule => rule.ReadStr("id", source)
                    .Bind(nested => nested.OkOr($"{source}: a result has no ruleId."))),
        });

    private static Result<Option<string>, string> ReadMessage(CanonicalValue result, string source) =>
        result.PropObj("message") switch
        {
            Some<CanonicalObject> m => m.Value.ReadStr("text", source),
            None => new Ok<Option<string>>(new None()),
        };

    private static Result<Finding, string> ToFindingWithMessage(
        CanonicalValue result, string ruleId, string message, string source, ImmutableDictionary<string, string> resolvedFileUris)
    {
        var severity = result.Str("level").Or("warning") switch
        {
            "error" => Severity.Error,
            "note" or "none" => Severity.Note,
            _ => Severity.Warning,
        };
        if (result.Arr("locations") is not [var first, ..])
        {
            return new Error<string>($"{source}: result for {ruleId} has no location.");
        }

        Option<string> anchor = first.Arr("logicalLocations") is [var logical, ..]
            ? logical.Str("fullyQualifiedName") switch
            {
                Some<string> fqn => new Some<string>(fqn.Value),
                None => logical.Str("name"),
            }
            : new None();

        return first.PropObj("physicalLocation")
            .Bind(static phys => phys.PropObj("artifactLocation").Map(art => (Phys: phys, Art: art)))
            .OkOr($"{source}: result for {ruleId} has no physical location; the engine needs a file and line.")
            .Bind(loc => loc.Art.ReadStr("uri", source)
                .Bind(uriOpt => uriOpt.OkOr($"{source}: result for {ruleId} has no artifact URI."))
                .Bind(uri => ParseRegion(loc.Phys.Prop("region").Or(CanonicalNull.Instance), source)
                    .Bind(region => BuildSarifFinding(result, ruleId, severity, message, uri, anchor, region, resolvedFileUris, source))));
    }

    private static Result<Finding, string> BuildSarifFinding(
        CanonicalValue result,
        string ruleId,
        Severity severity,
        string message,
        string uri,
        Option<string> anchor,
        (Option<int> SL, Option<int> SC, Option<int> EL, Option<int> EC) region,
        ImmutableDictionary<string, string> resolvedFileUris,
        string source)
    {
        var path = resolvedFileUris.TryGetValue(uri, out var resolved)
            ? resolved
            : NormalizePath(Uri.UnescapeDataString(uri));
        var location = new SourceLocation(path, region.SL.Or(1), region.SC, region.EL, region.EC);

        var fingerprintResult = result.PropObj("partialFingerprints") switch
        {
            Some<CanonicalObject> fp => FormatFingerprints(fp.Value.Properties, source),
            None => new Ok<Option<string>>(new None()),
        };
        return fingerprintResult.Map(fp => new Finding(ruleId, severity, message, location, new None(), anchor, fp, new None()));
    }

    private static Result<(Option<int>, Option<int>, Option<int>, Option<int>), string> ParseRegion(CanonicalValue region, string source) =>
        OptionalInt(region, "startLine", source)
            .Bind(sl => OptionalInt(region, "startColumn", source)
                .Bind(sc => OptionalInt(region, "endLine", source)
                    .Bind(el => OptionalInt(region, "endColumn", source)
                        .Map(ec => (sl, sc, el, ec)))));

    private static Result<Option<int>, string> OptionalInt(CanonicalValue region, string name, string source) =>
        region.Prop(name) switch
        {
            None => new Ok<Option<int>>(new None()),
            Some<CanonicalValue> v => v.Value.AsInt() switch
            {
                Some<long> n when n.Value is >= int.MinValue and <= int.MaxValue => new Ok<Option<int>>(new Some<int>((int)n.Value)),
                Some<long> or None => new Error<string>($"{source}: SARIF region.{name} must be an integer."),
            },
        };

    private static Result<Option<string>, string> FormatFingerprints(ImmutableDictionary<string, CanonicalValue> properties, string source)
    {
        var parts = ImmutableArray.CreateBuilder<string>();
        foreach (var (key, value) in properties.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (value.IsInvalidString())
            {
                return new Error<string>($"{source}: partialFingerprints.{key} contains an unpaired UTF-16 surrogate.");
            }
            switch (value.AsString())
            {
                case Some<string> s:
                    parts.Add($"{key}={s.Value}");
                    break;
                case None:
                    break;
            }
        }
        return new Ok<Option<string>>(parts.Count == 0 ? new None() : new Some<string>(string.Join(";", parts.ToImmutable())));
    }

    private static Option<string> NonEmpty(Option<string> value) => value switch
    {
        Some<string> s when !string.IsNullOrWhiteSpace(s.Value) => new Some<string>(s.Value),
        Some<string> or None => new None(),
    };
}
