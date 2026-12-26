using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Ancplua.TaskEngine.Core.Canonical;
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
            Ok<(string Text, InputFile Input)> read => EngineJson.Deserialize<ScanReport>(read.Value.Text, path) switch
            {
                Error<string> error => new Error<string>(error.Reason),
                Ok<ScanReport> report => ScanInputs.ValidateScanReport(report.Value, read.Value.Input, path),
            },
        };

    public static Result<LoadedScan, string> ReadSarif(string path, string? commitOverride, string? repositoryRoot = null) =>
        ReadInput(path) switch
        {
            Error<string> error => new Error<string>(error.Reason),
            Ok<(string Text, InputFile Input)> read => EngineJson.ParseTree(read.Value.Text, path) switch
            {
                Error<string> error => new Error<string>(error.Reason),
                Ok<CanonicalValue> tree => ResolveFileUris(ScanInputs.SarifArtifactUris(tree.Value), repositoryRoot) switch
                {
                    Error<string> error => new Error<string>(error.Reason),
                    Ok<ImmutableDictionary<string, string>> resolved => ScanInputs.MapSarif(
                        tree.Value, read.Value.Input, path,
                        commitOverride is not null ? new Some<string>(commitOverride) : new None(),
                        resolved.Value),
                },
            },
        };

    private static Result<(string Text, InputFile Input), string> ReadInput(string path)
    {
        if (!File.Exists(path)) return new Error<string>($"Input file {path} does not exist.");
        var bytes = File.ReadAllBytes(path);
        try
        {
            var text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
            return new Ok<(string, InputFile)>((text, new InputFile(Path.GetFileName(path), Convert.ToHexStringLower(SHA256.HashData(bytes)))));
        }
        catch (DecoderFallbackException)
        {
            return new Error<string>($"{path}: input file is not valid UTF-8.");
        }
    }

    private static Result<ImmutableDictionary<string, string>, string> ResolveFileUris(ImmutableArray<string> uris, string? repositoryRoot)
    {
        if (repositoryRoot is null || uris.IsEmpty)
            return new Ok<ImmutableDictionary<string, string>>(ImmutableDictionary<string, string>.Empty);
        IReadOnlyList<string> repoRoots;
        try { repoRoots = CandidateRoots(repositoryRoot); }
        catch (IOException e) { return new Error<string>($"Could not resolve symbolic links in {repositoryRoot}: {e.Message}"); }

        var resolved = ImmutableDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        foreach (var uri in uris)
        {
            try
            {
                if (TryResolveArtifactUri(uri, repoRoots) is { } relative) resolved[uri] = relative;
            }
            catch (IOException e) { return new Error<string>($"Could not resolve symbolic links in {uri}: {e.Message}"); }
        }
        return new Ok<ImmutableDictionary<string, string>>(resolved.ToImmutable());
    }

    private static string? TryResolveArtifactUri(string uri, IReadOnlyList<string> repoRoots)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var parsed) || !parsed.IsFile || !string.IsNullOrEmpty(parsed.Host))
            return null;
        var candidates = CandidateRoots(parsed.LocalPath);
        foreach (var root in repoRoots)
        {
            foreach (var candidate in candidates)
            {
                var relative = ScanInputs.NormalizePath(Path.GetRelativePath(root, candidate));
                if (relative is not "." and not ".." && !relative.StartsWith("../", StringComparison.Ordinal)
                    && !Path.IsPathRooted(relative) && !relative.Contains(":/", StringComparison.Ordinal))
                    return relative;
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
        foreach (var segment in fullPath[root.Length..].Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Path.Combine(current, segment);
            FileSystemInfo? info = Directory.Exists(next) ? new DirectoryInfo(next) : File.Exists(next) ? new FileInfo(next) : null;
            current = info?.ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? next;
        }
        return Path.GetFullPath(current);
    }
}
