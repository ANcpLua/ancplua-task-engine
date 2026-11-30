using Ancplua.TaskEngine.Config;
using Ancplua.TaskEngine.Discovery;
using Ancplua.TaskEngine.GitHub;
using Ancplua.TaskEngine.Import;
using Ancplua.TaskEngine.Model;

namespace Ancplua.TaskEngine.Tests;

/// <summary>Small builders for scans, configurations and issues, shared by the tests.</summary>
internal static class TestData
{
    public const string Commit = "0123456789abcdef0123456789abcdef01234567";
    public const string OtherCommit = "fedcba9876543210fedcba9876543210fedcba98";

    public static readonly RepositoryRef Repository = new("github.com", "example", "fixture-repo", 1);

    public static EngineConfig Config(
        string grouping = EngineConfig.GroupByRule,
        bool reopenResolved = true,
        IReadOnlyDictionary<string, RuleConfig>? rules = null) =>
        new(1, Repository, grouping, new PolicyConfig(reopenResolved), "local", null, rules);

    public static Finding Finding(
        string ruleId = "FP0302",
        string path = "src/Stats.cs",
        int line = 42,
        string message = "Division by `count` is not proven safe.",
        string? anchor = "Fixture.Stats.Mean(int[])",
        string? fingerprint = null,
        string? scopeKey = null) =>
        new(ruleId, Severity.Warning, message, new SourceLocation(path, line, 5, line, 20), Anchor: anchor, Fingerprint: fingerprint, ScopeKey: scopeKey);

    public static LoadedScan Scan(IReadOnlyList<Finding> findings, bool complete = true, string commit = Commit, string inputHash = "aa") =>
        new(new ScanReport(1, ScanReport.KindName, new ToolRef("fixture-analyzer", "1.0.0"), commit, complete, findings),
            [new InputFile("scan.json", inputHash.PadRight(64, '0'))]);

    public static ScanResult Build(IReadOnlyList<Finding> findings, bool complete = true, EngineConfig? config = null, string commit = Commit, string inputHash = "aa") =>
        TaskBuilder.Build(Scan(findings, complete, commit, inputHash), config ?? Config());

    public static RemoteIssue Issue(long number, string? body, string state = "open", string? stateReason = null, params string[] labels) =>
        new(number, state, stateReason, $"Issue {number}", body, labels);

    /// <summary>The fixtures folder copied next to the test assembly.</summary>
    public static string Fixtures => Path.Combine(AppContext.BaseDirectory, "fixtures");
}
