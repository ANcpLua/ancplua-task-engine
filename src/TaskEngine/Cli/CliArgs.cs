using System.Collections.Immutable;
using System.Globalization;
using Fprog;

namespace Ancplua.TaskEngine.Core.Cli;

/// <summary>A parsed, validated <c>task-engine</c> CLI command.</summary>
public closed class CliCommand(Option<string> repo, Option<string> state)
{
    public Option<string> Repo { get; } = repo;
    public Option<string> State { get; } = state;
}

public sealed class HelpCommand(int exitCode) : CliCommand(new None(), new None())
{
    public int ExitCode { get; } = exitCode;
}

public sealed class InitCommand(
    Option<string> repo,
    Option<string> state,
    string owner,
    string name,
    Option<long> repositoryId,
    string host,
    bool force) : CliCommand(repo, state)
{
    public string Owner { get; } = owner;
    public string Name { get; } = name;
    public Option<long> RepositoryId { get; } = repositoryId;
    public string Host { get; } = host;
    public bool Force { get; } = force;
}

public sealed class ScanCommand(
    Option<string> repo,
    Option<string> state,
    Option<string> inputFile,
    Option<string> sarifFile,
    Option<string> commit) : CliCommand(repo, state)
{
    public Option<string> InputFile { get; } = inputFile;
    public Option<string> SarifFile { get; } = sarifFile;
    public Option<string> Commit { get; } = commit;
}

public sealed class SuggestCommand(Option<string> repo, Option<string> state, bool json) : CliCommand(repo, state)
{
    public bool Json { get; } = json;
}

public sealed class ShowCommand(Option<string> repo, Option<string> state, string selector, bool json) : CliCommand(repo, state)
{
    public string Selector { get; } = selector;
    public bool Json { get; } = json;
}

public sealed class PromptCommand(Option<string> repo, Option<string> state, string selector) : CliCommand(repo, state)
{
    public string Selector { get; } = selector;
}

public sealed class ExportCommand(
    Option<string> repo,
    Option<string> state,
    ImmutableArray<string> selectors,
    Option<string> outputFile) : CliCommand(repo, state)
{
    public ImmutableArray<string> Selectors { get; } = selectors;
    public Option<string> OutputFile { get; } = outputFile;
}

public sealed class SyncCommand(
    Option<string> repo,
    Option<string> state,
    Option<string> remoteSnapshot,
    bool resolve,
    bool apply,
    bool json,
    TimeSpan timeout) : CliCommand(repo, state)
{
    public Option<string> RemoteSnapshot { get; } = remoteSnapshot;
    public bool Resolve { get; } = resolve;
    public bool Apply { get; } = apply;
    public bool Json { get; } = json;
    public TimeSpan Timeout { get; } = timeout;
}

public sealed class JournalListCommand(Option<string> repo, Option<string> state, bool json) : CliCommand(repo, state)
{
    public bool Json { get; } = json;
}

public sealed class JournalResolveCommand(
    Option<string> repo,
    Option<string> state,
    string opId,
    Option<long> adoptIssueNumber,
    bool abandon) : CliCommand(repo, state)
{
    public string OpId { get; } = opId;
    public Option<long> AdoptIssueNumber { get; } = adoptIssueNumber;
    public bool Abandon { get; } = abandon;
}

public sealed class RunCommand(
    Option<string> repo,
    Option<string> state,
    string selector,
    bool again,
    bool launch,
    Option<string> worktreeRoot) : CliCommand(repo, state)
{
    public string Selector { get; } = selector;
    public bool Again { get; } = again;
    public bool Launch { get; } = launch;
    public Option<string> WorktreeRoot { get; } = worktreeRoot;
}

/// <summary>Pure, immutable strict command-line parser for <c>task-engine</c>.</summary>
public static class CliArgs
{
    public const int Success = 0;
    public const int Failure = 1;
    public const int Usage = 2;
    public const int NeedsAttention = 3;

