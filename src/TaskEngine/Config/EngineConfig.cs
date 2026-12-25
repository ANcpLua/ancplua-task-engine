using System.Text.Json;
using System.Text.RegularExpressions;
using Ancplua.TaskEngine.Canonical;
using Ancplua.TaskEngine.Model;
using Ancplua.TaskEngine.State;

namespace Ancplua.TaskEngine.Config;

public sealed record PolicyConfig(bool ReopenResolved = true);

public sealed record RuleConfig(string? DefectKind = null, string? Title = null, IReadOnlyList<string>? AcceptanceCriteria = null);

/// <summary>A target repository's <c>.taskengine/config.json</c> (docs/task-engine-spec.md, "Configuration").</summary>
public sealed partial record EngineConfig(
    int SchemaVersion,
    RepositoryRef Repository,
    string Grouping = EngineConfig.GroupByRule,
    PolicyConfig? Policy = null,
    string Writer = "local",
    IReadOnlyList<string>? Labels = null,
    IReadOnlyDictionary<string, RuleConfig>? Rules = null)
{
    public const string GroupByRule = "rule";
    public const string GroupByFile = "file";
    public const string RelativePath = ".taskengine/config.json";
    public static readonly IReadOnlyList<string> DefaultLabels = ["task-engine"];

    public PolicyConfig EffectivePolicy => Policy ?? new PolicyConfig();

    public IReadOnlyList<string> EffectiveLabels => Labels ?? DefaultLabels;

    public RuleConfig? RuleFor(string ruleId) => Rules is not null && Rules.TryGetValue(ruleId, out var rule) ? rule : null;

    /// <summary>Hash of the whole configuration in canonical form; part of the RunKey.</summary>
    public string Hash()
    {
        var node = JsonSerializer.SerializeToNode(this, EngineJson.Options);
        return CanonicalJson.Hash(new object?[] { "config:v1", CanonicalJson.FromNode(node) });
    }

    public static EngineConfig Load(string repositoryRoot)
    {
        var path = Path.Combine(repositoryRoot, RelativePath);
        if (!File.Exists(path))
        {
            throw new EngineException($"No configuration at {path}. Run `task-engine init --owner OWNER --name NAME` first.");
        }
        var config = EngineJson.Deserialize<EngineConfig>(File.ReadAllText(path), path);
        config.Validate(path);
        return config;
    }

    public void Save(string repositoryRoot)
    {
        Validate(RelativePath);
        StateFiles.WriteAtomic(Path.Combine(repositoryRoot, RelativePath), EngineJson.Serialize(this));
    }

    [GeneratedRegex(@"^[a-z0-9](?:[a-z0-9-]*[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]*[a-z0-9])?)*$")]
    private static partial Regex HostPattern();

    public void Validate(string source)
    {
        if (SchemaVersion != 1) throw new EngineException($"{source}: schemaVersion {SchemaVersion} is not supported (expected 1).");
        if (Repository.Id <= 0) throw new EngineException($"{source}: repository.id must be the repository's numeric GitHub id.");
        if (string.IsNullOrWhiteSpace(Repository.Host) || string.IsNullOrWhiteSpace(Repository.Owner) || string.IsNullOrWhiteSpace(Repository.Name))
        {
            throw new EngineException($"{source}: repository needs host, owner and name.");
        }
        if (!HostPattern().IsMatch(Repository.Host))
        {
            throw new EngineException($"{source}: repository.host must be a lowercase hostname, not \"{Repository.Host}\".");
        }
        if (Grouping is not (GroupByRule or GroupByFile)) throw new EngineException($"{source}: grouping must be \"rule\" or \"file\", not \"{Grouping}\".");
        if (string.IsNullOrWhiteSpace(Writer)) throw new EngineException($"{source}: writer must name the one place allowed to apply.");
        if (Rules is not null)
        {
            foreach (var (ruleId, rule) in Rules)
            {
                if (rule.DefectKind is not null && (string.IsNullOrWhiteSpace(rule.DefectKind) || rule.DefectKind.Length > 200))
                {
                    throw new EngineException($"{source}: rules.{ruleId}.defectKind must be 1..200 non-whitespace characters.");
                }
                if (rule.Title is not null && string.IsNullOrWhiteSpace(rule.Title))
                {
                    throw new EngineException($"{source}: rules.{ruleId}.title must not be empty.");
                }
                if (rule.AcceptanceCriteria is not null && rule.AcceptanceCriteria.Any(string.IsNullOrWhiteSpace))
                {
                    throw new EngineException($"{source}: rules.{ruleId}.acceptanceCriteria must not contain empty items.");
                }
            }
        }
    }
}
