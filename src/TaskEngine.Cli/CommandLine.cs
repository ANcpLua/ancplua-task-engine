using System.Collections.Immutable;
using Ancplua.TaskEngine.Config;
using Ancplua.TaskEngine.Core.Cli;
using Ancplua.TaskEngine.Core.Config;
using Ancplua.TaskEngine.Core.Discovery;
using Ancplua.TaskEngine.Core.Execution;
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
using Fprog;

namespace Ancplua.TaskEngine.Cli;

/// <summary>What the CLI shell needs from the outside world; tests replace each part.</summary>
public sealed record CliEnvironment(
    TextWriter Out,
    TextWriter Error,
    string CurrentDirectory,
    TimeProvider Time,
    Func<RepositoryRef, TimeSpan, IIssueStore> IssueStore,
    Func<string, string?> Variable,
    string ClaudePath = "claude")
{
    public static CliEnvironment Process() => new(
        Console.Out,
        Console.Error,
        Directory.GetCurrentDirectory(),
        TimeProvider.System,
        (repository, timeout) => new GhCliIssueStore(repository, timeout),
        Environment.GetEnvironmentVariable);
}

/// <summary>The imperative shell for <c>task-engine</c> (docs/task-engine-spec.md, "Commands").</summary>
public static class CommandLine
{
    public const int Success = CliArgs.Success;
    public const int Failure = CliArgs.Failure;
    public const int Usage = CliArgs.Usage;
    public const int NeedsAttention = CliArgs.NeedsAttention;

    public static async Task<int> RunAsync(IReadOnlyList<string> argv, CliEnvironment env, CancellationToken cancellationToken = default)
    {
        try
        {
            return CliArgs.Parse([.. argv]) switch
            {
                Error<string> usageError => await FailAsync(env.Error, usageError.Reason, Usage),
                Ok<CliCommand> parsed => await ExecuteAsync(parsed.Value, env, cancellationToken),
            };
        }
        catch (EngineException e)
        {
            return await FailAsync(env.Error, e.Message, Failure);
        }
        catch (OperationCanceledException)
        {
            return await FailAsync(env.Error, "cancelled.", Failure);
        }
    }

    private static async Task<int> ExecuteAsync(CliCommand command, CliEnvironment env, CancellationToken cancellationToken)
    {
        if (command is HelpCommand help)
        {
            await env.Out.WriteLineAsync(CliFormatter.HelpText, cancellationToken);
            return help.ExitCode;
        }

        var repo = Path.GetFullPath(command.Repo switch { Some<string> r => r.Value, None => env.CurrentDirectory }, env.CurrentDirectory);
        var stateOverride = command.State switch { Some<string> s => Path.GetFullPath(s.Value, env.CurrentDirectory), None => null };
        var ctx = new Context(env, repo, stateOverride);

        return command switch
        {
            HelpCommand h => h.ExitCode,
            InitCommand init => await InitAsync(ctx, init, cancellationToken),
            ScanCommand scan => await ScanAsync(ctx, scan, cancellationToken),
            SuggestCommand suggest => await SuggestAsync(ctx, suggest, cancellationToken),
            ShowCommand show => await ShowAsync(ctx, show, cancellationToken),
            PromptCommand prompt => await PromptAsync(ctx, prompt, cancellationToken),
            ExportCommand export => await ExportAsync(ctx, export, cancellationToken),
            SyncCommand sync => await SyncAsync(ctx, sync, cancellationToken),
            JournalListCommand list => await JournalListAsync(ctx, list, cancellationToken),
            JournalResolveCommand resolve => await JournalResolveAsync(ctx, resolve, cancellationToken),
            RunCommand run => await RunAsync(ctx, run, cancellationToken),
        };
    }

    private sealed record Context(CliEnvironment Env, string Repo, string? StateOverride)
    {
        public TextWriter Out => Env.Out;
        public TextWriter Error => Env.Error;

