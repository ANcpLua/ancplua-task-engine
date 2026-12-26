using Ancplua.TaskEngine.Config;
using Ancplua.TaskEngine.Core.Config;
using Ancplua.TaskEngine.Core.GitHub;
using Ancplua.TaskEngine.Core.Model;
using Ancplua.TaskEngine.Core.Reconciliation;
using Ancplua.TaskEngine.Core.Rendering;
using Ancplua.TaskEngine.Core.State;
using Ancplua.TaskEngine.GitHub;
using Ancplua.TaskEngine.Import;
using Fprog;

namespace Ancplua.TaskEngine.Tests;

/// <summary>Regressions caught by the 316-case differential comparison against 7bb12d7.</summary>
[TestClass]
public sealed class RegressionTests
{
    private string tempDirectory = null!;

    [TestInitialize]
    public void Setup()
    {
        tempDirectory = Directory.CreateTempSubdirectory("task-engine-reg-").FullName;
    }

    [TestCleanup]
    public void Cleanup()
    {
        if (Directory.Exists(tempDirectory)) Directory.Delete(tempDirectory, recursive: true);
    }

    [TestMethod]
    public void Old_init_config_with_effectivePolicy_and_effectiveLabels_loads_cleanly()
    {
        var configDir = Path.Combine(tempDirectory, ".taskengine");
        Directory.CreateDirectory(configDir);
        File.WriteAllText(Path.Combine(configDir, "config.json"), """
            {
              "schemaVersion": 1,
              "repository": { "host": "github.com", "owner": "ANcpLua", "name": "demo", "id": 42 },
              "grouping": "rule",
              "policy": null,
              "writer": "local",
              "labels": null,
              "rules": null,
              "effectivePolicy": { "reopenResolved": true },
              "effectiveLabels": ["task-engine"]
            }
            """);

        var loaded = TestData.Unwrap(ConfigFiles.Load(tempDirectory));
        Assert.AreEqual(42, loaded.Repository.Id);
        Assert.AreSequenceEqual(["task-engine"], loaded.EffectiveLabels.ToList());

        // Truly unknown properties are still rejected.
        File.WriteAllText(Path.Combine(configDir, "config.json"), """
            {
              "schemaVersion": 1,
              "repository": { "host": "github.com", "owner": "ANcpLua", "name": "demo", "id": 42 },
              "extra": 1
            }
            """);
        var error = TestData.ExpectError(ConfigFiles.Load(tempDirectory));
        Assert.Contains("extra", error);
    }

    [TestMethod]
    public void Sarif_and_issue_lists_with_duplicate_keys_keep_last_value_without_crashing()
    {
        var sarifPath = Path.Combine(tempDirectory, "dup.sarif");
        File.WriteAllText(sarifPath, $$"""
            {
              "version": "2.1.0",
              "runs": [{
                "tool": { "driver": { "name": "tool", "version": "1.0" } },
                "versionControlProvenance": [{ "revisionId": "{{TestData.Commit}}" }],
                "results": [{
                  "ruleId": "R0",
                  "ruleId": "R1",
                  "level": "warning",
                  "message": { "text": "m" },
                  "properties": { "a": 1, "a": 2 },
                  "locations": [{ "physicalLocation": { "artifactLocation": { "uri": "src/a.cs" }, "region": { "startLine": 3 } } }]
                }]
              }]
            }
            """);
        var loaded = TestData.Unwrap(ScanInputFiles.ReadSarif(sarifPath, commitOverride: null));
        Assert.AreEqual("R1", Assert.ContainsSingle(loaded.Report.Findings).RuleId);

        const string issuesJson = """[{"number": 1, "state": "open", "title": "a", "title": "b", "user": {"a": 1, "a": 2}, "labels": []}]""";
        var issues = TestData.Unwrap(IssueJson.ParseList(issuesJson, "dup-issues"));
        Assert.AreEqual("b", Assert.ContainsSingle(issues).Title);
    }

