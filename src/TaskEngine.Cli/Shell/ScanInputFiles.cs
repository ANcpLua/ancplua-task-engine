using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Ancplua.TaskEngine.Model;

namespace Ancplua.TaskEngine.Import;

/// <summary>Filesystem adapter for reading scan reports and resolving SARIF <c>file://</c> artifact URIs.</summary>
public static class ScanInputFiles
{
    public static LoadedScan ReadScanReport(string path)
    {
        var (text, input) = ReadInput(path);
        return ScanInputs.ParseScanReport(text, input, path);
    }

    public static LoadedScan ReadSarif(string path, string? commitOverride, string? repositoryRoot = null)
    {
        var (text, input) = ReadInput(path);
        var resolvedFileUris = repositoryRoot is null ? null : ResolveFileUris(text, repositoryRoot);
        return ScanInputs.ParseSarif(text, input, path, commitOverride, resolvedFileUris);
    }

    private static (string Text, InputFile Input) ReadInput(string path)
    {
        if (!File.Exists(path)) throw new EngineException($"Input file {path} does not exist.");
        var bytes = File.ReadAllBytes(path);
        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException e)
        {
            throw new EngineException($"{path}: input file is not valid UTF-8.", e);
        }
        return (text, new InputFile(Path.GetFileName(path), Convert.ToHexStringLower(SHA256.HashData(bytes))));
    }

    private static Dictionary<string, string>? ResolveFileUris(string text, string repositoryRoot)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            if (!root.TryGetProperty("runs", out var runs) || runs.ValueKind != JsonValueKind.Array) return null;
            var repoRoots = CandidateRoots(repositoryRoot);
            var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var run in runs.EnumerateArray())
            {
                if (run.ValueKind != JsonValueKind.Object
                    || !run.TryGetProperty("results", out var results)
                    || results.ValueKind != JsonValueKind.Array) continue;
                foreach (var result in results.EnumerateArray())
                {
                    if (result.ValueKind != JsonValueKind.Object
                        || !result.TryGetProperty("locations", out var locations)
                        || locations.ValueKind != JsonValueKind.Array
                        || locations.GetArrayLength() == 0) continue;
                    var first = locations[0];
                    if (first.ValueKind != JsonValueKind.Object
                        || !first.TryGetProperty("physicalLocation", out var physical) || physical.ValueKind != JsonValueKind.Object
                        || !physical.TryGetProperty("artifactLocation", out var artifact) || artifact.ValueKind != JsonValueKind.Object
                        || !artifact.TryGetProperty("uri", out var uriElement) || uriElement.ValueKind != JsonValueKind.String) continue;
                    var uri = uriElement.GetString();
                    if (uri is null || resolved.ContainsKey(uri)) continue;
                    if (TryResolveArtifactUri(uri, repoRoots) is { } relative)
                    {
                        resolved[uri] = relative;
                    }
                }
            }
            return resolved;
        }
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
        try
        {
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
        }
        catch (IOException e)
        {
            throw new EngineException($"Could not resolve symbolic links in {fullPath}: {e.Message}", e);
        }
        return Path.GetFullPath(current);
    }
}
