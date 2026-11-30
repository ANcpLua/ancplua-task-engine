using System.Text;
using Ancplua.TaskEngine.Canonical;
using Ancplua.TaskEngine.Config;
using Ancplua.TaskEngine.Rendering;

namespace Ancplua.TaskEngine.Tests;

[TestClass]
public sealed class CanonicalJsonTests
{
    // Expected bytes are written out by hand from the rules in docs/architecture.md; the hashes were
    // computed independently with Python's hashlib over these exact bytes (2026-11-30).
    [TestMethod]
    public void Array_vector_matches_independent_hash()
    {
        object?[] value = ["task:v1", "github.com/1", "FP0302", "unsafe-guard-acceptance", ""];

        Assert.AreEqual("""["task:v1","github.com/1","FP0302","unsafe-guard-acceptance",""]""", Encoding.UTF8.GetString(CanonicalJson.Encode(value)));
        Assert.AreEqual("f1b5165a4840686dce7f46da2a8040bb0265d370a8b678c9f0eccfbc227b433a", CanonicalJson.Hash(value));
    }

    [TestMethod]
    public void Object_keys_sort_by_utf16_code_units_and_strings_escape_only_what_json_requires()
    {
        var value = new Dictionary<string, object?>
        {
            ["b"] = "x\"\\\u0001\né😀",
            ["😀"] = "emoji key",
            ["a"] = new object?[] { true, null, -7L },
            ["é"] = false,
            ["Z"] = 1,
        };

        Assert.AreEqual(
            "{\"Z\":1,\"a\":[true,null,-7],\"b\":\"x\\\"\\\\\\u0001\\u000aé😀\",\"é\":false,\"😀\":\"emoji key\"}",
            Encoding.UTF8.GetString(CanonicalJson.Encode(value)));
        Assert.AreEqual("ca1aa35d146c2531798444e7902307a1940c0361c76f1a02adee910b9dfcdb5f", CanonicalJson.Hash(value));
    }

    [TestMethod]
    public void Floating_point_values_are_rejected()
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse("""{"x":1.5}""");

        Assert.Throws<FormatException>(() => CanonicalJson.FromNode(node));
    }

    [TestMethod]
    public void Lone_surrogates_are_rejected()
    {
        object?[] value = ["\ud83d"];

        Assert.Throws<System.Text.EncoderFallbackException>(() => CanonicalJson.Encode(value));
    }
}

[TestClass]
public sealed class TaskIdentityTests
{
    [TestMethod]
    public void Replaying_the_same_input_gives_the_same_identities_and_bytes()
    {
        var findings = new[] { TestData.Finding(), TestData.Finding(line: 50, message: "Other guard.") };

        var first = TestData.Build(findings);
        var second = TestData.Build(findings);

        Assert.AreEqual(first.Run.RunKey, second.Run.RunKey);
        Assert.AreEqual(EngineJson.Serialize(TaskRenderer.Export(first, first.Tasks)), EngineJson.Serialize(TaskRenderer.Export(second, second.Tasks)));
    }

    [TestMethod]
    public void A_configured_title_does_not_change_the_task_id()
    {
        var findings = new[] { TestData.Finding() };
        var titled = TestData.Config(rules: new Dictionary<string, RuleConfig> { ["FP0302"] = new(Title: "A better title") });

        var plain = Assert.ContainsSingle(TestData.Build(findings).Tasks);
        var renamed = Assert.ContainsSingle(TestData.Build(findings, config: titled).Tasks);

        Assert.AreEqual("A better title", renamed.Title);
        Assert.AreNotEqual(plain.Title, renamed.Title);
        Assert.AreEqual(plain.TaskId, renamed.TaskId);
    }

    [TestMethod]
    public void Moving_lines_keeps_anchored_finding_ids_and_changes_the_evidence()
    {
        var before = Assert.ContainsSingle(TestData.Build([TestData.Finding(line: 42)]).Tasks);
        var after = Assert.ContainsSingle(TestData.Build([TestData.Finding(line: 57)]).Tasks);

        Assert.AreEqual(before.TaskId, after.TaskId);
        Assert.AreEqual(before.Findings[0].FindingId, after.Findings[0].FindingId);
        Assert.AreNotEqual(before.EvidenceHash, after.EvidenceHash);
    }

