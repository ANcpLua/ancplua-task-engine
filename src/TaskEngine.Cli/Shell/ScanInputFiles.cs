using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ancplua.TaskEngine.Core.Import;
using Ancplua.TaskEngine.Core.Model;
using Fprog;

namespace Ancplua.TaskEngine.Import;

/// <summary>Filesystem and JSON adapter for reading scan reports and SARIF 2.1.0 files.</summary>
public static class ScanInputFiles
{
    public static Result<LoadedScan, string> ReadScanReport(string path) =>
        ReadInput(path) switch
        {
            Error<string> error => new Error<string>(error.Reason),
            Ok<(string Text, InputFile Input)> read => EngineJson.DeserializeScanReport(read.Value.Text, path) switch
            {
                Error<string> error => new Error<string>(error.Reason),
                Ok<ScanReport> report => ScanInputs.ValidateScanReport(report.Value, read.Value.Input, path),
            },
        };

    public static Result<LoadedScan, string> ReadSarif(string path, string? commitOverride, string? repositoryRoot = null) =>
        ReadInput(path) switch
        {
            Error<string> error => new Error<string>(error.Reason),
            Ok<(string Text, InputFile Input)> read => ParseSarifJson(read.Value.Text, path) switch
            {
                Error<string> error => new Error<string>(error.Reason),
                Ok<SarifLog> log => ResolveFileUris(log.Value, repositoryRoot) switch
                {
                    Error<string> error => new Error<string>(error.Reason),
                    Ok<ImmutableDictionary<string, string>> resolved => ScanInputs.MapSarif(
                        log.Value,
                        read.Value.Input,
                        path,
                        commitOverride is not null ? new Some<string>(commitOverride) : new None(),
                        resolved.Value),
                },
            },
        };

