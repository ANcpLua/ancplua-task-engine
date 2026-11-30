namespace Ancplua.TaskEngine.Cli;

/// <summary>Thrown for a command line the CLI cannot use; exit code 2.</summary>
public sealed class UsageException(string message) : Exception(message);

/// <summary>
/// A small, strict command-line parser: one command, positional arguments, <c>--name value</c> options
/// and <c>--flag</c> switches. Unknown options are errors, so a typo never runs a different command.
/// </summary>
public sealed class Args
{
    private readonly Dictionary<string, string> options = new(StringComparer.Ordinal);
    private readonly HashSet<string> flags = new(StringComparer.Ordinal);
    private readonly HashSet<string> used = new(StringComparer.Ordinal);

    public string Command { get; }

    public IReadOnlyList<string> Positional { get; }

    private Args(string command, List<string> positional) => (Command, Positional) = (command, positional);

    /// <param name="flagNames">Options that take no value.</param>
    public static Args Parse(IReadOnlyList<string> argv, IReadOnlySet<string> flagNames)
    {
        if (argv.Count == 0) throw new UsageException("No command given.");
        var positional = new List<string>();
        var args = new Args(argv[0], positional);
        for (var i = 1; i < argv.Count; i++)
        {
            var token = argv[i];
            if (!token.StartsWith("--", StringComparison.Ordinal) || token == "--")
            {
                positional.Add(token);
                continue;
            }
            var name = token[2..];
            if (flagNames.Contains(name))
            {
                args.flags.Add(name);
            }
            else
            {
                if (i + 1 >= argv.Count) throw new UsageException($"--{name} needs a value.");
                if (!args.options.TryAdd(name, argv[++i])) throw new UsageException($"--{name} is given twice.");
            }
        }
        return args;
    }

    public string? Option(string name)
    {
        used.Add(name);
        return options.GetValueOrDefault(name);
    }

    public string RequiredOption(string name) => Option(name) ?? throw new UsageException($"--{name} is required.");

    public bool Flag(string name)
    {
        used.Add(name);
        return flags.Contains(name);
    }

    /// <summary>Fails on options the command did not ask for.</summary>
    public void RejectUnused()
    {
        var unknown = options.Keys.Concat(flags).Where(n => !used.Contains(n)).Order(StringComparer.Ordinal).ToList();
        if (unknown.Count > 0) throw new UsageException($"Unknown option for '{Command}': {string.Join(", ", unknown.Select(n => "--" + n))}.");
    }
}
