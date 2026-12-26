using System.Collections.Immutable;
using Ancplua.TaskEngine.Core.Model;
using Fprog;

namespace Ancplua.TaskEngine.Core.Canonical;

/// <summary>
/// Every identity the engine derives, each a SHA-256 over a canonical JSON array whose first element
/// names its kind and version (docs/architecture.md, "Identity"). Bump the version prefix when the
/// fields or their meaning change.
/// </summary>
public static class Identity
{
    /// <summary>
    /// The scanner's name is part of the identity: two scanners that report the same rule id own two
    /// tasks, and neither can update or resolve the other's issue.
    /// </summary>
    public static Result<string, string> Task(
        string repositoryStableId, string scanner, string ruleId, string defectKind, string scopeKey) =>
        CanonicalJson.Hash(CanonicalJson.Array(
            CanonicalJson.Str("task:v1"), CanonicalJson.Str(repositoryStableId), CanonicalJson.Str(scanner),
            CanonicalJson.Str(ruleId), CanonicalJson.Str(defectKind), CanonicalJson.Str(scopeKey)));

    /// <summary>
    /// A finding's identity. With an anchor or a fingerprint, line numbers stay out, so moving code
    /// keeps the identity; without either, the start position is the only way to tell two findings
    /// apart. <paramref name="occurrence"/> separates findings that are otherwise identical, counted
    /// in location order.
    /// </summary>
    public static Result<string, string> Finding(
        string ruleId, string defectKind, string path, Option<string> anchor, Option<string> fingerprint, string message,
        int startLine, Option<int> startColumn, int occurrence)
    {
        var position = !anchor.IsSome() && !fingerprint.IsSome()
            ? CanonicalJson.Array(CanonicalJson.Int(startLine), CanonicalJson.OptionalInt(startColumn))
            : CanonicalNull.Instance;
        return CanonicalJson.Hash(CanonicalJson.Array(
            CanonicalJson.Str("finding:v1"), CanonicalJson.Str(ruleId), CanonicalJson.Str(defectKind), CanonicalJson.Str(path),
            CanonicalJson.OptionalString(anchor), CanonicalJson.OptionalString(fingerprint), CanonicalJson.Str(message),
            position, CanonicalJson.Int(occurrence)));
    }

    public static Result<string, string> Evidence(ImmutableArray<CanonicalValue> findingEntries) =>
        CanonicalJson.Hash(CanonicalJson.Array(CanonicalJson.Str("evidence:v1"), new CanonicalArray(findingEntries)));

    public static Result<string, string> Inputs(ImmutableArray<InputFile> inputs)
    {
        var entries = inputs
            .OrderBy(i => i.Name, StringComparer.Ordinal).ThenBy(i => i.Sha256, StringComparer.Ordinal)
            .Select(i => CanonicalJson.Array(CanonicalJson.Str(i.Name), CanonicalJson.Str(i.Sha256)))
            .ToImmutableArray();
        return CanonicalJson.Hash(CanonicalJson.Array(CanonicalJson.Str("inputs:v1"), new CanonicalArray(entries)));
    }

    public static Result<string, string> Run(
        string repositoryStableId, string commit, string inputManifestHash, string scanner, string configurationHash) =>
        CanonicalJson.Hash(CanonicalJson.Array(
            CanonicalJson.Str("run:v1"), CanonicalJson.Str(repositoryStableId), CanonicalJson.Str(commit),
            CanonicalJson.Str(inputManifestHash), CanonicalJson.Str(scanner), CanonicalJson.Str(configurationHash)));

    public static Result<string, string> Job(string taskId, string evidenceHash, string commit) =>
        CanonicalJson.Hash(CanonicalJson.Array(
            CanonicalJson.Str("job:v1"), CanonicalJson.Str(taskId), CanonicalJson.Str(evidenceHash), CanonicalJson.Str(commit)));

    /// <summary>The first 12 hex digits, for people; never used to look anything up on its own.</summary>
    public static string Short(string hash) => hash.Length >= 12 ? hash[..12] : hash;
}
