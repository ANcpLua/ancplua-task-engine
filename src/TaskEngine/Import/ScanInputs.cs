using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ancplua.TaskEngine.Model;

namespace Ancplua.TaskEngine.Import;

/// <summary>A scan report and the input files it came from.</summary>
public sealed record LoadedScan(ScanReport Report, IReadOnlyList<InputFile> Inputs);

public static partial class ScanInputs
{
    [GeneratedRegex("^[0-9a-f]{40}$")]
    private static partial Regex CommitPattern();

    /// <summary>Reads the engine's own format (schemas/scan-report.schema.json).</summary>
    public static LoadedScan ReadScanReport(string path)
    {
        var (text, input) = ReadInput(path);
        var report = EngineJson.Deserialize<ScanReport>(text, path);
        if (report.SchemaVersion != 1) throw new EngineException($"{path}: schemaVersion {report.SchemaVersion} is not supported (expected 1).");
        if (report.Kind != ScanReport.KindName) throw new EngineException($"{path}: kind must be \"{ScanReport.KindName}\", not \"{report.Kind}\".");
        Validate(report, path);
        return new LoadedScan(report, [input]);
    }

    /// <summary>
    /// Maps SARIF 2.1.0 results to findings (docs/task-engine-spec.md, "SARIF 2.1.0"). Every run in the
    /// file becomes part of one scan; the scan is incomplete when any run reports a failed invocation
    /// or an error-level tool notification.
    /// </summary>
    public static LoadedScan ReadSarif(string path, string? commitOverride, string? repositoryRoot = null)
    {
        var (text, input) = ReadInput(path);
        using var document = ParseJson(text, path);
        var root = document.RootElement;
        if (!root.TryGetProperty("runs", out var runs) || runs.ValueKind != JsonValueKind.Array || runs.GetArrayLength() == 0)
        {
            throw new EngineException($"{path}: not a SARIF log with runs.");
        }
        var version = Optional(root, "version");
        if (version is not null && version != "2.1.0")
        {
            throw new EngineException($"{path}: SARIF version \"{version}\" is not supported (expected 2.1.0; for Roslyn pass ErrorLog=file.sarif,version=2.1).");
        }

        var repoRoots = repositoryRoot is null ? null : CandidateRoots(repositoryRoot);
        ToolRef? tool = null;
        string? commit = commitOverride;
        var complete = true;
        var findings = new List<Finding>();
        foreach (var run in runs.EnumerateArray())
        {
            if (!run.TryGetProperty("tool", out var toolElement) || toolElement.ValueKind != JsonValueKind.Object
                || !toolElement.TryGetProperty("driver", out var driver) || driver.ValueKind != JsonValueKind.Object)
            {
                throw new EngineException($"{path}: SARIF run is missing tool.driver (expected SARIF 2.1.0).");
            }
            var runTool = new ToolRef(
                Optional(driver, "name") ?? "unknown",
                Optional(driver, "semanticVersion") ?? Optional(driver, "version") ?? "unknown");
            if (tool is not null && tool != runTool)
            {
                throw new EngineException($"{path}: runs from different tools ({tool}, {runTool}); import one tool per scan.");
            }
            tool = runTool;

            if (commit is null && run.TryGetProperty("versionControlProvenance", out var provenance) && provenance.GetArrayLength() > 0)
            {
                commit = Optional(provenance[0], "revisionId");
            }
            complete &= RunCompleted(run);

            if (!run.TryGetProperty("results", out var results)) continue;
            foreach (var result in results.EnumerateArray())
            {
                if (IsSuppressed(result)) continue;
                findings.Add(ToFinding(result, path, repoRoots));
            }
        }

        if (commit is null) throw new EngineException($"{path}: no commit in versionControlProvenance; pass --commit SHA.");
        var report = new ScanReport(1, ScanReport.KindName, tool!, commit.ToLowerInvariant(), complete, findings);
        Validate(report, path);
        return new LoadedScan(report, [input]);
    }

    /// <summary>SARIF 2.1.0 §3.27.23: a suppression whose status is absent or "accepted" suppresses the result.</summary>
    private static bool IsSuppressed(JsonElement result)
    {
        if (!result.TryGetProperty("suppressions", out var suppressions) || suppressions.ValueKind != JsonValueKind.Array)
        {
            return false;
        }
        foreach (var suppression in suppressions.EnumerateArray())
        {
            if (suppression.ValueKind != JsonValueKind.Object) continue;
            var status = Optional(suppression, "status");
            if (status is null or "accepted") return true;
        }
        return false;
    }

    private static bool RunCompleted(JsonElement run)
    {
        if (!run.TryGetProperty("invocations", out var invocations)) return true;
        foreach (var invocation in invocations.EnumerateArray())
        {
            if (invocation.TryGetProperty("executionSuccessful", out var ok) && ok.ValueKind == JsonValueKind.False) return false;
            if (!invocation.TryGetProperty("toolExecutionNotifications", out var notifications)) continue;
            foreach (var notification in notifications.EnumerateArray())
            {
                if (Optional(notification, "level") == "error") return false;
            }
        }
        return true;
    }

