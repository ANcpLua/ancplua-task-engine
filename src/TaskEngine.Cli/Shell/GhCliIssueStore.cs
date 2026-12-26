using System.Collections.Immutable;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Ancplua.TaskEngine.Core.GitHub;
using Ancplua.TaskEngine.Core.Model;
using Fprog;

namespace Ancplua.TaskEngine.GitHub;

/// <summary>
/// GitHub through the <c>gh</c> CLI, which also owns authentication. A 4xx answer means GitHub refused
/// and nothing changed; a 5xx answer, a timeout or a lost connection leaves a write ambiguous.
/// </summary>
public sealed partial class GhCliIssueStore(RepositoryRef repository, TimeSpan timeout, string ghPath = "gh") : IIssueStore
{
    [GeneratedRegex(@"HTTP (?<status>\d{3})")]
    private static partial Regex HttpStatus();

    private string IssuesPath => $"repos/{repository.FullName}/issues";

    public async Task<ImmutableArray<RemoteIssue>> ListAsync(CancellationToken cancellationToken)
    {
        // Oldest first: an issue created while the pages are read lands on the last page instead of
        // shifting every page and hiding one issue between two pages.
        var output = await RunReadAsync(["api", "--paginate", "--slurp", $"{IssuesPath}?state=all&per_page=100&sort=created&direction=asc"], cancellationToken);
        return IssueJson.ParseList(output, $"gh api {IssuesPath}") switch
        {
            Ok<ImmutableArray<RemoteIssue>> ok => ok.Value,
            Error<string> error => throw new EngineException(error.Reason),
        };
    }

    public async Task<long> RepositoryIdAsync(CancellationToken cancellationToken)
    {
        var output = await RunReadAsync(["api", $"repos/{repository.FullName}", "--jq", ".id"], cancellationToken);
        return long.TryParse(output.Trim(), out var id) ? id : throw new EngineException($"gh returned no id for {repository.FullName}.");
    }

    public async Task<RemoteIssue> GetAsync(long number, CancellationToken cancellationToken)
    {
        var output = await RunReadAsync(["api", $"{IssuesPath}/{number}"], cancellationToken);
        return IssueJson.ParseOne(output, $"gh api {IssuesPath}/{number}") switch
        {
            Ok<RemoteIssue> ok => ok.Value,
            Error<string> error => throw new EngineException(error.Reason),
        };
    }

    public async Task<RemoteIssue> CreateAsync(string title, string body, ImmutableArray<string> labels, CancellationToken cancellationToken)
    {
        var payload = JsonSerializer.Serialize(new Dictionary<string, object> { ["title"] = title, ["body"] = body, ["labels"] = labels });
        var output = await RunWriteAsync(["api", "-X", "POST", IssuesPath, "--input", "-"], payload, cancellationToken);
        return IssueJson.ParseOne(output, $"gh api POST {IssuesPath}") switch
        {
            Ok<RemoteIssue> ok => ok.Value,
            Error<string> error => throw new EngineException(error.Reason),
        };
    }

    public async Task<RemoteIssue> UpdateAsync(long number, string body, string? state, string? stateReason, CancellationToken cancellationToken)
    {
        var fields = new Dictionary<string, object> { ["body"] = body };
        if (state is not null) fields["state"] = state;
        if (stateReason is not null) fields["state_reason"] = stateReason;
        var output = await RunWriteAsync(["api", "-X", "PATCH", $"{IssuesPath}/{number}", "--input", "-"], JsonSerializer.Serialize(fields), cancellationToken);
        return IssueJson.ParseOne(output, $"gh api PATCH {IssuesPath}/{number}") switch
        {
            Ok<RemoteIssue> ok => ok.Value,
            Error<string> error => throw new EngineException(error.Reason),
        };
    }