    private static readonly ImmutableHashSet<string> FlagNames =
        ImmutableHashSet.Create(StringComparer.Ordinal, "json", "apply", "resolve", "again", "launch", "force", "abandon", "help");

    private sealed class RawArgs(
        string command,
        ImmutableArray<string> positional,
        ImmutableSortedDictionary<string, string> options,
        ImmutableSortedSet<string> flags)
    {
        public string Command { get; } = command;
        public ImmutableArray<string> Positional { get; } = positional;
        public ImmutableSortedDictionary<string, string> Options { get; } = options;
        public ImmutableSortedSet<string> Flags { get; } = flags;
    }

    public static Result<CliCommand, string> Parse(ImmutableArray<string> argv)
    {
        if (argv is not [var command, ..]) return new Ok<CliCommand>(new HelpCommand(Usage));
        if (command is "help" or "--help" or "-h") return new Ok<CliCommand>(new HelpCommand(Success));

        var positional = ImmutableArray.CreateBuilder<string>();
        var options = ImmutableSortedDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        var flags = ImmutableSortedSet.CreateBuilder<string>(StringComparer.Ordinal);
        Option<string> pendingOption = new None();

        for (var i = 1; i < argv.Length; i++)
        {
            var token = argv[i];
            switch (pendingOption)
            {
                case Some<string> optName:
                    if (options.ContainsKey(optName.Value)) return new Error<string>($"--{optName.Value} is given twice.");
                    options[optName.Value] = token;
                    pendingOption = new None();
                    break;
                case None:
                    if (token.Length < 3 || !token.StartsWith("--", StringComparison.Ordinal))
                    {
                        positional.Add(token);
                    }
                    else
                    {
                        var name = token[2..];
                        if (FlagNames.Contains(name))
                        {
                            flags.Add(name);
                        }
                        else
                        {
                            pendingOption = new Some<string>(name);
                        }
                    }
                    break;
            }
        }

        switch (pendingOption)
        {
            case Some<string> missing:
                return new Error<string>($"--{missing.Value} needs a value.");
            case None:
                break;
        }

        var raw = new RawArgs(command, positional.ToImmutable(), options.ToImmutable(), flags.ToImmutable());
        if (raw.Flags.Contains("help")) return new Ok<CliCommand>(new HelpCommand(Success));

        var repo = Opt(raw, "repo");
        var state = Opt(raw, "state");

        return raw.Command switch
        {
            "init" => ParseInit(raw, repo, state),
            "scan" => ParseScan(raw, repo, state),
            "suggest" => ParseSuggest(raw, repo, state),
            "show" => ParseShow(raw, repo, state),
            "prompt" => ParsePrompt(raw, repo, state),
            "export" => ParseExport(raw, repo, state),
            "sync" => ParseSync(raw, repo, state),
            "journal" => ParseJournal(raw, repo, state),
            "run" => ParseRun(raw, repo, state),
            _ => new Error<string>($"Unknown command '{raw.Command}'. Run `task-engine help`."),
        };
    }

    private static Result<CliCommand, string> ParseInit(RawArgs raw, Option<string> repo, Option<string> state) =>
        Opt(raw, "owner") switch
        {
            None => new Error<string>("--owner is required."),
            Some<string> owner => Opt(raw, "name") switch
            {
                None => new Error<string>("--name is required."),
                Some<string> name => CheckAllowed(raw, ["repo", "state", "owner", "name", "id", "host", "force"]) switch
                {
                    Some<string> bad => new Error<string>(bad.Value),
                    None => ParseOptionalLong(Opt(raw, "id"), "--id must be a number.", requirePositive: false) switch
                    {
                        Error<string> error => new Error<string>(error.Reason),
                        Ok<Option<long>> parsedId => new Ok<CliCommand>(new InitCommand(
                            repo,
                            state,
                            owner.Value,
                            name.Value,
                            parsedId.Value,
                            Opt(raw, "host") switch { Some<string> h => h.Value, None => "github.com" },
                            raw.Flags.Contains("force"))),
                    },
                },
            },
        };