    private static Result<(string Text, InputFile Input), string> ReadInput(string path)
    {
        if (!File.Exists(path)) return new Error<string>($"Input file {path} does not exist.");
        var bytes = File.ReadAllBytes(path);
        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return new Error<string>($"{path}: input file is not valid UTF-8.");
        }
        return new Ok<(string, InputFile)>((text, new InputFile(Path.GetFileName(path), Convert.ToHexStringLower(SHA256.HashData(bytes)))));
    }

    private static Result<SarifLog, string> ParseSarifJson(string text, string path)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException e)
        {
            return new Error<string>($"{path}: {e.Message}");
        }

        using (document)
        {
            var root = document.RootElement;
            var version = ToOption(Optional(root, "version"));
            if (!root.TryGetProperty("runs", out var runsElement) || runsElement.ValueKind != JsonValueKind.Array)
            {
                return new Ok<SarifLog>(new SarifLog(version, []));
            }
            var runs = ImmutableArray.CreateBuilder<SarifRun>();
            foreach (var runElement in runsElement.EnumerateArray())
            {
                switch (ParseRun(runElement, path))
                {
                    case Ok<SarifRun> okRun:
                        runs.Add(okRun.Value);
                        break;
                    case Error<string> error:
                        return new Error<string>(error.Reason);
                }
            }
            return new Ok<SarifLog>(new SarifLog(version, runs.ToImmutable()));
        }
    }

    private static Result<SarifRun, string> ParseRun(JsonElement run, string path)
    {
        Option<ToolRef> tool = new None();
        if (run.ValueKind == JsonValueKind.Object
            && run.TryGetProperty("tool", out var toolElement) && toolElement.ValueKind == JsonValueKind.Object
            && toolElement.TryGetProperty("driver", out var driver) && driver.ValueKind == JsonValueKind.Object)
        {
            tool = new Some<ToolRef>(new ToolRef(
                NonEmpty(Optional(driver, "name")) ?? "unknown",
                NonEmpty(Optional(driver, "semanticVersion")) ?? NonEmpty(Optional(driver, "version")) ?? "unknown"));
        }

        Option<string> provenanceCommit = new None();
        if (run.ValueKind == JsonValueKind.Object
            && run.TryGetProperty("versionControlProvenance", out var provenance)
            && provenance.ValueKind == JsonValueKind.Array
            && provenance.GetArrayLength() > 0)
        {
            provenanceCommit = ToOption(Optional(provenance[0], "revisionId"));
        }

        var invocations = ImmutableArray.CreateBuilder<SarifInvocation>();
        if (run.ValueKind == JsonValueKind.Object
            && run.TryGetProperty("invocations", out var invArray)
            && invArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var invocation in invArray.EnumerateArray())
            {
                if (invocation.ValueKind != JsonValueKind.Object) continue;
                var ok = !(invocation.TryGetProperty("executionSuccessful", out var flag) && flag.ValueKind == JsonValueKind.False);
                var hasErr = HasErrorNotification(invocation, "toolExecutionNotifications")
                    || HasErrorNotification(invocation, "toolConfigurationNotifications");
                invocations.Add(new SarifInvocation(ok, hasErr));
            }
        }

        var results = ImmutableArray.CreateBuilder<SarifResult>();
        if (run.ValueKind == JsonValueKind.Object
            && run.TryGetProperty("results", out var resultsArray)
            && resultsArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var resultElement in resultsArray.EnumerateArray())
            {
                if (resultElement.ValueKind != JsonValueKind.Object) continue;
                switch (ParseResult(resultElement, path))
                {
                    case Ok<SarifResult> okResult:
                        results.Add(okResult.Value);
                        break;
                    case Error<string> error:
                        return new Error<string>(error.Reason);
                }
            }
        }

        return new Ok<SarifRun>(new SarifRun(tool, provenanceCommit, invocations.ToImmutable(), results.ToImmutable()));
    }

    private static Result<SarifResult, string> ParseResult(JsonElement result, string path)
    {
        var ruleId = Optional(result, "ruleId")
            ?? (result.TryGetProperty("rule", out var rule) ? Optional(rule, "id") : null);
        var kind = Optional(result, "kind");
        var level = Optional(result, "level");
        var message = result.TryGetProperty("message", out var msg) ? Optional(msg, "text") : null;

        var suppressions = ImmutableArray.CreateBuilder<SarifSuppression>();
        if (result.TryGetProperty("suppressions", out var supArray) && supArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var suppression in supArray.EnumerateArray())
            {
                if (suppression.ValueKind != JsonValueKind.Object) continue;
                suppressions.Add(new SarifSuppression(ToOption(Optional(suppression, "status"))));
            }
        }

        var locations = ImmutableArray.CreateBuilder<SarifLocation>();
        if (result.TryGetProperty("locations", out var locArray) && locArray.ValueKind == JsonValueKind.Array)
        {
            foreach (var loc in locArray.EnumerateArray())
            {
                switch (ParseLocation(loc, path))
                {
                    case Ok<SarifLocation> okLoc:
                        locations.Add(okLoc.Value);
                        break;
                    case Error<string> error:
                        return new Error<string>(error.Reason);
                }
            }
        }

        var fingerprints = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        if (result.TryGetProperty("partialFingerprints", out var prints) && prints.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in prints.EnumerateObject())
            {
                if (p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is { } val)
                {
                    fingerprints[p.Name] = val;
                }
            }
        }

        return new Ok<SarifResult>(new SarifResult(
            ToOption(ruleId),
            ToOption(kind),
            ToOption(level),
            ToOption(message),
            suppressions.ToImmutable(),
            locations.ToImmutable(),
            fingerprints.ToImmutable()));
    }

    private static Result<SarifLocation, string> ParseLocation(JsonElement loc, string path)
    {
        Option<string> logicalName = new None();
        if (loc.ValueKind == JsonValueKind.Object
            && loc.TryGetProperty("logicalLocations", out var logical)
            && logical.ValueKind == JsonValueKind.Array
            && logical.GetArrayLength() > 0)
        {
            logicalName = ToOption(Optional(logical[0], "fullyQualifiedName") ?? Optional(logical[0], "name"));
        }

        if (loc.ValueKind != JsonValueKind.Object
            || !loc.TryGetProperty("physicalLocation", out var physical) || physical.ValueKind != JsonValueKind.Object
            || !physical.TryGetProperty("artifactLocation", out var artifact) || artifact.ValueKind != JsonValueKind.Object)
        {
            return new Ok<SarifLocation>(new SarifLocation(false, new None(), new None(), new None(), new None(), new None(), logicalName));
        }

        var uri = ToOption(Optional(artifact, "uri"));
        physical.TryGetProperty("region", out var region);
        var startLine = OptionalInt(region, "startLine", path);
        if (startLine is not Ok<Option<int>> okStartLine) return new Error<string>(startLine is Error<string> e ? e.Reason : "");
        var startColumn = OptionalInt(region, "startColumn", path);
        if (startColumn is not Ok<Option<int>> okStartColumn) return new Error<string>(startColumn is Error<string> e ? e.Reason : "");
        var endLine = OptionalInt(region, "endLine", path);
        if (endLine is not Ok<Option<int>> okEndLine) return new Error<string>(endLine is Error<string> e ? e.Reason : "");
        var endColumn = OptionalInt(region, "endColumn", path);
        if (endColumn is not Ok<Option<int>> okEndColumn) return new Error<string>(endColumn is Error<string> e ? e.Reason : "");

        return new Ok<SarifLocation>(new SarifLocation(
            true,
            uri,
            okStartLine.Value,
            okStartColumn.Value,
            okEndLine.Value,
            okEndColumn.Value,
            logicalName));
    }

    private static Result<ImmutableDictionary<string, string>, string> ResolveFileUris(SarifLog log, string? repositoryRoot)
    {
        if (repositoryRoot is null)
        {
            return new Ok<ImmutableDictionary<string, string>>(ImmutableDictionary<string, string>.Empty);
        }
        IReadOnlyList<string> repoRoots;
        try
        {
            repoRoots = CandidateRoots(repositoryRoot);
        }
        catch (IOException e)
        {
            return new Error<string>($"Could not resolve symbolic links in {repositoryRoot}: {e.Message}");
        }

        var resolved = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (var run in log.Runs)
        {
            foreach (var result in run.Results)
            {
                if (result.Locations is not [var first, ..]) continue;
                switch (first.ArtifactUri)
                {
                    case Some<string> someUri when !resolved.ContainsKey(someUri.Value):
                        try
                        {
                            if (TryResolveArtifactUri(someUri.Value, repoRoots) is { } relative)
                            {
                                resolved[someUri.Value] = relative;
                            }
                        }
                        catch (IOException e)
                        {
                            return new Error<string>($"Could not resolve symbolic links in {someUri.Value}: {e.Message}");
                        }
                        break;
                    case Some<string> or None:
                        break;
                }
            }
        }
        return new Ok<ImmutableDictionary<string, string>>(resolved.ToImmutable());
    }

    private static string? TryResolveArtifactUri(string uri, IReadOnlyList<string> repoRoots)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
            || !parsed.IsFile
            || !string.IsNullOrEmpty(parsed.Host))
        {
            return null;
        }
        var candidates = CandidateRoots(parsed.LocalPath);
        foreach (var root in repoRoots)
        {
            foreach (var candidate in candidates)
            {
                var relative = ScanInputs.NormalizePath(Path.GetRelativePath(root, candidate));
                if (relative is not "." and not ".."
                    && !relative.StartsWith("../", StringComparison.Ordinal)
                    && !Path.IsPathRooted(relative)
                    && !relative.Contains(":/", StringComparison.Ordinal))
                {
                    return relative;
                }
            }
        }
        return null;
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

    private static bool HasErrorNotification(JsonElement invocation, string propertyName)
    {
        if (!invocation.TryGetProperty(propertyName, out var notifications) || notifications.ValueKind != JsonValueKind.Array)
        {
            return false;
        }
        foreach (var notification in notifications.EnumerateArray())
        {
            if (Optional(notification, "level") == "error") return true;
        }
        return false;
    }

    private static string? NonEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    private static string? Optional(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static Option<string> ToOption(string? value) => value is not null ? new Some<string>(value) : new None();

    private static Result<Option<int>, string> OptionalInt(JsonElement element, string name, string path)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(name, out var value))
        {
            return new Ok<Option<int>>(new None());
        }
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number))
        {
            return new Error<string>($"{path}: SARIF region.{name} must be an integer.");
        }
        return new Ok<Option<int>>(new Some<int>(number));
    }
}