        public StateStore State => StateStore.For(Repo, StateOverride, null, Env.Variable);

        public StateStore WriterState(EngineConfig config) => StateStore.For(Repo, StateOverride, config.Repository, Env.Variable);

        public string FullPath(string path) => Path.GetFullPath(path, Env.CurrentDirectory);
    }

    private static async Task<int> FailAsync(TextWriter error, string message, int exitCode)
    {
        await error.WriteLineAsync($"task-engine: {message}", CancellationToken.None);
        return exitCode;
    }

    private static async Task<int> InitAsync(Context c, InitCommand cmd, CancellationToken cancellationToken)
    {
        var path = Path.Combine(c.Repo, EngineConfig.RelativePath);
        if (File.Exists(path) && !cmd.Force)
        {
            return await FailAsync(c.Error, $"{path} exists. Pass --force to replace it.", Failure);
        }
        var id = cmd.RepositoryId switch
        {
            Some<long> parsed => parsed.Value,
            None => await GhCliIssueStore.RepositoryIdAsync(cmd.Host, cmd.Owner, cmd.Name, TimeSpan.FromSeconds(30), cancellationToken),
        };
        var config = new EngineConfig(
            1, new RepositoryRef(cmd.Host, cmd.Owner, cmd.Name, id),
            EngineConfig.GroupByRule, new None(), "local", new None(), new None());
        return ConfigFiles.Save(config, c.Repo) switch
        {
            Error<string> error => await FailAsync(c.Error, error.Reason, Failure),
            Ok<EngineConfig> => await WriteLineOkAsync(c.Out, $"Wrote {path} for {cmd.Owner}/{cmd.Name} (id {id}).", cancellationToken),
        };
    }

    private static async Task<int> ScanAsync(Context c, ScanCommand cmd, CancellationToken cancellationToken)
    {
        var configResult = ConfigFiles.Load(c.Repo);
        if (configResult is not Ok<EngineConfig> okConfig) return await FailResultAsync(c.Error, configResult);
        var config = okConfig.Value;

        var loadedResult = cmd.InputFile switch
        {
            Some<string> inputPath => ScanInputFiles.ReadScanReport(c.FullPath(inputPath.Value)),
            None => cmd.SarifFile switch
            {
                Some<string> sarifPath => ScanInputFiles.ReadSarif(
                    c.FullPath(sarifPath.Value),
                    cmd.Commit switch { Some<string> sha => sha.Value, None => null },
                    c.Repo),
                None => new Error<string>("Give exactly one of --input FILE and --sarif FILE."),
            },
        };
        if (loadedResult is not Ok<LoadedScan> okLoaded) return await FailResultAsync(c.Error, loadedResult);

        return TaskBuilder.Build(okLoaded.Value, config) switch
        {
            Error<string> buildError => await FailAsync(c.Error, buildError.Reason, Failure),
            Ok<ScanResult> built => await SaveAndPrintScanAsync(c, built.Value, cancellationToken),
        };
    }

    private static async Task<int> SaveAndPrintScanAsync(Context c, ScanResult scan, CancellationToken cancellationToken)
    {
        c.State.SaveScan(scan);
        await c.Out.WriteAsync(CliFormatter.FormatScan(scan).AsMemory(), cancellationToken);
        return Success;
    }

    private static async Task<int> SuggestAsync(Context c, SuggestCommand cmd, CancellationToken cancellationToken) =>
        c.State.LoadLatestScan() switch
        {
            Error<string> error => await FailAsync(c.Error, error.Reason, Failure),
            Ok<ScanResult> ok => await WriteTextOkAsync(
                c.Out,
                cmd.Json
                    ? EngineJson.Serialize(ok.Value.Tasks.Select(t => new { t.TaskId, t.ShortId, t.ReadableKey, t.Title, Findings = t.Findings.Length }).ToList())
                    : CliFormatter.FormatSuggest(ok.Value),
                cancellationToken),
        };