    [TestMethod]
    public void Lone_surrogate_in_unread_sarif_or_issue_field_does_not_crash()
    {
        var sarifPath = Path.Combine(tempDirectory, "surrogate.sarif");
        File.WriteAllText(sarifPath, $$"""
            {
              "version": "2.1.0",
              "runs": [{
                "tool": { "driver": { "name": "tool", "version": "1.0" } },
                "versionControlProvenance": [{ "revisionId": "{{TestData.Commit}}" }],
                "results": [{
                  "ruleId": "R1",
                  "level": "warning",
                  "message": { "text": "m" },
                  "locations": [{
                    "physicalLocation": {
                      "artifactLocation": { "uri": "src/a.cs" },
                      "region": { "startLine": 3, "snippet": { "text": "\ud800x" } }
                    }
                  }]
                }]
              }]
            }
            """);
        var loaded = TestData.Unwrap(ScanInputFiles.ReadSarif(sarifPath, commitOverride: null));
        Assert.AreEqual("R1", Assert.ContainsSingle(loaded.Report.Findings).RuleId);

        const string issuesJson = """[{"number": 1, "state": "open", "title": "ok", "body": "b", "user": {"login": "\ud800"}, "labels": []}]""";
        var issues = TestData.Unwrap(IssueJson.ParseList(issuesJson, "surrogate-issues"));
        Assert.AreEqual("ok", Assert.ContainsSingle(issues).Title);
    }

    [TestMethod]
    public void Config_with_null_label_item_returns_validation_error_instead_of_throwing()
    {
        var configDir = Path.Combine(tempDirectory, ".taskengine");
        Directory.CreateDirectory(configDir);
        File.WriteAllText(Path.Combine(configDir, "config.json"), """
            {
              "schemaVersion": 1,
              "repository": { "host": "github.com", "owner": "ANcpLua", "name": "demo", "id": 42 },
              "labels": [null]
            }
            """);

        var error = TestData.ExpectError(ConfigFiles.Load(tempDirectory));
        Assert.Contains("labels", error);
    }

    [TestMethod]
    public void Journal_view_does_not_duplicate_pending_reopen_after_confirmed_resolve()
    {
        var t0 = DateTimeOffset.UnixEpoch;
        var entries = new[]
        {
            new JournalEntry("o1", "t1", OperationKind.Reopen, OperationState.Ambiguous, new Some<long>(5), new None(), t0),
            new JournalEntry("r", "t1", OperationKind.Resolve, OperationState.Confirmed, new Some<long>(5), new None(), t0.AddSeconds(1)),
            new JournalEntry("o2", "t1", OperationKind.Reopen, OperationState.Prepared, new Some<long>(5), new None(), t0.AddSeconds(2)),
        };

        var view = JournalView.From([.. entries]);

        var single = Assert.ContainsSingle(view.PendingReopens);
        Assert.AreEqual("o2", single.OpId);
    }

    [TestMethod]
    public void Enum_deserialization_rejects_wrong_case_in_scan_report_and_journal()
    {
        foreach (var badSeverity in new[] { "Error", "ERROR", "Warning" })
        {
            var reportPath = Path.Combine(tempDirectory, $"sev-{badSeverity}.json");
            File.WriteAllText(reportPath, $$"""
                {
                  "schemaVersion": 1,
                  "kind": "ancplua.scan-report",
                  "tool": { "name": "t", "version": "1.0" },
                  "commit": "{{TestData.Commit}}",
                  "complete": true,
                  "findings": [{ "ruleId": "R1", "severity": "{{badSeverity}}", "message": "m", "location": { "path": "src/a.cs", "startLine": 1 } }]
                }
                """);
            _ = TestData.ExpectError(ScanInputFiles.ReadScanReport(reportPath));
        }

        const string wrongCaseJournal = """{"opId":"a","taskId":"t","kind":"Create","state":"confirmed","issueNumber":1,"detail":null,"at":"2026-12-20T10:00:00+00:00"}""";
        Assert.IsTrue(EngineJson.TryDeserializeLine<JournalEntry>(wrongCaseJournal) is None);
    }

    [TestMethod]
    public void Journal_line_missing_issueNumber_is_ignored_as_unreadable()
    {
        const string missingIssueNumber = """{"opId":"a","taskId":"t","kind":"create","state":"confirmed","detail":null,"at":"2026-12-20T10:00:00+00:00"}""";
        Assert.IsTrue(EngineJson.TryDeserializeLine<JournalEntry>(missingIssueNumber) is None);
    }