    /// <summary>Reads the repository's numeric id, for <c>task-engine init</c>.</summary>
    public static async Task<long> RepositoryIdAsync(string host, string owner, string name, TimeSpan timeout, CancellationToken cancellationToken, string ghPath = "gh")
    {
        var result = await RunAsync(ghPath, ["api", "--hostname", host, $"repos/{owner}/{name}", "--jq", ".id"], null, timeout, cancellationToken);
        if (result.TimedOut || result.ExitCode != 0 || !long.TryParse(result.Stdout.Trim(), out var id))
        {
            var reason = result.TimedOut ? $"timed out after {timeout.TotalSeconds:0} s." : result.Stderr.Trim();
            throw new EngineException($"Could not read the id of {owner}/{name} with gh: {reason} Pass --id instead.");
        }
        return id;
    }

    /// <summary>Every call names the configured host, so GH_HOST or gh's default host never redirects it.</summary>
    private IReadOnlyList<string> OnHost(IReadOnlyList<string> arguments) => [arguments[0], "--hostname", repository.Host, .. arguments.Skip(1)];

    private async Task<string> RunReadAsync(IReadOnlyList<string> arguments, CancellationToken cancellationToken)
    {
        arguments = OnHost(arguments);
        var result = await RunAsync(ghPath, arguments, null, timeout, cancellationToken);
        if (result.TimedOut) throw new EngineException($"gh {string.Join(' ', arguments)} timed out after {timeout.TotalSeconds:0} s.");
        if (result.ExitCode != 0) throw new EngineException($"gh {string.Join(' ', arguments)} failed: {result.Stderr.Trim()}");
        return result.Stdout;
    }

    private async Task<string> RunWriteAsync(IReadOnlyList<string> arguments, string payload, CancellationToken cancellationToken)
    {
        arguments = OnHost(arguments);
        var result = await RunAsync(ghPath, arguments, payload, timeout, cancellationToken);
        var command = $"gh {string.Join(' ', arguments)}";
        if (result.TimedOut) throw new RemoteAmbiguousException($"{command} timed out after {timeout.TotalSeconds:0} s.");
        if (result.ExitCode == 0) return result.Stdout;

        var status = HttpStatus().Match(result.Stderr);
        if (status.Success && status.Groups["status"].Value is ['4', ..] code && code is not ("408" or "499"))
        {
            throw new RemoteRejectedException($"{command}: GitHub refused the request: {result.Stderr.Trim()}");
        }
        throw new RemoteAmbiguousException($"{command}: the outcome is unknown: {result.Stderr.Trim()}");
    }

    private sealed record ProcessResult(int ExitCode, string Stdout, string Stderr, bool TimedOut);

    private static async Task<ProcessResult> RunAsync(
        string fileName, IReadOnlyList<string> arguments, string? stdin, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo(fileName)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        start.Environment["GH_PROMPT_DISABLED"] = "1";
        start.Environment["GH_NO_UPDATE_NOTIFIER"] = "1";

        Process? started;
        try
        {
            started = Process.Start(start);
        }
        catch (Win32Exception e)
        {
            throw new EngineException($"Could not start {fileName}: {e.Message}", e);
        }
        using var process = started ?? throw new EngineException($"Could not start {fileName}.");
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);

        // The deadline covers sending the request body too: a gh that never reads must not hang the sync.
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout);
        try
        {
            if (stdin is not null)
            {
                try
                {
                    await process.StandardInput.WriteAsync(stdin.AsMemory(), deadline.Token);
                    await process.StandardInput.FlushAsync(deadline.Token);
                }
                catch (IOException)
                {
                    // gh exited without reading everything; its exit code and stderr say why.
                }
            }
            try
            {
                process.StandardInput.Close();
            }
            catch (IOException)
            {
                // Same as above: the pipe is already closed by gh.
            }
            await process.WaitForExitAsync(deadline.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
            if (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            return new ProcessResult(-1, "", "", TimedOut: true);
        }
        return new ProcessResult(process.ExitCode, await stdout, await stderr, TimedOut: false);
    }
}
