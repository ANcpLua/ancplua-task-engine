namespace Ancplua.TaskEngine.Canonical;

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
    public static string Task(string repositoryStableId, string scanner, string ruleId, string defectKind, string scopeKey) =>
        CanonicalJson.Hash(new object?[] { "task:v1", repositoryStableId, scanner, ruleId, defectKind, scopeKey });

    /// <summary>
    /// A finding's identity. With an anchor or a fingerprint, line numbers stay out, so moving code
    /// keeps the identity; without either, the start position is the only way to tell two findings
    /// apart. <paramref name="occurrence"/> separates findings that are otherwise identical, counted
    /// in location order.
    /// </summary>
    public static string Finding(
        string ruleId, string defectKind, string path, string? anchor, string? fingerprint, string message,
        int startLine, int? startColumn, int occurrence)
    {
        object? position = anchor is null && fingerprint is null ? new object?[] { startLine, startColumn } : null;
        return CanonicalJson.Hash(new object?[]
        {
            "finding:v1", ruleId, defectKind, path, anchor, fingerprint, message, position, occurrence,
        });
    }

    public static string Evidence(IEnumerable<object?[]> findingEntries) =>
        CanonicalJson.Hash(new object?[] { "evidence:v1", findingEntries.ToList() });

    public static string Inputs(IEnumerable<(string Name, string Sha256)> inputs) =>
        CanonicalJson.Hash(new object?[]
        {
            "inputs:v1",
            inputs.OrderBy(i => i.Name, StringComparer.Ordinal).ThenBy(i => i.Sha256, StringComparer.Ordinal)
                .Select(i => new object?[] { i.Name, i.Sha256 }).ToList(),
        });

    public static string Run(string repositoryStableId, string commit, string inputManifestHash, string scanner, string configurationHash) =>
        CanonicalJson.Hash(new object?[] { "run:v1", repositoryStableId, commit, inputManifestHash, scanner, configurationHash });

    public static string Job(string taskId, string evidenceHash, string commit) =>
        CanonicalJson.Hash(new object?[] { "job:v1", taskId, evidenceHash, commit });

    /// <summary>The first 12 hex digits, for people; never used to look anything up on its own.</summary>
    public static string Short(string hash) => hash[..12];
}
