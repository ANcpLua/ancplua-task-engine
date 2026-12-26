using System.Collections.Immutable;
using Ancplua.TaskEngine.Core.Config;
using Ancplua.TaskEngine.Core.Discovery;
using Ancplua.TaskEngine.Core.GitHub;
using Ancplua.TaskEngine.Core.Import;
using Ancplua.TaskEngine.Core.Model;
using Fprog;

namespace Ancplua.TaskEngine.Tests;

/// <summary>Small builders for scans, configurations and issues, shared by the tests.</summary>
internal static class TestData
{
    public const string Commit = "0123456789abcdef0123456789abcdef01234567";
    public const string OtherCommit = "fedcba9876543210fedcba9876543210fedcba98";

    public static readonly RepositoryRef Repository = new("github.com", "example", "fixture-repo", 1);

    public static Option<string> Opt(string? value) => value is not null ? new Some<string>(value) : new None();

    public static Option<int> Opt(int? value) => value.HasValue ? new Some<int>(value.Value) : new None();

    public static EngineConfig Config(
        string grouping = EngineConfig.GroupByRule,
        bool reopenResolved = true,
        IReadOnlyDictionary<string, RuleConfig>? rules = null) =>
        new(1, Repository, grouping, new Some<PolicyConfig>(new PolicyConfig(reopenResolved)), "local", new None(),
            rules is not null
                ? new Some<ImmutableDictionary<string, RuleConfig>>(rules.ToImmutableDictionary(StringComparer.Ordinal))
                : new None());

    public static RuleConfig Rule(string? defectKind = null, string? title = null, IReadOnlyList<string>? acceptanceCriteria = null) =>
        new(Opt(defectKind), Opt(title), acceptanceCriteria is not null ? new Some<ImmutableArray<string>>([.. acceptanceCriteria]) : new None());

    public static Finding Finding(
        string ruleId = "FP0302",
        string path = "src/Stats.cs",
        int line = 42,
        string message = "Division by `count` is not proven safe.",
        string? anchor = "Fixture.Stats.Mean(int[])",
        string? fingerprint = null,
        string? scopeKey = null) =>
        new(ruleId, Severity.Warning, message, new SourceLocation(path, line, new Some<int>(5), new Some<int>(line), new Some<int>(20)),
            new None(), Opt(anchor), Opt(fingerprint), Opt(scopeKey));

    public static LoadedScan Scan(IReadOnlyList<Finding> findings, bool complete = true, string commit = Commit, string inputHash = "aa") =>
        new(new ScanReport(1, ScanReport.KindName, new ToolRef("fixture-analyzer", "1.0.0"), commit, complete, [.. findings]),
            [new InputFile("scan.json", inputHash.PadRight(64, '0'))]);

    public static ScanResult Build(IReadOnlyList<Finding> findings, bool complete = true, EngineConfig? config = null, string commit = Commit, string inputHash = "aa") =>
        Unwrap(TaskBuilder.Build(Scan(findings, complete, commit, inputHash), config ?? Config()));

    public static RemoteIssue Issue(long number, string? body, string state = "open", string? stateReason = null, params string[] labels) =>
        new(number, state, Opt(stateReason), $"Issue {number}", Opt(body), [.. labels]);

    public static T Unwrap<T>(Result<T, string> result) where T : notnull => result switch
    {
        Ok<T> ok => ok.Value,
        Error<string> error => throw new AssertFailedException(error.Reason),
    };

    public static string ExpectError<T>(Result<T, string> result) where T : notnull => result switch
    {
        Error<string> error => error.Reason,
        Ok<T> => throw new AssertFailedException("Expected an Error result, got Ok."),
    };

    /// <summary>The fixtures folder copied next to the test assembly.</summary>
    public static string Fixtures => Path.Combine(AppContext.BaseDirectory, "fixtures");
}