    private static Result<CliCommand, string> ParseScan(RawArgs raw, Option<string> repo, Option<string> state)
    {
        var input = Opt(raw, "input");
        var sarif = Opt(raw, "sarif");
        var commit = Opt(raw, "commit");
        return CheckAllowed(raw, ["repo", "state", "input", "sarif", "commit"]) switch
        {
            Some<string> bad => new Error<string>(bad.Value),
            None => (IsSome(input), IsSome(sarif), IsSome(commit)) switch
            {
                (true, true, _) or (false, false, _) => new Error<string>("Give exactly one of --input FILE and --sarif FILE."),
                (true, false, true) => new Error<string>("--commit applies to --sarif only; a scan report names its commit."),
                _ => new Ok<CliCommand>(new ScanCommand(repo, state, input, sarif, commit)),
            },
        };
    }

    private static Result<CliCommand, string> ParseSuggest(RawArgs raw, Option<string> repo, Option<string> state) =>
        CheckAllowed(raw, ["repo", "state", "json"]) switch
        {
            Some<string> bad => new Error<string>(bad.Value),
            None => new Ok<CliCommand>(new SuggestCommand(repo, state, raw.Flags.Contains("json"))),
        };

    private static Result<CliCommand, string> ParseShow(RawArgs raw, Option<string> repo, Option<string> state) =>
        CheckAllowed(raw, ["repo", "state", "json"]) switch
        {
            Some<string> bad => new Error<string>(bad.Value),
            None => SingleSelector(raw) switch
            {
                Ok<string> selector => new Ok<CliCommand>(new ShowCommand(repo, state, selector.Value, raw.Flags.Contains("json"))),
                Error<string> error => new Error<string>(error.Reason),
            },
        };

    private static Result<CliCommand, string> ParsePrompt(RawArgs raw, Option<string> repo, Option<string> state) =>
        CheckAllowed(raw, ["repo", "state"]) switch
        {
            Some<string> bad => new Error<string>(bad.Value),
            None => SingleSelector(raw) switch
            {
                Ok<string> selector => new Ok<CliCommand>(new PromptCommand(repo, state, selector.Value)),
                Error<string> error => new Error<string>(error.Reason),
            },
        };

    private static Result<CliCommand, string> ParseExport(RawArgs raw, Option<string> repo, Option<string> state) =>
        CheckAllowed(raw, ["repo", "state", "out"]) switch
        {
            Some<string> bad => new Error<string>(bad.Value),
            None => new Ok<CliCommand>(new ExportCommand(repo, state, raw.Positional, Opt(raw, "out"))),
        };

    private static Result<CliCommand, string> ParseSync(RawArgs raw, Option<string> repo, Option<string> state)
    {
        var snapshot = Opt(raw, "remote-snapshot");
        var resolve = raw.Flags.Contains("resolve");
        var apply = raw.Flags.Contains("apply");
        var json = raw.Flags.Contains("json");
        var timeoutOpt = Opt(raw, "timeout");
        return CheckAllowed(raw, ["repo", "state", "remote-snapshot", "resolve", "apply", "json", "timeout"]) switch
        {
            Some<string> bad => new Error<string>(bad.Value),
            None when apply && IsSome(snapshot) => new Error<string>("--apply writes to GitHub; it cannot use --remote-snapshot."),
            None => ParseTimeout(timeoutOpt) switch
            {
                Error<string> error => new Error<string>(error.Reason),
                Ok<TimeSpan> timeout => new Ok<CliCommand>(new SyncCommand(repo, state, snapshot, resolve, apply, json, timeout.Value)),
            },
        };
    }

