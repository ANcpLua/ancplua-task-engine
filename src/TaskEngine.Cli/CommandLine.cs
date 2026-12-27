using System.Collections.Immutable;
using Ancplua.TaskEngine.Config;
using Ancplua.TaskEngine.Core;
using Ancplua.TaskEngine.Core.Cli;
using Ancplua.TaskEngine.Core.Config;
using Ancplua.TaskEngine.Core.Discovery;
using Ancplua.TaskEngine.Core.Import;
using Ancplua.TaskEngine.Core.Model;
using Ancplua.TaskEngine.Core.Reconciliation;
using Ancplua.TaskEngine.Core.Rendering;
using Ancplua.TaskEngine.Core.State;
using Ancplua.TaskEngine.Execution;
using Ancplua.TaskEngine.GitHub;
using Ancplua.TaskEngine.Import;
using Ancplua.TaskEngine.Reconciliation;
using Ancplua.TaskEngine.State;
using Ward;

namespace Ancplua.TaskEngine.Cli;

public sealed record CliEnvironment(
    TextWriter Out, TextWriter Error, string CurrentDirectory, TimeProvider Time,
    Func<RepositoryRef, TimeSpan, IIssueStore> IssueStore, Func<string, string?> Variable, string ClaudePath = "claude")
{
    public static CliEnvironment Process() => new(
        Console.Out, Console.Error, Directory.GetCurrentDirectory(), TimeProvider.System,
        (repository, timeout) => new GhCliIssueStore(repository, timeout), Environment.GetEnvironmentVariable);
}

public static class CommandLine
{
    public const int Success = CliArgs.Success;
    public const int Failure = CliArgs.Failure;
    public const int Usage = CliArgs.Usage;
    public const int NeedsAttention = CliArgs.NeedsAttention;

    private sealed class UsageException(string message) : Exception(message);

    public static async Task<int> RunAsync(IReadOnlyList<string> argv, CliEnvironment env, CancellationToken ct = default)
    {
        if (argv.Count == 0)
        {
            await env.Out.WriteLineAsync(CliFormatter.HelpText, ct);
            return Usage;
        }
        if (argv[0] is "help" or "--help" or "-h")
        {
            await env.Out.WriteLineAsync(CliFormatter.HelpText, ct);
            return Success;
        }

        try
        {
            var args = UsageOr(CliArgs.Parse([.. argv]));
            if (args.Flag("help"))
            {
                await env.Out.WriteLineAsync(CliFormatter.HelpText, ct);
                return Success;
            }
            var repo = Path.GetFullPath(args.Option("repo").Or(env.CurrentDirectory), env.CurrentDirectory);
            var stateOverride = args.Option("state") switch { Some<string> s => Path.GetFullPath(s.Value, env.CurrentDirectory), None => null };
            var c = new Context(env, repo, stateOverride);

            return args.Command switch
            {
                "init" => await InitAsync(c, args, ct),
                "scan" => await ScanAsync(c, args, ct),
                "suggest" => await SuggestAsync(c, args, ct),
                "show" => await ShowAsync(c, args, ct),
                "prompt" => await PromptAsync(c, args, ct),
                "export" => await ExportAsync(c, args, ct),
                "sync" => await SyncAsync(c, args, ct),
                "journal" => await JournalAsync(c, args, ct),
                "run" => await RunCommandAsync(c, args, ct),
                _ => throw new UsageException($"Unknown command '{args.Command}'. Run `task-engine help`."),
            };
        }
        catch (UsageException e) { return await FailAsync(env.Error, e.Message, Usage); }
        catch (EngineException e) { return await FailAsync(env.Error, e.Message, Failure); }
        catch (OperationCanceledException) { return await FailAsync(env.Error, "cancelled.", Failure); }
    }

    private sealed record Context(CliEnvironment Env, string Repo, string? StateOverride)
    {
        public TextWriter Out => Env.Out;
        public StateStore State => StateStore.For(Repo, StateOverride, null, Env.Variable);
        public StateStore WriterState(EngineConfig config) => StateStore.For(Repo, StateOverride, config.Repository, Env.Variable);
        public string FullPath(string path) => Path.GetFullPath(path, Env.CurrentDirectory);
    }

    private static T Unwrap<T>(Result<T, string> result) where T : notnull => result switch
    {
        Ok<T> ok => ok.Value,
        Error<string> error => throw new EngineException(error.Reason),
    };