    private static Finding ToFinding(JsonElement result, string path, IReadOnlyList<string>? repoRoots)
    {
        var ruleId = Optional(result, "ruleId")
            ?? (result.TryGetProperty("rule", out var rule) ? Optional(rule, "id") : null)
            ?? throw new EngineException($"{path}: a result has no ruleId.");
        var message = result.TryGetProperty("message", out var msg) ? Optional(msg, "text") : null;
        var severity = Optional(result, "level") switch
        {
            "error" => Severity.Error,
            "note" or "none" => Severity.Note,
            _ => Severity.Warning,
        };

        if (!result.TryGetProperty("locations", out var locations) || locations.GetArrayLength() == 0)
        {
            throw new EngineException($"{path}: result for {ruleId} has no location.");
        }
        var first = locations[0];
        if (!first.TryGetProperty("physicalLocation", out var physical) || !physical.TryGetProperty("artifactLocation", out var artifact))
        {
            throw new EngineException($"{path}: result for {ruleId} has no physical location; the engine needs a file and line.");
        }
        var uri = Optional(artifact, "uri")
            ?? throw new EngineException($"{path}: result for {ruleId} has no artifact URI.");
        physical.TryGetProperty("region", out var region);
        var location = new SourceLocation(
            ResolveArtifactUri(uri, repoRoots),
            OptionalInt(region, "startLine") ?? 1,
            OptionalInt(region, "startColumn"),
            OptionalInt(region, "endLine"),
            OptionalInt(region, "endColumn"));

        string? anchor = null;
        if (first.TryGetProperty("logicalLocations", out var logical) && logical.GetArrayLength() > 0)
        {
            anchor = Optional(logical[0], "fullyQualifiedName") ?? Optional(logical[0], "name");
        }

        string? fingerprint = null;
        if (result.TryGetProperty("partialFingerprints", out var prints) && prints.ValueKind == JsonValueKind.Object)
        {
            var parts = prints.EnumerateObject()
                .OrderBy(p => p.Name, StringComparer.Ordinal)
                .Select(p => $"{p.Name}={p.Value.GetString()}")
                .ToList();
            fingerprint = parts.Count == 0 ? null : string.Join(";", parts);
        }

        return new Finding(ruleId, severity, message ?? ruleId, location, Anchor: anchor, Fingerprint: fingerprint);
    }

    private static void Validate(ScanReport report, string path)
    {
        if (!CommitPattern().IsMatch(report.Commit)) throw new EngineException($"{path}: commit must be 40 lowercase hex digits, not \"{report.Commit}\".");
        for (var i = 0; i < report.Findings.Count; i++)
        {
            var f = report.Findings[i];
            var where = $"{path}: findings[{i}]";
            if (string.IsNullOrWhiteSpace(f.RuleId)) throw new EngineException($"{where}: ruleId is empty.");
            if (string.IsNullOrWhiteSpace(f.Message)) throw new EngineException($"{where}: message is empty.");
            if (string.IsNullOrWhiteSpace(f.Location.Path)) throw new EngineException($"{where}: location.path is empty.");
            if (f.Location.StartLine < 1) throw new EngineException($"{where}: location.startLine must be at least 1.");
            if (f.Location.Path.StartsWith('/') || f.Location.Path.Contains(":/", StringComparison.Ordinal))
            {
                throw new EngineException($"{where}: location.path must be relative to the repository root, not \"{f.Location.Path}\".");
            }
        }
    }

    private static string ResolveArtifactUri(string uri, IReadOnlyList<string>? repoRoots)
    {
        if (repoRoots is not null
            && Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
            && parsed.IsFile
            && string.IsNullOrEmpty(parsed.Host))
        {
            var candidates = CandidateRoots(parsed.LocalPath);
            foreach (var root in repoRoots)
            {
                foreach (var candidate in candidates)
                {
                    var relative = NormalizePath(Path.GetRelativePath(root, candidate));
                    if (relative is not "." and not ".."
                        && !relative.StartsWith("../", StringComparison.Ordinal)
                        && !Path.IsPathRooted(relative)
                        && !relative.Contains(":/", StringComparison.Ordinal))
                    {
                        return relative;
                    }
                }
            }
        }
        return NormalizePath(Uri.UnescapeDataString(uri));
    }

    private static List<string> CandidateRoots(string path)
    {
        var full = Path.GetFullPath(path);
        var resolved = ResolveSymlinks(full);
        return string.Equals(full, resolved, StringComparison.Ordinal) ? [full] : [full, resolved];
    }

    private static string ResolveSymlinks(string fullPath)
    {
        var root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root)) return fullPath;
        var current = root;
        var segments = fullPath[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar],
            StringSplitOptions.RemoveEmptyEntries);
        foreach (var segment in segments)
        {
            var next = Path.Combine(current, segment);
            if (Directory.Exists(next))
            {
                var target = new DirectoryInfo(next).ResolveLinkTarget(returnFinalTarget: true);
                current = target?.FullName ?? next;
            }
            else if (File.Exists(next))
            {
                var target = new FileInfo(next).ResolveLinkTarget(returnFinalTarget: true);
                current = target?.FullName ?? next;
            }
            else
            {
                current = next;
            }
        }
        return Path.GetFullPath(current);
    }

    internal static string NormalizePath(string path)
    {
        var normalized = path.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal)) normalized = normalized[2..];
        return normalized;
    }

    private static (string Text, InputFile Input) ReadInput(string path)
    {
        if (!File.Exists(path)) throw new EngineException($"Input file {path} does not exist.");
        var bytes = File.ReadAllBytes(path);
        var text = new System.Text.UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        return (text, new InputFile(Path.GetFileName(path), Convert.ToHexStringLower(SHA256.HashData(bytes))));
    }

    private static JsonDocument ParseJson(string text, string path)
    {
        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException e)
        {
            throw new EngineException($"{path}: {e.Message}", e);
        }
    }

    private static string? Optional(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? OptionalInt(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number
            ? value.GetInt32()
            : null;
}
