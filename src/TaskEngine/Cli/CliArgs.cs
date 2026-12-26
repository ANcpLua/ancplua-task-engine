using System.Collections.Immutable;
using System.Globalization;
using Fprog;

namespace Ancplua.TaskEngine.Core.Cli;

/// <summary>Pure, immutable strict command-line parser for <c>task-engine</c>.</summary>
public sealed class CliArgs(
    string command,
    ImmutableArray<string> positional,
    ImmutableSortedDictionary<string, string> options,
    ImmutableSortedSet<string> flags)
{
    public const int Success = 0;
    public const int Failure = 1;
    public const int Usage = 2;
    public const int NeedsAttention = 3;

    private static readonly ImmutableHashSet<string> FlagNames =
        ImmutableHashSet.Create(StringComparer.Ordinal, "json", "apply", "resolve", "again", "launch", "force", "abandon", "help");

    public string Command { get; } = command;
    public ImmutableArray<string> Positional { get; } = positional;
    public ImmutableSortedDictionary<string, string> Options { get; } = options;
    public ImmutableSortedSet<string> Flags { get; } = flags;

    public Option<string> Option(string name) =>
        Options.TryGetValue(name, out var value) ? new Some<string>(value) : new None();

    public bool Flag(string name) => Flags.Contains(name);

    public Result<string, string> RequiredOption(string name) => Option(name) switch
    {
        Some<string> value => new Ok<string>(value.Value),
        None => new Error<string>($"--{name} is required."),
    };

    public Option<string> CheckAllowed(params string[] allowed)
    {
        var allowedSet = allowed.ToImmutableHashSet(StringComparer.Ordinal);
        var unknown = Options.Keys
            .Concat(Flags)
            .Where(name => !allowedSet.Contains(name))
            .Order(StringComparer.Ordinal)
            .ToImmutableArray();
        return unknown.IsEmpty
            ? new None()
            : new Some<string>($"Unknown option for '{Command}': {string.Join(", ", unknown.Select(name => "--" + name))}.");
    }

    public Result<string, string> SingleSelector() => Positional switch
    {
        [var one] => new Ok<string>(one),
        [] => new Error<string>($"'{Command}' needs a task: a TaskId, a prefix, a readable key or a rule id."),
        _ => new Error<string>($"'{Command}' takes one task."),
    };

    public static Result<CliArgs, string> Parse(ImmutableArray<string> argv)
    {
        if (argv is not [var command, ..])
        {
            return new Error<string>("No command given.");
        }

        var positional = ImmutableArray.CreateBuilder<string>();
        var options = ImmutableSortedDictionary.CreateBuilder<string, string>(StringComparer.Ordinal);
        var flags = ImmutableSortedSet.CreateBuilder<string>(StringComparer.Ordinal);
        Option<string> pending = new None();

        for (var i = 1; i < argv.Length; i++)
        {
            var token = argv[i];
            switch (pending)
            {
                case Some<string> optName:
                    if (options.ContainsKey(optName.Value))
                    {
                        return new Error<string>($"--{optName.Value} is given twice.");
                    }
                    options[optName.Value] = token;
                    pending = new None();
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
                            pending = new Some<string>(name);
                        }
                    }
                    break;
            }
        }

        return pending switch
        {
            Some<string> missing => new Error<string>($"--{missing.Value} needs a value."),
            None => new Ok<CliArgs>(new CliArgs(command, positional.ToImmutable(), options.ToImmutable(), flags.ToImmutable())),
        };
    }

    public static Result<Option<long>, string> ParseOptionalLong(Option<string> opt, string error, bool requirePositive) => opt switch
    {
        None => new Ok<Option<long>>(new None()),
        Some<string> text when long.TryParse(text.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && (!requirePositive || n > 0)
            => new Ok<Option<long>>(new Some<long>(n)),
        Some<string> => new Error<string>(error),
    };

    public static Result<TimeSpan, string> ParseTimeout(Option<string> opt) => opt switch
    {
        None => new Ok<TimeSpan>(TimeSpan.FromSeconds(60)),
        Some<string> text when int.TryParse(text.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            => new Ok<TimeSpan>(TimeSpan.FromSeconds(seconds)),
        Some<string> => new Error<string>("--timeout must be a positive number of seconds."),
    };
}