    private static T UsageOr<T>(Result<T, string> result) where T : notnull => result switch
    {
        Ok<T> ok => ok.Value,
        Error<string> error => throw new UsageException(error.Reason),
    };

    private static void RequireAllowed(CliArgs args, params string[] allowed)
    {
        switch (args.CheckAllowed(allowed))
        {
            case Some<string> bad:
                throw new UsageException(bad.Value);
            case None:
                break;
        }
    }

    private static async Task<int> FailAsync(TextWriter error, string message, int exitCode)
    {
        await error.WriteLineAsync($"task-engine: {message}", CancellationToken.None);
        return exitCode;
    }

    private static async Task<int> WriteAsync(TextWriter output, string text, CancellationToken ct)
    {
        await output.WriteAsync(text.AsMemory(), ct);
        return Success;
    }

    private static async Task<int> InitAsync(Context c, CliArgs args, CancellationToken ct)
    {
        var owner = UsageOr(args.RequiredOption("owner"));
        var name = UsageOr(args.RequiredOption("name"));
        var host = args.Option("host").Or("github.com");
        var idOpt = UsageOr(CliArgs.ParseOptionalLong(args.Option("id"), "--id must be a number.", requirePositive: false));
        var force = args.Flag("force");
        RequireAllowed(args, "repo", "state", "owner", "name", "id", "host", "force");

        var path = Path.Combine(c.Repo, EngineConfig.RelativePath);
        if (File.Exists(path) && !force) throw new EngineException($"{path} exists. Pass --force to replace it.");
        var id = idOpt switch { Some<long> n => n.Value, None => await GhCliIssueStore.RepositoryIdAsync(host, owner, name, TimeSpan.FromSeconds(30), ct) };
        var config = new EngineConfig(1, new RepositoryRef(host, owner, name, id), EngineConfig.GroupByRule, new None(), "local", new None(), new None());
        _ = Unwrap(ConfigFiles.Save(config, c.Repo));
        await c.Out.WriteLineAsync($"Wrote {path} for {owner}/{name} (id {id}).", ct);
        return Success;
    }

    private static async Task<int> ScanAsync(Context c, CliArgs args, CancellationToken ct)
    {
        var (input, sarif, commit) = (args.Option("input"), args.Option("sarif"), args.Option("commit"));
        RequireAllowed(args, "repo", "state", "input", "sarif", "commit");
        if (input.IsSome == sarif.IsSome) throw new UsageException("Give exactly one of --input FILE and --sarif FILE.");
        if (input.IsSome && commit.IsSome) throw new UsageException("--commit applies to --sarif only; a scan report names its commit.");

        var config = Unwrap(ConfigFiles.Load(c.Repo));
        var loaded = Unwrap(input switch
        {
            Some<string> inputPath => ScanInputFiles.ReadScanReport(c.FullPath(inputPath.Value)),
            None => ScanInputFiles.ReadSarif(c.FullPath(sarif.Or("")), commit switch { Some<string> sha => sha.Value, None => null }, c.Repo),
        });
        var scan = Unwrap(TaskBuilder.Build(loaded, config));
        c.State.SaveScan(scan);
        return await WriteAsync(c.Out, CliFormatter.FormatScan(scan), ct);
    }

    private static Task<int> SuggestAsync(Context c, CliArgs args, CancellationToken ct)
    {
        var json = args.Flag("json");
        RequireAllowed(args, "repo", "state", "json");
        var scan = Unwrap(c.State.LoadLatestScan());
        return WriteAsync(c.Out, json
            ? EngineJson.Serialize(scan.Tasks.Select(t => new { t.TaskId, t.ShortId, t.ReadableKey, t.Title, Findings = t.Findings.Length }).ToList())
            : CliFormatter.FormatSuggest(scan), ct);
    }

    private static Task<int> ShowAsync(Context c, CliArgs args, CancellationToken ct)
    {
        var json = args.Flag("json");
        RequireAllowed(args, "repo", "state", "json");
        var scan = Unwrap(c.State.LoadLatestScan());
        var task = Unwrap(TaskSelector.Select(scan, UsageOr(args.SingleSelector())));
        return WriteAsync(c.Out, json ? EngineJson.Serialize(task) : CliFormatter.FormatShow(scan, task), ct);
    }

