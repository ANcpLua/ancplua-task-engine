using System.Globalization;
using System.Text.Json;
using Ancplua.TaskEngine.Config;
using Ancplua.TaskEngine.Discovery;
using Ancplua.TaskEngine.Execution;
using Ancplua.TaskEngine.GitHub;
using Ancplua.TaskEngine.Import;
using Ancplua.TaskEngine.Model;
using Ancplua.TaskEngine.Reconciliation;
using Ancplua.TaskEngine.Rendering;
using Ancplua.TaskEngine.State;

namespace Ancplua.TaskEngine.Cli;

/// <summary>What the CLI needs from the outside world; tests replace each part.</summary>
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

/// <summary>The <c>task-engine</c> commands (docs/task-engine-spec.md, "Commands").</summary>
public static class CommandLine
{
    public const int Success = 0;
    public const int Failure = 1;
    public const int Usage = 2;
    public const int NeedsAttention = 3;

    private static readonly HashSet<string> FlagNames = ["json", "apply", "resolve", "again", "launch", "force", "abandon", "help"];

    private const string HelpText = """
        task-engine: complete, reviewable task documents from a repository's findings.

          init --owner O --name N [--id ID] [--host github.com] [--force]
          scan --input FILE | --sarif FILE [--commit SHA]
          suggest [--json]
          show <task> [--json]
          prompt <task>
          export [<task>...] [--out FILE]
          sync [--remote-snapshot FILE] [--resolve] [--apply] [--json] [--timeout SECONDS]
          journal [--json]
          journal resolve <opId> (--adopt ISSUE | --abandon)
          run <task> [--again] [--launch] [--worktree-root DIR]

        Every command takes --repo DIR (default: the current directory) and --state DIR.
        <task> is a TaskId, a TaskId prefix of at least 6 hex digits, a readable key or a rule id.
        sync without --apply only prints the plan. Exit codes: 0 ok, 1 failure, 2 usage, 3 conflict or blocked.
        Specification: docs/task-engine-spec.md
        """;

    public static async Task<int> RunAsync(IReadOnlyList<string> argv, CliEnvironment env, CancellationToken cancellationToken = default)
    {
        try
        {
            if (argv.Count == 0 || argv[0] is "help" or "--help" or "-h")
            {
                await env.Out.WriteLineAsync(HelpText, cancellationToken);
                return argv.Count == 0 ? Usage : Success;
            }
            var args = Args.Parse(argv, FlagNames);
            if (args.Flag("help"))
            {
                await env.Out.WriteLineAsync(HelpText, cancellationToken);
                return Success;
            }
            var repo = Path.GetFullPath(args.Option("repo") ?? env.CurrentDirectory, env.CurrentDirectory);
            var stateOption = args.Option("state");
            var context = new Context(args, env, repo, stateOption is null ? null : Path.GetFullPath(stateOption, env.CurrentDirectory));
            return args.Command switch
            {
                "init" => await InitAsync(context, cancellationToken),
                "scan" => Scan(context),
                "suggest" => Suggest(context),
                "show" => Show(context),
                "prompt" => Prompt(context),
                "export" => Export(context),
                "sync" => await SyncAsync(context, cancellationToken),
                "journal" => JournalCommand(context),
                "run" => Run(context),
                _ => throw new UsageException($"Unknown command '{args.Command}'. Run `task-engine help`."),
            };
        }
        // The error message is written also when the run was cancelled, so it does not take the token.
        catch (UsageException e)
        {
            await env.Error.WriteLineAsync($"task-engine: {e.Message}", CancellationToken.None);
            return Usage;
        }
        catch (EngineException e)
        {
            await env.Error.WriteLineAsync($"task-engine: {e.Message}", CancellationToken.None);
            return Failure;
        }
        catch (OperationCanceledException)
        {
            await env.Error.WriteLineAsync("task-engine: cancelled.", CancellationToken.None);
            return Failure;
        }
    }

    private sealed record Context(Args Args, CliEnvironment Env, string Repo, string? StateOverride)
    {
        public TextWriter Out => Env.Out;

