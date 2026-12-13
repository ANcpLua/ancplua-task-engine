using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Ancplua.TaskEngine.Tests;

// Control test for one upstream bug, filed twice: dotnet/msbuild#15801 and dotnet/roslyn#85538. A build started through a
// symlinked folder ignores the [*.cs] sections of .editorconfig (observed with SDK 11.0.100 on 2026-11-27, measured with
// 11.0.101 on 2026-12-09). CLAUDE.md works around it with the rule "Build from the real path". This test builds with the SDK
// that global.json pins, so it turns red in the Renovate pull request that brings an SDK with the fix, and that pull
// request drops the rule too.
[TestClass]
public sealed class SymlinkEditorConfigControlTests
{
    private const string Project = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net$(BundledNETCoreAppTargetFrameworkVersion)</TargetFramework>
          </PropertyGroup>
        </Project>
        """;

    private const string Source = "public class A { public void M() { int x; } }\n";
    private const string EditorConfig = "root = true\n\n[*.cs]\ndotnet_diagnostic.CS0168.severity = none\n";

    [TestMethod]
    [Timeout(300000, CooperativeCancellation = true)]
    public async Task A_build_through_a_symlinked_folder_still_ignores_the_editorconfig_sections()
    {
        if (OperatingSystem.IsWindows())
            Assert.Inconclusive("A symbolic link needs a privilege or Developer Mode on Windows; the bug was measured on Linux and macOS.");

        // Path.GetTempPath is under /var/folders on macOS, and /var is itself a link to /private/var.
        var real = RealPath(Directory.CreateTempSubdirectory("symlink-editorconfig-").FullName);
        var link = Path.Combine(RealPath(Path.GetTempPath()), $"symlink-editorconfig-link-{Guid.NewGuid():N}");
        try
        {
            await File.WriteAllTextAsync(Path.Combine(real, "Canary.csproj"), Project);
            await File.WriteAllTextAsync(Path.Combine(real, "A.cs"), Source);
            await File.WriteAllTextAsync(Path.Combine(real, ".editorconfig"), EditorConfig);
            await File.WriteAllTextAsync(Path.Combine(real, "global.json"), PinnedSdk());
            Directory.CreateSymbolicLink(link, real);

            var direct = await BuildAsync(real);
            Assert.DoesNotContain("CS0168", direct,
                "The build through the real path reports CS0168, so .editorconfig does not apply there either and this test " +
                "can't tell anything:\n" + direct);

            Directory.Delete(Path.Combine(real, "obj"), recursive: true);
            if (Directory.Exists(Path.Combine(real, "bin")))
                Directory.Delete(Path.Combine(real, "bin"), recursive: true);
            var linked = await BuildAsync(link);
            Assert.Contains("CS0168", linked,
                $"The build through a symlinked folder honours .editorconfig now (dotnet/msbuild#15801, dotnet/roslyn#85538), SDK " +
                $"{await SdkVersionAsync(real)}. Remove the workaround: delete the rule \"Build from the real path…\" in CLAUDE.md, " +
                "section Tooling. The ANcpLua dotfiles' workarounds go too: the MSBUILDDISABLEFEATURESFROMVERSION export and " +
                "Ancplua.ProjectPathSpelling.targets (docs/mac/dotnet.md and test_upstream_canaries there). Then delete this test.\n" + linked);
        }
        finally
        {
            if (Path.Exists(link))
                Directory.Delete(link);
            Directory.Delete(real, recursive: true);
        }
    }

    // The path with every link along it resolved.
    private static string RealPath(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? "";
        var current = root;
        foreach (var name in full[root.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Path.Combine(current, name);
            var entry = new DirectoryInfo(next);
            current = entry.LinkTarget is not null && entry.ResolveLinkTarget(returnFinalTarget: true) is { } target
                ? RealPath(target.FullName)
                : next;
        }
        return current;
    }

    // The sdk entry of the repository's global.json, so the test's build uses the SDK the repository pins.
    private static string PinnedSdk()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "global.json")))
            folder = folder.Parent;
        Assert.IsNotNull(folder, "No global.json above " + AppContext.BaseDirectory);
        var sdk = JsonNode.Parse(File.ReadAllText(Path.Combine(folder.FullName, "global.json")))?["sdk"]?.DeepClone();
        return new JsonObject { ["sdk"] = sdk }.ToJsonString();
    }

    private static async Task<string> SdkVersionAsync(string folder) => (await RunAsync(folder, ["--version"])).Trim();

    private static Task<string> BuildAsync(string folder) =>
        RunAsync(folder, ["build", Path.Combine(folder, "Canary.csproj"), "--no-incremental", "--disable-build-servers", "-nologo"]);

    private static async Task<string> RunAsync(string folder, string[] arguments)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            WorkingDirectory = folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);
        // The test host's own MSBuild variables would point the build at the test run's SDK.
        foreach (var name in start.Environment.Keys.Where(key => key.StartsWith("MSBuild", StringComparison.OrdinalIgnoreCase)).ToList())
            start.Environment.Remove(name);
        // A shell keeps the folder as typed in PWD, which is how a build sees the link.
        start.Environment["PWD"] = folder;
        // This Mac's dotfiles work around the bug for every build (docs/mac/dotnet.md there): an opt-out of MSBuild's
        // change wave in MSBUILDDISABLEFEATURESFROMVERSION and Ancplua.ProjectPathSpelling.targets. The test needs the bug.
        start.Environment["AncpluaUseProjectPathSpelling"] = "false";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("dotnet did not start");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return await output + await error;
    }
}