    private static Result<CliCommand, string> ParseJournal(RawArgs raw, Option<string> repo, Option<string> state)
    {
        if (raw.Positional is ["resolve", var opId])
        {
            var adoptOpt = Opt(raw, "adopt");
            var abandon = raw.Flags.Contains("abandon");
            return CheckAllowed(raw, ["repo", "state", "adopt", "abandon"]) switch
            {
                Some<string> bad => new Error<string>(bad.Value),
                None when IsSome(adoptOpt) == abandon => new Error<string>("Give exactly one of --adopt ISSUE and --abandon."),
                None => ParseOptionalLong(adoptOpt, "--adopt must be a positive issue number.", requirePositive: true) switch
                {
                    Error<string> error => new Error<string>(error.Reason),
                    Ok<Option<long>> issueNumber => new Ok<CliCommand>(new JournalResolveCommand(repo, state, opId, issueNumber.Value, abandon)),
                },
            };
        }

        return CheckAllowed(raw, ["repo", "state", "json"]) switch
        {
            Some<string> badList => new Error<string>(badList.Value),
            None when !raw.Positional.IsEmpty => new Error<string>("Use `journal` or `journal resolve <opId> --adopt N | --abandon`."),
            None => new Ok<CliCommand>(new JournalListCommand(repo, state, raw.Flags.Contains("json"))),
        };
    }

    private static Result<CliCommand, string> ParseRun(RawArgs raw, Option<string> repo, Option<string> state) =>
        CheckAllowed(raw, ["repo", "state", "again", "launch", "worktree-root"]) switch
        {
            Some<string> bad => new Error<string>(bad.Value),
            None => SingleSelector(raw) switch
            {
                Ok<string> selector => new Ok<CliCommand>(new RunCommand(repo, state, selector.Value, raw.Flags.Contains("again"), raw.Flags.Contains("launch"), Opt(raw, "worktree-root"))),
                Error<string> error => new Error<string>(error.Reason),
            },
        };

    private static Result<TimeSpan, string> ParseTimeout(Option<string> timeoutOpt) => timeoutOpt switch
    {
        None => new Ok<TimeSpan>(TimeSpan.FromSeconds(60)),
        Some<string> t when int.TryParse(t.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            => new Ok<TimeSpan>(TimeSpan.FromSeconds(seconds)),
        Some<string> => new Error<string>("--timeout must be a positive number of seconds."),
    };

    private static Result<Option<long>, string> ParseOptionalLong(Option<string> option, string errorMessage, bool requirePositive) => option switch
    {
        None => new Ok<Option<long>>(new None()),
        Some<string> text when long.TryParse(text.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && (!requirePositive || n > 0)
            => new Ok<Option<long>>(new Some<long>(n)),
        Some<string> => new Error<string>(errorMessage),
    };

    private static Option<string> Opt(RawArgs raw, string name) =>
        raw.Options.TryGetValue(name, out var value) ? new Some<string>(value) : new None();

    private static bool IsSome(Option<string> option) => option switch
    {
        Some<string> => true,
        None => false,
    };

    private static Option<string> CheckAllowed(RawArgs raw, ImmutableArray<string> allowed)
    {
        var allowedSet = allowed.ToImmutableHashSet(StringComparer.Ordinal);
        var unknown = raw.Options.Keys
            .Concat(raw.Flags)
            .Where(n => !allowedSet.Contains(n))
            .Order(StringComparer.Ordinal)
            .ToImmutableArray();
        return unknown.IsEmpty
            ? new None()
            : new Some<string>($"Unknown option for '{raw.Command}': {string.Join(", ", unknown.Select(n => "--" + n))}.");
    }

    private static Result<string, string> SingleSelector(RawArgs raw) => raw.Positional switch
    {
        [var one] => new Ok<string>(one),
        [] => new Error<string>($"'{raw.Command}' needs a task: a TaskId, a prefix, a readable key or a rule id."),
        _ => new Error<string>($"'{raw.Command}' takes one task."),
    };
}
