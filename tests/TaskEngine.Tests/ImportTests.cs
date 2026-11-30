using Ancplua.TaskEngine.Import;
using Ancplua.TaskEngine.Model;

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
        var scan = ScanInputs.ReadSarif(Write("scan.sarif", Sarif), commitOverride: null);

        var finding = Assert.ContainsSingle(scan.Report.Findings);
        Assert.AreEqual("0123456789abcdef0123456789abcdef01234567", scan.Report.Commit);
        Assert.AreEqual(new ToolRef("fixture-analyzer", "2.3.4"), scan.Report.Tool);
        Assert.IsTrue(scan.Report.Complete);
        Assert.AreEqual(Severity.Error, finding.Severity);
        Assert.AreEqual("src/Größe.cs", finding.Location.Path);
        Assert.AreEqual("Fixture.Größe.At(int)", finding.Anchor);
        Assert.AreEqual("a=1;b=2", finding.Fingerprint);
    }

    [TestMethod]
    public void A_sarif_result_without_a_file_is_reported_not_thrown_as_a_crash()
    {
        const string physical = "\"physicalLocation\": { \"artifactLocation\": { \"uri\": \"./src/Gr%C3%B6%C3%9Fe.cs\" }, \"region\": { \"startLine\": 7, \"startColumn\": 3 } },";
        Assert.Contains(physical, Sarif);
        var noFile = Sarif.Replace(physical, "", StringComparison.Ordinal);

        var error = Assert.Throws<EngineException>(() => ScanInputs.ReadSarif(Write("nofile.sarif", noFile), commitOverride: null));

        Assert.Contains("no physical location", error.Message);
    }

    [TestMethod]
    public void A_failed_sarif_invocation_makes_the_scan_incomplete()
    {
        var failed = Sarif.Replace("\"executionSuccessful\": true", "\"executionSuccessful\": false", StringComparison.Ordinal);

        var scan = ScanInputs.ReadSarif(Write("failed.sarif", failed), commitOverride: null);

        Assert.IsFalse(scan.Report.Complete);
    }

    [TestMethod]
    public void A_scan_report_with_an_unknown_member_is_rejected()
    {
        var path = Write("report.json", """
            { "schemaVersion": 1, "kind": "ancplua.scan-report", "tool": { "name": "t", "version": "1" },
              "commit": "0123456789abcdef0123456789abcdef01234567", "complete": true, "findings": [], "extra": 1 }
            """);

        var error = Assert.Throws<EngineException>(() => ScanInputs.ReadScanReport(path));

        Assert.Contains("extra", error.Message);
    }

    [TestMethod]
    public void A_scan_report_with_an_absolute_path_is_rejected()
    {
        var path = Write("report.json", """
            { "schemaVersion": 1, "kind": "ancplua.scan-report", "tool": { "name": "t", "version": "1" },
              "commit": "0123456789abcdef0123456789abcdef01234567", "complete": true,
              "findings": [{ "ruleId": "R", "severity": "note", "message": "m", "location": { "path": "/etc/passwd", "startLine": 1 } }] }
            """);

        var error = Assert.Throws<EngineException>(() => ScanInputs.ReadScanReport(path));

        Assert.Contains("relative to the repository root", error.Message);
    }

    [TestMethod]
    public void The_fixture_report_imports_with_its_input_hash()
    {
        var scan = ScanInputs.ReadScanReport(Path.Combine(TestData.Fixtures, "findings", "fixture.scan.json"));

        Assert.HasCount(5, scan.Report.Findings);
        var input = Assert.ContainsSingle(scan.Inputs);
        Assert.AreEqual("fixture.scan.json", input.Name);
        Assert.MatchesRegex("^[0-9a-f]{64}$", input.Sha256);
    }
}