    private static async Task<int> ShowAsync(Context c, ShowCommand cmd, CancellationToken cancellationToken) =>
        c.State.LoadLatestScan() switch
        {
            Error<string> error => await FailAsync(c.Error, error.Reason, Failure),
            Ok<ScanResult> scan => TaskSelector.Select(scan.Value, cmd.Selector) switch
            {
                Error<string> error => await FailAsync(c.Error, error.Reason, Failure),
                Ok<TaskRecord> task => await WriteTextOkAsync(
                    c.Out,
                    cmd.Json ? EngineJson.SerializeTask(task.Value) : CliFormatter.FormatShow(scan.Value, task.Value),
                    cancellationToken),
            },
        };

    private static async Task<int> PromptAsync(Context c, PromptCommand cmd, CancellationToken cancellationToken) =>
        c.State.LoadLatestScan() switch
        {
            Error<string> error => await FailAsync(c.Error, error.Reason, Failure),
            Ok<ScanResult> scan => TaskSelector.Select(scan.Value, cmd.Selector) switch
            {
                Error<string> error => await FailAsync(c.Error, error.Reason, Failure),
                Ok<TaskRecord> task => await WriteTextOkAsync(c.Out, TaskRenderer.Prompt(scan.Value, task.Value), cancellationToken),
            },
        };

    private static async Task<int> ExportAsync(Context c, ExportCommand cmd, CancellationToken cancellationToken)
    {
        var scanResult = c.State.LoadLatestScan();
        if (scanResult is not Ok<ScanResult> okScan) return await FailResultAsync(c.Error, scanResult);
        var scan = okScan.Value;

        ImmutableArray<TaskRecord> tasks;
        if (cmd.Selectors.IsEmpty)
        {
            tasks = scan.Tasks;
        }
        else
        {
            var selected = ImmutableArray.CreateBuilder<TaskRecord>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var selector in cmd.Selectors)
            {
                switch (TaskSelector.Select(scan, selector))
                {
                    case Error<string> error:
                        return await FailAsync(c.Error, error.Reason, Failure);
                    case Ok<TaskRecord> ok when seen.Add(ok.Value.TaskId):
                        selected.Add(ok.Value);
                        break;
                    case Ok<TaskRecord>:
                        break;
                }
            }
            tasks = selected.ToImmutable();
        }