        /// <summary>Scans and jobs; enough for every command that never writes to GitHub.</summary>
        public StateStore State => StateStore.For(Repo, StateOverride, null, Env.Variable);

        /// <summary>With the journal and the writer lock of the configured repository.</summary>
        public StateStore WriterState(EngineConfig config) => StateStore.For(Repo, StateOverride, config.Repository, Env.Variable);

        public string FullPath(string path) => Path.GetFullPath(path, Env.CurrentDirectory);
    }

    private static async Task<int> InitAsync(Context c, CancellationToken cancellationToken)
    {
        var owner = c.Args.RequiredOption("owner");
        var name = c.Args.RequiredOption("name");
        var idText = c.Args.Option("id");
        var host = c.Args.Option("host") ?? "github.com";
        var force = c.Args.Flag("force");
        c.Args.RejectUnused();

        var path = Path.Combine(c.Repo, EngineConfig.RelativePath);
        if (File.Exists(path) && !force) throw new EngineException($"{path} exists. Pass --force to replace it.");
        var id = idText is null
            ? await GhCliIssueStore.RepositoryIdAsync(host, owner, name, TimeSpan.FromSeconds(30), cancellationToken)
            : long.TryParse(idText, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) ? parsed : throw new UsageException("--id must be a number.");
        var config = new EngineConfig(1, new RepositoryRef(host, owner, name, id));
        ConfigFiles.Save(config, c.Repo);
        await c.Out.WriteLineAsync($"Wrote {path} for {owner}/{name} (id {id}).", cancellationToken);
        return Success;
    }

    private static int Scan(Context c)
    {
        var input = c.Args.Option("input");
        var sarif = c.Args.Option("sarif");
        var commit = c.Args.Option("commit");
        c.Args.RejectUnused();
        if ((input is null) == (sarif is null)) throw new UsageException("Give exactly one of --input FILE and --sarif FILE.");
        if (input is not null && commit is not null) throw new UsageException("--commit applies to --sarif only; a scan report names its commit.");

        var config = ConfigFiles.Load(c.Repo);
        var loaded = input is not null ? ScanInputFiles.ReadScanReport(c.FullPath(input)) : ScanInputFiles.ReadSarif(c.FullPath(sarif!), commit, c.Repo);
        var scan = TaskBuilder.Build(loaded, config);
        c.State.SaveScan(scan);

        var findings = scan.Tasks.Sum(t => t.Findings.Count);
        c.Out.WriteLine($"Scan {Short(scan.Run.RunKey)} of {scan.Repository.FullName} at {scan.Commit[..12]}: "
            + $"{findings} findings in {scan.Tasks.Count} tasks, {(scan.Run.Complete ? "complete" : "INCOMPLETE")} ({scan.Run.Tool}).");
        WriteTaskTable(c.Out, scan);
        return Success;
    }

    private static int Suggest(Context c)
    {
        var json = c.Args.Flag("json");
        c.Args.RejectUnused();
        var scan = c.State.LoadLatestScan();
        if (json)
        {
            c.Out.Write(EngineJson.Serialize(scan.Tasks.Select(t => new { t.TaskId, t.ShortId, t.ReadableKey, t.Title, Findings = t.Findings.Count }).ToList()));
            return Success;
        }
        if (!scan.Run.Complete) c.Out.WriteLine("The latest scan is incomplete: absent findings do not mean fixed.");
        WriteTaskTable(c.Out, scan);
        return Success;
    }