    private static Task<int> PromptAsync(Context c, CliArgs args, CancellationToken ct)
    {
        RequireAllowed(args, "repo", "state");
        var scan = Unwrap(c.State.LoadLatestScan());
        return WriteAsync(c.Out, TaskRenderer.Prompt(scan, Unwrap(TaskSelector.Select(scan, UsageOr(args.SingleSelector())))), ct);
    }

    private static async Task<int> ExportAsync(Context c, CliArgs args, CancellationToken ct)
    {
        var output = args.Option("out");
        RequireAllowed(args, "repo", "state", "out");
        var scan = Unwrap(c.State.LoadLatestScan());
        ImmutableArray<TaskRecord> tasks = args.Positional.IsEmpty
            ? scan.Tasks
            : args.Positional.Select(s => Unwrap(TaskSelector.Select(scan, s))).DistinctBy(t => t.TaskId, StringComparer.Ordinal).ToImmutableArray();
        var json = EngineJson.Serialize(TaskRenderer.Export(scan, tasks, EngineInfo.Generator));
        return output switch
        {
            Some<string> outFile => await WriteExportFileAsync(outFile.Value),
            None => await WriteAsync(c.Out, json, ct),
        };

        async Task<int> WriteExportFileAsync(string outFile)
        {
            var full = c.FullPath(outFile);
            StateFiles.WriteAtomic(full, json);
            await c.Out.WriteLineAsync($"Wrote {tasks.Length} task(s) to {full}.", ct);
            return Success;
        }
    }

    private static async Task<int> SyncAsync(Context c, CliArgs args, CancellationToken ct)
    {
        var (snapshot, resolve, apply, json) = (args.Option("remote-snapshot"), args.Flag("resolve"), args.Flag("apply"), args.Flag("json"));
        var timeout = UsageOr(CliArgs.ParseTimeout(args.Option("timeout")));
        RequireAllowed(args, "repo", "state", "remote-snapshot", "resolve", "apply", "json", "timeout");
        if (apply && snapshot.IsSome) throw new UsageException("--apply writes to GitHub; it cannot use --remote-snapshot.");

        var config = Unwrap(ConfigFiles.Load(c.Repo));
        var state = c.WriterState(config);
        var scan = Unwrap(state.LoadLatestScan());
        if (scan.Repository != config.Repository)
            throw new EngineException("The latest scan was made for a different repository configuration; scan again.");

        var journal = new Journal(state.JournalPath, c.Env.Time);
        IIssueStore store = snapshot switch
        {
            Some<string> snap => new SnapshotIssueStore(c.FullPath(snap.Value)),
            None => c.Env.IssueStore(config.Repository, timeout),
        };

        if (!apply)
        {
            var plan = Reconciler.Plan(scan, config, await store.ListAsync(ct), journal.View(), new PlanOptions(resolve));
            var text = json
                ? EngineJson.Serialize(new
                {
                    plan.RunKey, plan.ScanComplete, DryRun = true,
                    Operations = plan.Operations.Select(o => new { Action = CliFormatter.ActionName(o), o.TaskId, o.ReadableKey, o.Reason, Issues = CliFormatter.OperationNumbers(o) }).ToList(),
                })
                : CliFormatter.FormatPlan(plan, dryRun: true);
            await c.Out.WriteAsync(text.AsMemory(), ct);
            return plan.NeedsAttention ? NeedsAttention : Success;
        }

        var place = c.Env.Variable("TASK_ENGINE_WRITER") ?? "local";
        if (!string.Equals(place, config.Writer, StringComparison.Ordinal))
            throw new EngineException($"This repository's writer is '{config.Writer}', and this process runs as '{place}' (TASK_ENGINE_WRITER). Only the configured writer applies.");
        using var writerLock = WriterLock.Acquire(state.LockPath, c.Env.Time);
        var remoteId = await store.RepositoryIdAsync(ct);
        if (remoteId != config.Repository.Id)
            throw new EngineException($"{config.Repository.FullName} on {config.Repository.Host} has id {remoteId}, the configuration says {config.Repository.Id}. Nothing was written.");

        var applyPlan = Reconciler.Plan(scan, config, await store.ListAsync(ct), journal.View(), new PlanOptions(resolve));
        var results = await new SyncApplier(store, journal).ApplyAsync(applyPlan, ct);
        var resultsText = json
            ? EngineJson.Serialize(results.Select(r => new
            {
                Action = CliFormatter.ActionName(r.Operation), r.Operation.TaskId, Outcome = CliFormatter.OutcomeName(r.Outcome),
                r.Message, Issue = r.Number switch { Some<long> n => (long?)n.Value, None => null },
            }).ToList())
            : CliFormatter.FormatResults(results);
        await c.Out.WriteAsync(resultsText.AsMemory(), ct);
        if (results.Any(r => r.Outcome == ApplyOutcome.Failed)) return Failure;
        return results.Any(r => r.Outcome is ApplyOutcome.Conflict or ApplyOutcome.Ambiguous) ? NeedsAttention : Success;
    }

