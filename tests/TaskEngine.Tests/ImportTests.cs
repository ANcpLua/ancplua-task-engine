using Ancplua.TaskEngine.Core.Import;
using Ancplua.TaskEngine.Core.Model;
using Ancplua.TaskEngine.Import;
using Fprog;

namespace Ancplua.TaskEngine.Tests;

[TestClass]
public sealed class ImportTests
{
    private string directory = "";

    [TestInitialize]
    public void Initialize() => directory = Directory.CreateTempSubdirectory("task-engine-import-").FullName;

    [TestCleanup]
    public void Cleanup() => Directory.Delete(directory, recursive: true);

    private string Write(string name, string content)
    {
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, content);
        return path;
    }

    private const string Sarif = """
        {
          "version": "2.1.0",
          "runs": [{
            "tool": { "driver": { "name": "fixture-analyzer", "semanticVersion": "2.3.4" } },
            "versionControlProvenance": [{ "repositoryUri": "https://github.com/example/fixture-repo", "revisionId": "0123456789ABCDEF0123456789abcdef01234567" }],
            "invocations": [{ "executionSuccessful": true }],
            "results": [{
              "ruleId": "FP0302",
              "level": "error",
              "message": { "text": "Guard proves nothing." },
              "locations": [{
                "physicalLocation": { "artifactLocation": { "uri": "./src/Gr%C3%B6%C3%9Fe.cs" }, "region": { "startLine": 7, "startColumn": 3 } },
                "logicalLocations": [{ "fullyQualifiedName": "Fixture.Größe.At(int)" }]
              }],
              "partialFingerprints": { "b": "2", "a": "1" }
            }]
          }]
        }
        """;

    [TestMethod]
    public void Sarif_results_become_findings_with_anchor_and_fingerprint()
    {
        var scan = TestData.Unwrap(ScanInputFiles.ReadSarif(Write("scan.sarif", Sarif), commitOverride: null));

        var finding = Assert.ContainsSingle(scan.Report.Findings);
        Assert.AreEqual("0123456789abcdef0123456789abcdef01234567", scan.Report.Commit);
        Assert.AreEqual(new ToolRef("fixture-analyzer", "2.3.4"), scan.Report.Tool);
        Assert.IsTrue(scan.Report.Complete);
        Assert.AreEqual(Severity.Error, finding.Severity);
        Assert.AreEqual("src/Größe.cs", finding.Location.Path);
        Assert.AreEqual(new Some<string>("Fixture.Größe.At(int)"), finding.Anchor);
        Assert.AreEqual(new Some<string>("a=1;b=2"), finding.Fingerprint);
    }

    [TestMethod]
    public void A_sarif_result_without_a_file_is_reported_not_thrown_as_a_crash()
    {
        const string physical = "\"physicalLocation\": { \"artifactLocation\": { \"uri\": \"./src/Gr%C3%B6%C3%9Fe.cs\" }, \"region\": { \"startLine\": 7, \"startColumn\": 3 } },";
        Assert.Contains(physical, Sarif);
        var noFile = Sarif.Replace(physical, "", StringComparison.Ordinal);

        var error = TestData.ExpectError(ScanInputFiles.ReadSarif(Write("nofile.sarif", noFile), commitOverride: null));

        Assert.Contains("no physical location", error);
    }

    [TestMethod]
    public void A_failed_sarif_invocation_makes_the_scan_incomplete()
    {
        var failed = Sarif.Replace("\"executionSuccessful\": true", "\"executionSuccessful\": false", StringComparison.Ordinal);

        var scan = TestData.Unwrap(ScanInputFiles.ReadSarif(Write("failed.sarif", failed), commitOverride: null));

        Assert.IsFalse(scan.Report.Complete);
    }

    [TestMethod]
    public void A_scan_report_with_an_unknown_member_is_rejected()
    {
        var path = Write("report.json", """
            { "schemaVersion": 1, "kind": "ancplua.scan-report", "tool": { "name": "t", "version": "1" },
              "commit": "0123456789abcdef0123456789abcdef01234567", "complete": true, "findings": [], "extra": 1 }
            """);

        var error = TestData.ExpectError(ScanInputFiles.ReadScanReport(path));

        Assert.Contains("extra", error);
    }

    [TestMethod]
    public void A_scan_report_with_an_absolute_path_is_rejected()
    {
        var path = Write("report.json", """
            { "schemaVersion": 1, "kind": "ancplua.scan-report", "tool": { "name": "t", "version": "1" },
              "commit": "0123456789abcdef0123456789abcdef01234567", "complete": true,
              "findings": [{ "ruleId": "R", "severity": "note", "message": "m", "location": { "path": "/etc/passwd", "startLine": 1 } }] }
            """);

        var error = TestData.ExpectError(ScanInputFiles.ReadScanReport(path));

        Assert.Contains("relative to the repository root", error);
    }

    [TestMethod]
    public void Sarif_file_uri_inside_repository_root_becomes_relative_and_outside_is_rejected()
    {
        var repo = Path.Combine(directory, "repo");
        var source = Path.Combine(repo, "src", "Größe.cs");
        Directory.CreateDirectory(Path.GetDirectoryName(source)!);
        File.WriteAllText(source, "class C {}\n");
        var insideUri = new Uri(source).AbsoluteUri;
        var insideSarif = Sarif.Replace("./src/Gr%C3%B6%C3%9Fe.cs", insideUri, StringComparison.Ordinal);

        var scan = TestData.Unwrap(ScanInputFiles.ReadSarif(Write("roslyn.sarif", insideSarif), commitOverride: null, repositoryRoot: repo));

        var finding = Assert.ContainsSingle(scan.Report.Findings);
        Assert.AreEqual("src/Größe.cs", finding.Location.Path);

        var outsideUri = new Uri(Path.Combine(directory, "outside.cs")).AbsoluteUri;
        var outsideSarif = Sarif.Replace("./src/Gr%C3%B6%C3%9Fe.cs", outsideUri, StringComparison.Ordinal);
        var error = TestData.ExpectError(ScanInputFiles.ReadSarif(Write("outside.sarif", outsideSarif), commitOverride: null, repositoryRoot: repo));
        Assert.Contains("relative to the repository root", error);
    }

    [TestMethod]
    public void Sarif_suppressed_results_are_skipped_unless_under_review_or_rejected()
    {
        const string sarif = """
            {
              "version": "2.1.0",
              "runs": [{
                "tool": { "driver": { "name": "Microsoft (R) Visual C# Compiler", "semanticVersion": "5.12.0" } },
                "invocations": [{ "executionSuccessful": true }],
                "results": [
                  {
                    "ruleId": "AL1000", "level": "error", "message": { "text": "active" },
                    "locations": [{ "physicalLocation": { "artifactLocation": { "uri": "src/A.cs" }, "region": { "startLine": 1 } } }]
                  },
                  {
                    "ruleId": "AL1000", "level": "error", "message": { "text": "pragma" },
                    "suppressions": [{ "kind": "inSource" }],
                    "locations": [{ "physicalLocation": { "artifactLocation": { "uri": "src/A.cs" }, "region": { "startLine": 2 } } }]
                  },
                  {
                    "ruleId": "AL1000", "level": "error", "message": { "text": "accepted" },
                    "suppressions": [{ "kind": "external", "status": "accepted" }],
                    "locations": [{ "physicalLocation": { "artifactLocation": { "uri": "src/A.cs" }, "region": { "startLine": 3 } } }]
                  },
                  {
                    "ruleId": "AL1000", "level": "error", "message": { "text": "underReview" },
                    "suppressions": [{ "kind": "external", "status": "underReview" }],
                    "locations": [{ "physicalLocation": { "artifactLocation": { "uri": "src/A.cs" }, "region": { "startLine": 4 } } }]
                  },
                  {
                    "ruleId": "AL1000", "level": "error", "message": { "text": "rejected" },
                    "suppressions": [{ "kind": "external", "status": "rejected" }],
                    "locations": [{ "physicalLocation": { "artifactLocation": { "uri": "src/A.cs" }, "region": { "startLine": 5 } } }]
                  }
                ]
              }]
            }
            """;

        var scan = TestData.Unwrap(ScanInputFiles.ReadSarif(Write("suppressed.sarif", sarif), commitOverride: TestData.Commit));

        Assert.AreSequenceEqual(["active", "underReview", "rejected"], scan.Report.Findings.Select(f => f.Message).ToArray());
    }

    [TestMethod]
    public void Sarif_1_0_is_rejected_with_an_engine_error()
    {
        const string sarif10 = """
            {
              "version": "1.0.0",
              "runs": [{ "tool": { "name": "Microsoft (R) Visual C# Compiler", "version": "5.12.0" }, "results": [] }]
            }
            """;

        var error = TestData.ExpectError(ScanInputFiles.ReadSarif(Write("v1.sarif", sarif10), commitOverride: TestData.Commit));

        Assert.Contains("2.1.0", error);
    }

    [TestMethod]
    public void The_fixture_report_imports_with_its_input_hash()
    {
        var scan = TestData.Unwrap(ScanInputFiles.ReadScanReport(Path.Combine(TestData.Fixtures, "findings", "fixture.scan.json")));

        Assert.HasCount(5, scan.Report.Findings);
        var input = Assert.ContainsSingle(scan.Inputs);
        Assert.AreEqual("fixture.scan.json", input.Name);
        Assert.MatchesRegex("^[0-9a-f]{64}$", input.Sha256);
    }

    [TestMethod]
    public void Relative_path_traversal_and_drive_prefixes_are_rejected_while_dot_segments_collapse()
    {
        Assert.AreEqual("src/A.cs", ScanInputs.NormalizePath("src/./sub/../A.cs"));
        foreach (var bad in new[] { "../etc/passwd", "src/../../etc/passwd", "C:foo.cs", "." })
        {
            var json = $$"""
                {
                  "schemaVersion": 1,
                  "kind": "ancplua.scan-report",
                  "tool": { "name": "t", "version": "1.0" },
                  "commit": "{{TestData.Commit}}",
                  "complete": true,
                  "findings": [{ "ruleId": "R1", "severity": "warning", "message": "m", "location": { "path": "{{bad}}", "startLine": 1 } }]
                }
                """;
            _ = TestData.ExpectError(ScanInputFiles.ReadScanReport(Write($"bad-{bad.GetHashCode()}.json", json)));
        }
    }

    [TestMethod]
    public void Sarif_skips_non_fail_kind_and_marks_config_errors_incomplete_and_rejects_mixed_commits()
    {
        const string sarif = """
            {
              "version": "2.1.0",
              "runs": [{
                "tool": { "driver": { "name": "tool", "version": "1.0" } },
                "invocations": [{ "executionSuccessful": true, "toolConfigurationNotifications": [{ "level": "error" }] }],
                "results": [
                  { "ruleId": "R1", "kind": "pass", "message": { "text": "ok" }, "locations": [{ "physicalLocation": { "artifactLocation": { "uri": "src/A.cs" }, "region": { "startLine": 1 } } }] },
                  { "ruleId": "R1", "kind": "informational", "message": { "text": "info" }, "locations": [{ "physicalLocation": { "artifactLocation": { "uri": "src/A.cs" }, "region": { "startLine": 2 } } }] },
                  { "ruleId": "R1", "kind": "fail", "message": { "text": "real" }, "locations": [{ "physicalLocation": { "artifactLocation": { "uri": "src/A.cs" }, "region": { "startLine": 3 } } }] }
                ]
              }]
            }
            """;
        var loaded = TestData.Unwrap(ScanInputFiles.ReadSarif(Write("kind-and-config.sarif", sarif), commitOverride: TestData.Commit));
        Assert.IsFalse(loaded.Report.Complete);
        Assert.AreEqual("real", Assert.ContainsSingle(loaded.Report.Findings).Message);

        var mixed = $$"""
            {
              "version": "2.1.0",
              "runs": [
                { "tool": { "driver": { "name": "tool", "version": "1.0" } }, "versionControlProvenance": [{ "revisionId": "{{TestData.Commit}}" }], "results": [] },
                { "tool": { "driver": { "name": "tool", "version": "1.0" } }, "versionControlProvenance": [{ "revisionId": "{{TestData.OtherCommit}}" }], "results": [] }
              ]
            }
            """;
        _ = TestData.ExpectError(ScanInputFiles.ReadSarif(Write("mixed.sarif", mixed), commitOverride: null));
    }

    [TestMethod]
    public void Numeric_severity_and_empty_tool_name_are_rejected()
    {
        var numericSeverity = $$"""
            {
              "schemaVersion": 1,
              "kind": "ancplua.scan-report",
              "tool": { "name": "t", "version": "1.0" },
              "commit": "{{TestData.Commit}}",
              "complete": true,
              "findings": [{ "ruleId": "R1", "severity": 0, "message": "m", "location": { "path": "src/A.cs", "startLine": 1 } }]
            }
            """;
        _ = TestData.ExpectError(ScanInputFiles.ReadScanReport(Write("num-sev.json", numericSeverity)));

        var emptyTool = $$"""
            {
              "schemaVersion": 1,
              "kind": "ancplua.scan-report",
              "tool": { "name": "", "version": "1.0" },
              "commit": "{{TestData.Commit}}",
              "complete": true,
              "findings": []
            }
            """;
        _ = TestData.ExpectError(ScanInputFiles.ReadScanReport(Write("empty-tool.json", emptyTool)));
    }
}