    private static int Show(Context c)
    {
        var json = c.Args.Flag("json");
        c.Args.RejectUnused();
        var scan = c.State.LoadLatestScan();
        var task = TaskSelector.Select(scan, SingleSelector(c.Args));
        if (json)
        {
            c.Out.Write(EngineJson.Serialize(task));
            return Success;
        }
        c.Out.WriteLine(task.Title);
        c.Out.WriteLine($"  key       {task.ReadableKey}");
        c.Out.WriteLine($"  task id   {task.TaskId}");
        c.Out.WriteLine($"  evidence  {task.EvidenceHash}");
        c.Out.WriteLine($"  commit    {scan.Commit}  ({(scan.Run.Complete ? "complete" : "incomplete")} scan, {scan.Run.Tool})");
        c.Out.WriteLine($"  findings  {task.Findings.Count}");
        foreach (var f in task.Findings)
        {
            c.Out.WriteLine($"    {TaskBuilder.SeverityName(f.Severity),-7} {f.Location.Path}:{f.Location.StartLine}  {f.Message.Split('\n')[0]}");
        }
        c.Out.WriteLine("  acceptance criteria");
        var number = 0;
        foreach (var criterion in task.AcceptanceCriteria) c.Out.WriteLine($"    {++number}. {criterion}");
        return Success;
    }

    private static int Prompt(Context c)
    {
        c.Args.RejectUnused();
        var scan = c.State.LoadLatestScan();
        c.Out.Write(TaskRenderer.Prompt(scan, TaskSelector.Select(scan, SingleSelector(c.Args))));
        return Success;
    }

    private static int Export(Context c)
    {
        var output = c.Args.Option("out");
        c.Args.RejectUnused();
        var scan = c.State.LoadLatestScan();
        var tasks = c.Args.Positional.Count == 0
            ? scan.Tasks
            : c.Args.Positional.Select(s => TaskSelector.Select(scan, s)).DistinctBy(t => t.TaskId).ToList();
        var json = EngineJson.Serialize(TaskRenderer.Export(scan, tasks));
        if (output is null)
        {
            c.Out.Write(json);
        }
        else
        {
            StateFiles.WriteAtomic(c.FullPath(output), json);
            c.Out.WriteLine($"Wrote {tasks.Count} task(s) to {c.FullPath(output)}.");
        }
        return Success;
    }

    private static async Task<int> SyncAsync(Context c, CancellationToken cancellationToken)
    {
        var snapshot = c.Args.Option("remote-snapshot");
        var resolve = c.Args.Flag("resolve");
        var apply = c.Args.Flag("apply");
        var json = c.Args.Flag("json");
        var timeoutText = c.Args.Option("timeout");
        c.Args.RejectUnused();
        if (apply && snapshot is not null) throw new UsageException("--apply writes to GitHub; it cannot use --remote-snapshot.");
        var timeout = TimeSpan.FromSeconds(timeoutText is null ? 60 : int.TryParse(timeoutText, out var s) && s > 0 ? s : throw new UsageException("--timeout must be a positive number of seconds."));

        var config = ConfigFiles.Load(c.Repo);
        var state = c.WriterState(config);
        var scan = state.LoadLatestScan();
        if (scan.Repository != config.Repository) throw new EngineException("The latest scan was made for a different repository configuration; scan again.");
        var journal = new Journal(state.JournalPath, c.Env.Time);
        IIssueStore store = snapshot is not null ? new SnapshotIssueStore(c.FullPath(snapshot)) : c.Env.IssueStore(config.Repository, timeout);

        if (!apply)
        {
            var plan = Reconciler.Plan(scan, config, await store.ListAsync(cancellationToken), journal.View(), new PlanOptions(resolve));
            WritePlan(c.Out, plan, json, dryRun: true);
            return plan.NeedsAttention ? NeedsAttention : Success;
        }

        var place = c.Env.Variable("TASK_ENGINE_WRITER") ?? "local";
        if (!string.Equals(place, config.Writer, StringComparison.Ordinal))
        {
            throw new EngineException($"This repository's writer is '{config.Writer}', and this process runs as '{place}' (TASK_ENGINE_WRITER). Only the configured writer applies.");
        }
        using var writerLock = WriterLock.Acquire(state.LockPath, c.Env.Time);
        // The name could now belong to a different repository (deleted and recreated, or transferred).
        var remoteId = await store.RepositoryIdAsync(cancellationToken);
        if (remoteId != config.Repository.Id)
        {
            throw new EngineException($"{config.Repository.FullName} on {config.Repository.Host} has id {remoteId}, the configuration says {config.Repository.Id}. Nothing was written.");
        }
        var applyPlan = Reconciler.Plan(scan, config, await store.ListAsync(cancellationToken), journal.View(), new PlanOptions(resolve));
        var results = await new SyncApplier(store, journal).ApplyAsync(applyPlan, cancellationToken);
        WriteResults(c.Out, results, json);
        if (results.Any(r => r.Outcome == ApplyOutcome.Failed)) return Failure;
        return results.Any(r => r.Outcome is ApplyOutcome.Conflict or ApplyOutcome.Ambiguous) ? NeedsAttention : Success;
    }