        var json = EngineJson.SerializeExport(TaskRenderer.Export(scan, tasks, EngineInfo.Generator));
        switch (cmd.OutputFile)
        {
            case None:
                await c.Out.WriteAsync(json.AsMemory(), cancellationToken);
                break;
            case Some<string> output:
                var full = c.FullPath(output.Value);
                StateFiles.WriteAtomic(full, json);
                await c.Out.WriteLineAsync($"Wrote {tasks.Length} task(s) to {full}.", cancellationToken);
                break;
        }
        return Success;
    }

    private static async Task<int> SyncAsync(Context c, SyncCommand cmd, CancellationToken cancellationToken)
    {
        var configResult = ConfigFiles.Load(c.Repo);
        if (configResult is not Ok<EngineConfig> okConfig) return await FailResultAsync(c.Error, configResult);
        var config = okConfig.Value;

        var state = c.WriterState(config);
        var scanResult = state.LoadLatestScan();
        if (scanResult is not Ok<ScanResult> okScan) return await FailResultAsync(c.Error, scanResult);
        var scan = okScan.Value;
        if (scan.Repository != config.Repository)
        {
            return await FailAsync(c.Error, "The latest scan was made for a different repository configuration; scan again.", Failure);
        }

        var journal = new Journal(state.JournalPath, c.Env.Time);
        IIssueStore store = cmd.RemoteSnapshot switch
        {
            Some<string> snap => new SnapshotIssueStore(c.FullPath(snap.Value)),
            None => c.Env.IssueStore(config.Repository, cmd.Timeout),
        };

        if (!cmd.Apply)
        {
            var plan = Reconciler.Plan(scan, config, await store.ListAsync(cancellationToken), journal.View(), new PlanOptions(cmd.Resolve));
            var text = cmd.Json
                ? EngineJson.Serialize(new
                {
                    plan.RunKey,
                    plan.ScanComplete,
                    DryRun = true,
                    Operations = plan.Operations.Select(o => new
                    {
                        Action = CliFormatter.ActionName(o),
                        o.TaskId,
                        o.ReadableKey,
                        o.Reason,
                        Issues = CliFormatter.OperationNumbers(o),
                    }).ToList(),
                })
                : CliFormatter.FormatPlan(plan, dryRun: true);
            await c.Out.WriteAsync(text.AsMemory(), cancellationToken);
            return plan.NeedsAttention ? NeedsAttention : Success;
        }

        var place = c.Env.Variable("TASK_ENGINE_WRITER") ?? "local";
        if (!string.Equals(place, config.Writer, StringComparison.Ordinal))
        {
            return await FailAsync(c.Error,
                $"This repository's writer is '{config.Writer}', and this process runs as '{place}' (TASK_ENGINE_WRITER). Only the configured writer applies.",
                Failure);
        }
        using var writerLock = WriterLock.Acquire(state.LockPath, c.Env.Time);
        var remoteId = await store.RepositoryIdAsync(cancellationToken);
        if (remoteId != config.Repository.Id)
        {
            return await FailAsync(c.Error,
                $"{config.Repository.FullName} on {config.Repository.Host} has id {remoteId}, the configuration says {config.Repository.Id}. Nothing was written.",
                Failure);
        }
        var applyPlan = Reconciler.Plan(scan, config, await store.ListAsync(cancellationToken), journal.View(), new PlanOptions(cmd.Resolve));
        var results = await new SyncApplier(store, journal).ApplyAsync(applyPlan, cancellationToken);
        var resultsText = cmd.Json
            ? EngineJson.Serialize(results.Select(r => new
            {
                Action = CliFormatter.ActionName(r.Operation),
                r.Operation.TaskId,
                Outcome = CliFormatter.OutcomeName(r.Outcome),
                r.Message,
                Issue = r.Number switch { Some<long> n => (long?)n.Value, None => null },
            }).ToList())
            : CliFormatter.FormatResults(results);
        await c.Out.WriteAsync(resultsText.AsMemory(), cancellationToken);
        if (results.Any(r => r.Outcome == ApplyOutcome.Failed)) return Failure;
        return results.Any(r => r.Outcome is ApplyOutcome.Conflict or ApplyOutcome.Ambiguous) ? NeedsAttention : Success;
    }

    private static async Task<int> JournalListAsync(Context c, JournalListCommand cmd, CancellationToken cancellationToken)
    {
        var configResult = ConfigFiles.Load(c.Repo);
        if (configResult is not Ok<EngineConfig> okConfig) return await FailResultAsync(c.Error, configResult);
        var state = c.WriterState(okConfig.Value);
        var journal = new Journal(state.JournalPath, c.Env.Time);
        var latest = journal.Latest();
        var output = cmd.Json ? EngineJson.SerializeJournalList(latest) : CliFormatter.FormatJournal(latest);
        await c.Out.WriteAsync(output.AsMemory(), cancellationToken);
        return !cmd.Json && !journal.PendingCreates().IsEmpty ? NeedsAttention : Success;
    }

    private static async Task<int> JournalResolveAsync(Context c, JournalResolveCommand cmd, CancellationToken cancellationToken)
    {
        var configResult = ConfigFiles.Load(c.Repo);
        if (configResult is not Ok<EngineConfig> okConfig) return await FailResultAsync(c.Error, configResult);
        var state = c.WriterState(okConfig.Value);
        var journal = new Journal(state.JournalPath, c.Env.Time);
        using var writerLock = WriterLock.Acquire(state.LockPath, c.Env.Time);
        var entry = journal.PendingCreates().FirstOrDefault(e => e.OpId == cmd.OpId);
        if (entry is null)
        {
            return await FailAsync(c.Error, $"No pending create with id {cmd.OpId}. `task-engine journal` lists them.", Failure);
        }
        if (cmd.Abandon)
        {
            journal.Append(cmd.OpId, entry.TaskId, OperationKind.Create, OperationState.Abandoned, detail: "abandoned by a person");
            return await WriteLineOkAsync(c.Out, $"Abandoned {cmd.OpId}. The next sync may plan a new create for this task.", cancellationToken);
        }
        var number = cmd.AdoptIssueNumber switch { Some<long> n => n.Value, None => 0 };
        journal.Append(cmd.OpId, entry.TaskId, OperationKind.Create, OperationState.Confirmed, number, "adopted by a person");
        return await WriteLineOkAsync(c.Out, $"Recorded #{number} for {cmd.OpId}.", cancellationToken);
    }

    private static async Task<int> RunAsync(Context c, RunCommand cmd, CancellationToken cancellationToken)
    {
        var scanResult = c.State.LoadLatestScan();
        if (scanResult is not Ok<ScanResult> okScan) return await FailResultAsync(c.Error, scanResult);
        var scan = okScan.Value;

        var taskResult = TaskSelector.Select(scan, cmd.Selector);
        if (taskResult is not Ok<TaskRecord> okTask) return await FailResultAsync(c.Error, taskResult);
        var task = okTask.Value;

        var repo = Path.TrimEndingDirectorySeparator(c.Repo);
        var worktreeRootResult = ResolveWorktreeRoot(c, repo, cmd.WorktreeRoot);
        if (worktreeRootResult is not Ok<string> okRoot) return await FailResultAsync(c.Error, worktreeRootResult);

        var jobResult = await ClaudeCodeJob.PrepareAsync(c.Repo, c.State, scan, task, okRoot.Value, cmd.Again, c.Env.Time, cancellationToken);
        if (jobResult is not Ok<JobRecord> okJob) return await FailResultAsync(c.Error, jobResult);
        var job = okJob.Value;

        await c.Out.WriteAsync(CliFormatter.FormatJobPrepared(job, cmd.Launch).AsMemory(), cancellationToken);
        if (!cmd.Launch) return Success;

        return await ClaudeCodeJob.LaunchAsync(job, cancellationToken, c.Env.ClaudePath) switch
        {
            Ok<int> exitCode => exitCode.Value,
            Error<string> launchError => await FailAsync(c.Error, launchError.Reason, Failure),
        };
    }

    private static Result<string, string> ResolveWorktreeRoot(Context c, string repo, Option<string> worktreeRootOption) =>
        worktreeRootOption switch
        {
            Some<string> root => new Ok<string>(c.FullPath(root.Value)),
            None => (Path.GetDirectoryName(repo), Path.GetFileName(repo)) switch
            {
                ({ Length: > 0 } parent, { Length: > 0 } repoName) => new Ok<string>(Path.Combine(parent, repoName + ".tasks")),
                _ => new Error<string>($"Cannot derive a default worktree root beside {c.Repo}; pass --worktree-root DIR."),
            },
        };

    private static Task<int> FailResultAsync<T>(TextWriter error, Result<T, string> result) where T : notnull =>
        FailAsync(error, result switch { Error<string> e => e.Reason, Ok<T> => "" }, Failure);

    private static async Task<int> WriteLineOkAsync(TextWriter output, string line, CancellationToken cancellationToken)
    {
        await output.WriteLineAsync(line, cancellationToken);
        return Success;
    }

    private static async Task<int> WriteTextOkAsync(TextWriter output, string text, CancellationToken cancellationToken)
    {
        await output.WriteAsync(text.AsMemory(), cancellationToken);
        return Success;
    }
}