    private static async Task<int> JournalAsync(Context c, CliArgs args, CancellationToken ct)
    {
        if (args.Positional is ["resolve", var opId])
        {
            var (adoptOpt, abandon) = (args.Option("adopt"), args.Flag("abandon"));
            RequireAllowed(args, "repo", "state", "adopt", "abandon");
            if (adoptOpt.IsSome == abandon) throw new UsageException("Give exactly one of --adopt ISSUE and --abandon.");
            var issueNumber = UsageOr(CliArgs.ParseOptionalLong(adoptOpt, "--adopt must be a positive issue number.", requirePositive: true));

            var state = c.WriterState(Unwrap(ConfigFiles.Load(c.Repo)));
            var journal = new Journal(state.JournalPath, c.Env.Time);
            using var writerLock = WriterLock.Acquire(state.LockPath, c.Env.Time);
            var entry = journal.PendingCreates().FirstOrDefault(e => e.OpId == opId)
                ?? throw new EngineException($"No pending create with id {opId}. `task-engine journal` lists them.");
            if (abandon)
            {
                journal.Append(opId, entry.TaskId, OperationKind.Create, OperationState.Abandoned, detail: "abandoned by a person");
                await c.Out.WriteLineAsync($"Abandoned {opId}. The next sync may plan a new create for this task.", ct);
            }
            else
            {
                var number = issueNumber.Or(0);
                journal.Append(opId, entry.TaskId, OperationKind.Create, OperationState.Confirmed, number, "adopted by a person");
                await c.Out.WriteLineAsync($"Recorded #{number} for {opId}.", ct);
            }
            return Success;
        }

        var json = args.Flag("json");
        RequireAllowed(args, "repo", "state", "json");
        if (!args.Positional.IsEmpty) throw new UsageException("Use `journal` or `journal resolve <opId> --adopt N | --abandon`.");
        var listState = c.WriterState(Unwrap(ConfigFiles.Load(c.Repo)));
        var listJournal = new Journal(listState.JournalPath, c.Env.Time);
        var latest = listJournal.Latest();
        await c.Out.WriteAsync((json ? EngineJson.Serialize(latest) : CliFormatter.FormatJournal(latest)).AsMemory(), ct);
        return !json && !listJournal.PendingCreates().IsEmpty ? NeedsAttention : Success;
    }

    private static async Task<int> RunCommandAsync(Context c, CliArgs args, CancellationToken ct)
    {
        var (again, launch, worktreeRootOpt) = (args.Flag("again"), args.Flag("launch"), args.Option("worktree-root"));
        RequireAllowed(args, "repo", "state", "again", "launch", "worktree-root");
        var scan = Unwrap(c.State.LoadLatestScan());
        var task = Unwrap(TaskSelector.Select(scan, UsageOr(args.SingleSelector())));
        var repo = Path.TrimEndingDirectorySeparator(c.Repo);
        var worktreeRoot = worktreeRootOpt switch
        {
            Some<string> root => c.FullPath(root.Value),
            None when Path.GetDirectoryName(repo) is { Length: > 0 } parent && Path.GetFileName(repo) is { Length: > 0 } name
                => Path.Combine(parent, name + ".tasks"),
            None => throw new EngineException($"Cannot derive a default worktree root beside {c.Repo}; pass --worktree-root DIR."),
        };
        var job = Unwrap(await ClaudeCodeJob.PrepareAsync(c.Repo, c.State, scan, task, worktreeRoot, again, c.Env.Time, ct));
        await c.Out.WriteAsync(CliFormatter.FormatJobPrepared(job, launch).AsMemory(), ct);
        return launch ? Unwrap(await ClaudeCodeJob.LaunchAsync(job, ct, c.Env.ClaudePath)) : Success;
    }
}