    private static int JournalCommand(Context c)
    {
        var state = c.WriterState(ConfigFiles.Load(c.Repo));
        var journal = new Journal(state.JournalPath, c.Env.Time);
        if (c.Args.Positional is ["resolve", var opId])
        {
            var adopt = c.Args.Option("adopt");
            var abandon = c.Args.Flag("abandon");
            c.Args.RejectUnused();
            if ((adopt is null) == !abandon) throw new UsageException("Give exactly one of --adopt ISSUE and --abandon.");
            using var writerLock = WriterLock.Acquire(state.LockPath, c.Env.Time);
            var entry = journal.PendingCreates().FirstOrDefault(e => e.OpId == opId)
                ?? throw new EngineException($"No pending create with id {opId}. `task-engine journal` lists them.");
            if (abandon)
            {
                journal.Append(opId, entry.TaskId, OperationKind.Create, OperationState.Abandoned, detail: "abandoned by a person");
                c.Out.WriteLine($"Abandoned {opId}. The next sync may plan a new create for this task.");
            }
            else
            {
                var number = long.TryParse(adopt, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0
                    ? n
                    : throw new UsageException("--adopt must be a positive issue number.");
                journal.Append(opId, entry.TaskId, OperationKind.Create, OperationState.Confirmed, number, "adopted by a person");
                c.Out.WriteLine($"Recorded #{number} for {opId}.");
            }
            return Success;
        }

        var json = c.Args.Flag("json");
        c.Args.RejectUnused();
        if (c.Args.Positional.Count > 0) throw new UsageException("Use `journal` or `journal resolve <opId> --adopt N | --abandon`.");
        var latest = journal.Latest();
        if (json)
        {
            c.Out.Write(EngineJson.Serialize(latest));
            return Success;
        }
        if (latest.Count == 0) c.Out.WriteLine("The journal is empty.");
        foreach (var e in latest)
        {
            var issue = e.IssueNumber is { } number ? $"#{number}" : "-";
            c.Out.WriteLine($"{e.OpId}  {Name(e.State),-9} {Name(e.Kind),-7} {issue,-6} {Short(e.TaskId)}  {e.At:u}{(e.Detail is null ? "" : "  " + e.Detail)}");
        }
        return journal.PendingCreates().Count > 0 ? NeedsAttention : Success;
    }

    private static int Run(Context c)
    {
        var again = c.Args.Flag("again");
        var launch = c.Args.Flag("launch");
        var root = c.Args.Option("worktree-root");
        c.Args.RejectUnused();
        var scan = c.State.LoadLatestScan();
        var task = TaskSelector.Select(scan, SingleSelector(c.Args));
        var repo = Path.TrimEndingDirectorySeparator(c.Repo);
        string worktreeRoot;
        if (root is not null)
        {
            worktreeRoot = c.FullPath(root);
        }
        else
        {
            var parent = Path.GetDirectoryName(repo);
            var repoName = Path.GetFileName(repo);
            if (string.IsNullOrEmpty(parent) || string.IsNullOrEmpty(repoName))
            {
                throw new EngineException($"Cannot derive a default worktree root beside {c.Repo}; pass --worktree-root DIR.");
            }
            worktreeRoot = Path.Combine(parent, repoName + ".tasks");
        }
        var job = ClaudeCodeJob.Prepare(c.Repo, c.State, scan, task, worktreeRoot, again, c.Env.Time);
        c.Out.WriteLine($"Job {job.JobId[..12]}: worktree {job.Worktree} at {job.Commit[..12]}, prompt {job.PromptFile}.");
        if (!launch)
        {
            c.Out.WriteLine($"Start Claude Code there with: cd {Quote(job.Worktree)} && claude \"$(cat {Quote(job.PromptFile)})\"");
            return Success;
        }
        return ClaudeCodeJob.Launch(job, c.Env.ClaudePath);
    }

    private static string SingleSelector(Args args) => args.Positional switch
    {
        [var one] => one,
        [] => throw new UsageException($"'{args.Command}' needs a task: a TaskId, a prefix, a readable key or a rule id."),
        _ => throw new UsageException($"'{args.Command}' takes one task."),
    };

    private static void WriteTaskTable(TextWriter output, ScanResult scan)
    {
        foreach (var task in scan.Tasks)
        {
            output.WriteLine($"  {task.ShortId}  {task.Findings.Count,3}  {task.ReadableKey}  {task.Title}");
        }
    }

    private static void WritePlan(TextWriter output, Plan plan, bool json, bool dryRun)
    {
        if (json)
        {
            output.Write(EngineJson.Serialize(new
            {
                plan.RunKey,
                plan.ScanComplete,
                DryRun = dryRun,
                Operations = plan.Operations.Select(o => new { Action = ActionName(o), o.TaskId, o.ReadableKey, o.Reason, Issues = Numbers(o) }).ToList(),
            }));
            return;
        }
        output.WriteLine($"Plan for run {Short(plan.RunKey)} ({(plan.ScanComplete ? "complete" : "incomplete")} scan){(dryRun ? ", dry run: nothing is written" : "")}:");
        foreach (var o in plan.Operations) output.WriteLine($"  {ActionName(o),-8} {Short(o.TaskId)}  {o.ReadableKey}  {o.Reason}");
        if (plan.Operations.Count == 0) output.WriteLine("  (no tasks and no managed issues)");
        if (dryRun && plan.HasWrites) output.WriteLine("Run `task-engine sync --apply` to write this plan.");
    }

    private static void WriteResults(TextWriter output, IReadOnlyList<ApplyResult> results, bool json)
    {
        if (json)
        {
            output.Write(EngineJson.Serialize(results.Select(r => new { Action = ActionName(r.Operation), r.Operation.TaskId, Outcome = r.Outcome.ToString().ToLowerInvariant(), r.Message, Issue = r.Number }).ToList()));
            return;
        }
        foreach (var r in results) output.WriteLine($"  {ActionName(r.Operation),-8} {r.Outcome.ToString().ToLowerInvariant(),-9} {Short(r.Operation.TaskId)}  {r.Message}");
    }

    private static string ActionName(PlanOperation operation) => operation switch
    {
        CreateIssue => "create",
        UpdateIssue => "update",
        ReopenIssue => "reopen",
        ResolveIssue => "resolve",
        AdoptIssue => "adopt",
        NoChange => "no-op",
        ReportOnly => "report",
        Conflict => "conflict",
        Blocked => "blocked",
    };

    private static IReadOnlyList<long> Numbers(PlanOperation operation) => operation switch
    {
        UpdateIssue u => [u.Number],
        ReopenIssue r => [r.Number],
        ResolveIssue r => [r.Number],
        AdoptIssue a => [a.Number],
        NoChange { Number: { } n } => [n],
        ReportOnly { Number: { } n } => [n],
        Conflict conflict => conflict.Numbers,
        CreateIssue or Blocked or NoChange or ReportOnly => [],
    };

    private static string Name<T>(T value) where T : struct, Enum => JsonSerializer.Serialize(value, EngineJson.Options).Trim('"');

    private static string Short(string hash) => hash.Length >= 12 ? hash[..12] : hash;

    private static string Quote(string path) => "'" + path.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
}