    [TestMethod]
    public void Invalid_nested_scan_report_field_reports_json_path()
    {
        var reportPath = Path.Combine(tempDirectory, "bad-path.json");
        File.WriteAllText(reportPath, $$"""
            {
              "schemaVersion": 1,
              "kind": "ancplua.scan-report",
              "tool": { "name": "t", "version": "1.0" },
              "commit": "{{TestData.Commit}}",
              "complete": true,
              "findings": [{ "ruleId": "R1", "severity": 0, "message": "m", "location": { "path": "src/a.cs", "startLine": 1 } }]
            }
            """);
        var error = TestData.ExpectError(ScanInputFiles.ReadScanReport(reportPath));
        Assert.Contains("$.findings[0].severity", error);
    }

    [TestMethod]
    public void Journal_latest_preserves_first_appearance_order()
    {
        var t0 = DateTimeOffset.UnixEpoch;
        var entries = new[]
        {
            new JournalEntry("a", "t1", OperationKind.Create, OperationState.Prepared, new Some<long>(1), new None(), t0),
            new JournalEntry("b", "t2", OperationKind.Update, OperationState.Confirmed, new Some<long>(2), new None(), t0.AddSeconds(1)),
            new JournalEntry("a", "t1", OperationKind.Create, OperationState.Confirmed, new Some<long>(1), new None(), t0.AddSeconds(2)),
        };

        var latest = JournalView.Latest([.. entries]);

        Assert.AreSequenceEqual(new[] { "a", "b" }, latest.Select(e => e.OpId).ToList());
        Assert.AreEqual(OperationState.Confirmed, latest[0].State);
    }

    [TestMethod]
    public void RemoteIssue_is_open_only_for_lowercase_open()
    {
        var lower = new RemoteIssue(1, "open", new None(), "t", new None(), []);
        var upper = new RemoteIssue(2, "OPEN", new None(), "t", new None(), []);

        Assert.IsTrue(lower.IsOpen);
        Assert.IsFalse(upper.IsOpen);
    }

    [TestMethod]
    public void Journal_view_orders_interleaved_confirmations_by_last_entry_so_latest_resolve_allows_reopen()
    {
        var config = TestData.Config(reopenResolved: true);
        var scan = TestData.Build([TestData.Finding()], config: config);
        var task = Assert.ContainsSingle(scan.Tasks);
        var body = IssueBody.Create(task.TaskId, scan.Run.Tool.Name, task.EvidenceHash, TaskRenderer.IssueSection(scan, task));
        var closedIssue = TestData.Issue(5, body, state: "closed");
        var t0 = DateTimeOffset.UnixEpoch;
        var entries = new[]
        {
            new JournalEntry("r1", task.TaskId, OperationKind.Resolve, OperationState.Prepared, new Some<long>(5), new None(), t0),
            new JournalEntry("o1", task.TaskId, OperationKind.Reopen, OperationState.Prepared, new Some<long>(5), new None(), t0.AddSeconds(1)),
            new JournalEntry("o1", task.TaskId, OperationKind.Reopen, OperationState.Confirmed, new Some<long>(5), new None(), t0.AddSeconds(2)),
            new JournalEntry("r1", task.TaskId, OperationKind.Resolve, OperationState.Confirmed, new Some<long>(5), new None(), t0.AddSeconds(3)),
        };

        var view = JournalView.From([.. entries]);
        var plan = Reconciler.Plan(scan, config, [closedIssue], view, new PlanOptions());

        Assert.IsTrue(view.ResolvedByEngine.Contains(5));
        Assert.IsInstanceOfType<ReopenIssue>(Assert.ContainsSingle(plan.Operations));
    }