    [TestMethod]
    public void Without_anchor_or_fingerprint_the_line_is_part_of_the_finding_id()
    {
        var before = Assert.ContainsSingle(TestData.Build([TestData.Finding(line: 42, anchor: null)]).Tasks);
        var after = Assert.ContainsSingle(TestData.Build([TestData.Finding(line: 57, anchor: null)]).Tasks);

        Assert.AreEqual(before.TaskId, after.TaskId);
        Assert.AreNotEqual(before.Findings[0].FindingId, after.Findings[0].FindingId);
    }

    [TestMethod]
    public void Identical_findings_in_one_member_get_distinct_ids_by_occurrence()
    {
        var task = Assert.ContainsSingle(TestData.Build([TestData.Finding(line: 10), TestData.Finding(line: 12)]).Tasks);

        Assert.HasCount(2, task.Findings);
        Assert.AreAllDistinct(task.Findings.Select(f => f.FindingId).ToList());
    }

    [TestMethod]
    public void A_scope_key_or_file_grouping_separates_tasks()
    {
        var findings = new[] { TestData.Finding(path: "src/A.cs"), TestData.Finding(path: "src/B.cs") };

        var byRule = TestData.Build(findings);
        var byFile = TestData.Build(findings, config: TestData.Config(grouping: EngineConfig.GroupByFile));
        var scoped = TestData.Build([TestData.Finding(scopeKey: "left"), TestData.Finding(scopeKey: "right")]);

        Assert.HasCount(1, byRule.Tasks);
        Assert.HasCount(2, byFile.Tasks);
        Assert.HasCount(2, scoped.Tasks);
        Assert.AreAllDistinct(byFile.Tasks.Select(t => t.TaskId).Append(byRule.Tasks[0].TaskId).ToList());
    }

    [TestMethod]
    public void A_different_commit_or_input_gives_a_new_run_key_and_keeps_the_task_id()
    {
        var findings = new[] { TestData.Finding() };

        var baseline = TestData.Build(findings);
        var otherCommit = TestData.Build(findings, commit: TestData.OtherCommit);
        var otherInput = TestData.Build(findings, inputHash: "bb");

        Assert.AreNotEqual(baseline.Run.RunKey, otherCommit.Run.RunKey);
        Assert.AreNotEqual(baseline.Run.RunKey, otherInput.Run.RunKey);
        Assert.AreEqual(baseline.Tasks[0].TaskId, otherCommit.Tasks[0].TaskId);
    }

    [TestMethod]
    public void The_order_a_scanner_emits_findings_in_changes_nothing()
    {
        var a = TestData.Finding(line: 10, anchor: null) with { Severity = Model.Severity.Error, Location = new Model.SourceLocation("src/A.cs", 10, 5, 10, 20) };
        var b = TestData.Finding(line: 10, anchor: null) with { Severity = Model.Severity.Warning, Location = new Model.SourceLocation("src/A.cs", 10, 5, 11, 2) };

        var forward = Assert.ContainsSingle(TestData.Build([a, b]).Tasks);
        var backward = Assert.ContainsSingle(TestData.Build([b, a]).Tasks);

        Assert.AreEqual(forward.EvidenceHash, backward.EvidenceHash);
        Assert.AreSequenceEqual(forward.Findings.Select(f => f.FindingId).ToList(), backward.Findings.Select(f => f.FindingId).ToList());
    }

    [TestMethod]
    public void Two_scanners_reporting_the_same_rule_own_two_tasks()
    {
        var findings = new[] { TestData.Finding(ruleId: "CA2000") };
        var first = TestData.Scan(findings);
        var second = first with { Report = first.Report with { Tool = new Model.ToolRef("another-analyzer", "1.0.0") } };

        var a = Assert.ContainsSingle(Discovery.TaskBuilder.Build(first, TestData.Config()).Tasks);
        var b = Assert.ContainsSingle(Discovery.TaskBuilder.Build(second, TestData.Config()).Tasks);

        Assert.AreNotEqual(a.TaskId, b.TaskId);
    }

    [TestMethod]
    public void A_renamed_repository_keeps_its_task_ids()
    {
        var renamed = TestData.Config() with { Repository = TestData.Repository with { Owner = "new-owner", Name = "new-name" } };

        var before = Assert.ContainsSingle(TestData.Build([TestData.Finding()]).Tasks);
        var after = Assert.ContainsSingle(TestData.Build([TestData.Finding()], config: renamed).Tasks);

        Assert.AreEqual(before.TaskId, after.TaskId);
        Assert.AreNotEqual(before.ReadableKey, after.ReadableKey);
    }
}