    [TestMethod]
    public void Journal_view_orders_interleaved_confirmations_by_last_entry_so_latest_reopen_blocks_reopen()
    {
        var config = TestData.Config(reopenResolved: true);
        var scan = TestData.Build([TestData.Finding()], config: config);
        var task = Assert.ContainsSingle(scan.Tasks);
        var body = IssueBody.Create(task.TaskId, scan.Run.Tool.Name, task.EvidenceHash, TaskRenderer.IssueSection(scan, task));
        var closedIssue = TestData.Issue(5, body, state: "closed");
        var t0 = DateTimeOffset.UnixEpoch;
        var entries = new[]
        {
            new JournalEntry("o1", task.TaskId, OperationKind.Reopen, OperationState.Ambiguous, new Some<long>(5), new None(), t0),
            new JournalEntry("r1", task.TaskId, OperationKind.Resolve, OperationState.Prepared, new Some<long>(5), new None(), t0.AddSeconds(1)),
            new JournalEntry("r1", task.TaskId, OperationKind.Resolve, OperationState.Confirmed, new Some<long>(5), new None(), t0.AddSeconds(2)),
            new JournalEntry("o1", task.TaskId, OperationKind.Reopen, OperationState.Confirmed, new Some<long>(5), new None(), t0.AddSeconds(3)),
        };

        var view = JournalView.From([.. entries]);
        var plan = Reconciler.Plan(scan, config, [closedIssue], view, new PlanOptions());

        Assert.IsFalse(view.ResolvedByEngine.Contains(5));
        Assert.IsInstanceOfType<ReportOnly>(Assert.ContainsSingle(plan.Operations));
    }

    [TestMethod]
    public void Computed_properties_other_than_engine_config_effective_fields_are_rejected_on_deserialization()
    {
        var repoWithStableId = TestData.ExpectError(EngineJson.Deserialize<RepositoryRef>(
            """{"host":"github.com","owner":"ANcpLua","name":"demo","id":1,"stableId":"github.com/1"}""",
            "repo-stableId"));
        Assert.Contains("stableId", repoWithStableId);

        var repoWithFullName = TestData.ExpectError(EngineJson.Deserialize<RepositoryRef>(
            """{"host":"github.com","owner":"ANcpLua","name":"demo","id":1,"fullName":"ANcpLua/demo"}""",
            "repo-fullName"));
        Assert.Contains("fullName", repoWithFullName);

        var taskWithShortId = TestData.ExpectError(EngineJson.Deserialize<TaskRecord>(
            """{"taskId":"t1","readableKey":"rk","ruleId":"R1","defectKind":"d","scopeKey":"s","title":"t","evidenceHash":"h","findings":[],"acceptanceCriteria":[],"shortId":"t1"}""",
            "task-shortId"));
        Assert.Contains("shortId", taskWithShortId);

        var issueWithIsOpen = TestData.ExpectError(EngineJson.Deserialize<RemoteIssue>(
            """{"number":1,"state":"open","stateReason":null,"title":"t","body":null,"labels":[],"isOpen":true}""",
            "issue-isOpen"));
        Assert.Contains("isOpen", issueWithIsOpen);

        var planWithHasWrites = TestData.ExpectError(EngineJson.Deserialize<Plan>(
            """{"runKey":"r","scanComplete":true,"operations":[],"hasWrites":false}""",
            "plan-hasWrites"));
        Assert.Contains("hasWrites", planWithHasWrites);

        var planWithNeedsAttention = TestData.ExpectError(EngineJson.Deserialize<Plan>(
            """{"runKey":"r","scanComplete":true,"operations":[],"needsAttention":false}""",
            "plan-needsAttention"));
        Assert.Contains("needsAttention", planWithNeedsAttention);

        var configJson = EngineJson.Serialize(TestData.Config());
        Assert.DoesNotContain("effectivePolicy", configJson);
        Assert.DoesNotContain("effectiveLabels", configJson);
    }

    [TestMethod]
    public void Direct_core_deserialization_preserves_null_element_missing_list_and_option_null_behavior()
    {
        var nullElementPath = Path.Combine(tempDirectory, "null-finding.json");
        File.WriteAllText(nullElementPath, $$"""
            {
              "schemaVersion": 1,
              "kind": "ancplua.scan-report",
              "tool": { "name": "t", "version": "1.0" },
              "commit": "{{TestData.Commit}}",
              "complete": true,
              "findings": [null]
            }
            """);
        var nullElementError = TestData.ExpectError(ScanInputFiles.ReadScanReport(nullElementPath));
        Assert.Contains("findings[0]", nullElementError);

        var missingListPath = Path.Combine(tempDirectory, "missing-findings.json");
        File.WriteAllText(missingListPath, $$"""
            {
              "schemaVersion": 1,
              "kind": "ancplua.scan-report",
              "tool": { "name": "t", "version": "1.0" },
              "commit": "{{TestData.Commit}}",
              "complete": true
            }
            """);
        var missingListError = TestData.ExpectError(ScanInputFiles.ReadScanReport(missingListPath));
        Assert.Contains("findings", missingListError);

        var nullListPath = Path.Combine(tempDirectory, "null-findings.json");
        File.WriteAllText(nullListPath, $$"""
            {
              "schemaVersion": 1,
              "kind": "ancplua.scan-report",
              "tool": { "name": "t", "version": "1.0" },
              "commit": "{{TestData.Commit}}",
              "complete": true,
              "findings": null
            }
            """);
        var nullListError = TestData.ExpectError(ScanInputFiles.ReadScanReport(nullListPath));
        Assert.Contains("$.findings", nullListError);

        var missingLabels = TestData.Unwrap(EngineJson.Deserialize<EngineConfig>(
            """{"schemaVersion":1,"repository":{"host":"github.com","owner":"ANcpLua","name":"demo","id":1}}""",
            "cfg-missing-labels"));
        var nullLabels = TestData.Unwrap(EngineJson.Deserialize<EngineConfig>(
            """{"schemaVersion":1,"repository":{"host":"github.com","owner":"ANcpLua","name":"demo","id":1},"labels":null}""",
            "cfg-null-labels"));
        Assert.IsFalse(missingLabels.Labels.IsSome);
        Assert.IsFalse(nullLabels.Labels.IsSome);
    }

    [TestMethod]
    public void Invalid_option_fields_preserve_outer_json_path()
    {
        var badStartColumnPath = Path.Combine(tempDirectory, "bad-start-column.json");
        File.WriteAllText(badStartColumnPath, $$"""
            {
              "schemaVersion": 1,
              "kind": "ancplua.scan-report",
              "tool": { "name": "t", "version": "1.0" },
              "commit": "{{TestData.Commit}}",
              "complete": true,
              "findings": [{ "ruleId": "R1", "severity": "error", "message": "m", "location": { "path": "src/a.cs", "startLine": 1, "startColumn": "3" } }]
            }
            """);
        var startColumnError = TestData.ExpectError(ScanInputFiles.ReadScanReport(badStartColumnPath));
        Assert.Contains("$.findings[0].location.startColumn", startColumnError);

        var badAnchorPath = Path.Combine(tempDirectory, "bad-anchor.json");
        File.WriteAllText(badAnchorPath, $$"""
            {
              "schemaVersion": 1,
              "kind": "ancplua.scan-report",
              "tool": { "name": "t", "version": "1.0" },
              "commit": "{{TestData.Commit}}",
              "complete": true,
              "findings": [{ "ruleId": "R1", "severity": "error", "message": "m", "location": { "path": "src/a.cs", "startLine": 1 }, "anchor": "\ud800" }]
            }
            """);
        var anchorError = TestData.ExpectError(ScanInputFiles.ReadScanReport(badAnchorPath));
        Assert.Contains("$.findings[0].anchor", anchorError);

        var configDir = Path.Combine(tempDirectory, ".taskengine");
        Directory.CreateDirectory(configDir);
        File.WriteAllText(Path.Combine(configDir, "config.json"), """
            {
              "schemaVersion": 1,
              "repository": { "host": "github.com", "owner": "ANcpLua", "name": "demo", "id": 42 },
              "labels": ["a", 5]
            }
            """);
        var labelsError = TestData.ExpectError(ConfigFiles.Load(tempDirectory));
        Assert.Contains("$.labels", labelsError);

        File.WriteAllText(Path.Combine(configDir, "config.json"), """
            {
              "schemaVersion": 1,
              "repository": { "host": "github.com", "owner": "ANcpLua", "name": "demo", "id": 42 },
              "policy": { "reopenResolved": "bad" }
            }
            """);
        var policyError = TestData.ExpectError(ConfigFiles.Load(tempDirectory));
        Assert.Contains("$.policy", policyError);

        File.WriteAllText(Path.Combine(configDir, "config.json"), """
            {
              "schemaVersion": 1,
              "repository": { "host": "github.com", "owner": "ANcpLua", "name": "demo", "id": 42 },
              "rules": { "R1": { "title": 5 } }
            }
            """);
        var rulesError = TestData.ExpectError(ConfigFiles.Load(tempDirectory));
        Assert.Contains("$.rules", rulesError);
    }
}
