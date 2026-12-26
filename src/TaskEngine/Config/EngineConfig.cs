using System.Collections.Immutable;
using System.Globalization;
using Ancplua.TaskEngine.Core.Canonical;
using Ancplua.TaskEngine.Core.Model;
using Fprog;

namespace Ancplua.TaskEngine.Core.Config;

public sealed record PolicyConfig(bool ReopenResolved = true);

public sealed record RuleConfig(
    Option<string> DefectKind,
    Option<string> Title,
    Option<ImmutableArray<string>> AcceptanceCriteria);

/// <summary>A target repository's <c>.taskengine/config.json</c> (docs/task-engine-spec.md, "Configuration").</summary>
public sealed record EngineConfig(
    int SchemaVersion,
    RepositoryRef Repository,
    string Grouping,
    Option<PolicyConfig> Policy,
    string Writer,
    Option<ImmutableArray<string>> Labels,
    Option<ImmutableDictionary<string, RuleConfig>> Rules)
{
    public const string GroupByRule = "rule";
    public const string GroupByFile = "file";
    public const string RelativePath = ".taskengine/config.json";
    public static readonly ImmutableArray<string> DefaultLabels = ["task-engine"];

    public PolicyConfig EffectivePolicy => Policy switch
    {
        Some<PolicyConfig> some => some.Value,
        None => new PolicyConfig(),
    };

    public ImmutableArray<string> EffectiveLabels => Labels switch
    {
        Some<ImmutableArray<string>> some => some.Value,
        None => DefaultLabels,
    };

    public Option<RuleConfig> RuleFor(string ruleId) => Rules switch
    {
        Some<ImmutableDictionary<string, RuleConfig>> some when some.Value.TryGetValue(ruleId, out var rule) => new Some<RuleConfig>(rule),
        Some<ImmutableDictionary<string, RuleConfig>> or None => new None(),
    };

    /// <summary>Hash of the whole configuration in canonical form; part of the RunKey.</summary>
    public Result<string, string> Hash() =>
        CanonicalJson.Hash(CanonicalJson.Array(new CanonicalString("config:v1"), ToCanonicalValue()));

    /// <summary>Canonical JSON representation matching the v1 serialized EngineConfig contract.</summary>
    private CanonicalValue ToCanonicalValue()
    {
        var repository = new CanonicalObject(ImmutableDictionary<string, CanonicalValue>.Empty
            .Add("host", new CanonicalString(Repository.Host))
            .Add("owner", new CanonicalString(Repository.Owner))
            .Add("name", new CanonicalString(Repository.Name))
            .Add("id", new CanonicalInt(Repository.Id)));

        CanonicalValue policyValue = Policy switch
        {
            Some<PolicyConfig> p => new CanonicalObject(ImmutableDictionary<string, CanonicalValue>.Empty
                .Add("reopenResolved", new CanonicalBool(p.Value.ReopenResolved))),
            None => CanonicalNull.Instance,
        };

        var effectivePolicy = new CanonicalObject(ImmutableDictionary<string, CanonicalValue>.Empty
            .Add("reopenResolved", new CanonicalBool(EffectivePolicy.ReopenResolved)));

        CanonicalValue labelsValue = Labels switch
        {
            Some<ImmutableArray<string>> l => new CanonicalArray(l.Value.Select(s => (CanonicalValue)new CanonicalString(s)).ToImmutableArray()),
            None => CanonicalNull.Instance,
        };

        var effectiveLabels = new CanonicalArray(EffectiveLabels.Select(s => (CanonicalValue)new CanonicalString(s)).ToImmutableArray());

        CanonicalValue rulesValue = Rules switch
        {
            Some<ImmutableDictionary<string, RuleConfig>> map => BuildRulesObject(map.Value),
            None => CanonicalNull.Instance,
        };

        return new CanonicalObject(ImmutableDictionary<string, CanonicalValue>.Empty
            .Add("schemaVersion", new CanonicalInt(SchemaVersion))
            .Add("repository", repository)
            .Add("grouping", new CanonicalString(Grouping))
            .Add("policy", policyValue)
            .Add("writer", new CanonicalString(Writer))
            .Add("labels", labelsValue)
            .Add("rules", rulesValue)
            .Add("effectivePolicy", effectivePolicy)
            .Add("effectiveLabels", effectiveLabels));
    }

    private static CanonicalObject BuildRulesObject(ImmutableDictionary<string, RuleConfig> rules)
    {
        var builder = ImmutableDictionary.CreateBuilder<string, CanonicalValue>(StringComparer.Ordinal);
        foreach (var (ruleId, rule) in rules.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            CanonicalValue criteria = rule.AcceptanceCriteria switch
            {
                Some<ImmutableArray<string>> c => new CanonicalArray(c.Value.Select(s => (CanonicalValue)new CanonicalString(s)).ToImmutableArray()),
                None => CanonicalNull.Instance,
            };
            builder[ruleId] = new CanonicalObject(ImmutableDictionary<string, CanonicalValue>.Empty
                .Add("defectKind", CanonicalJson.OptionalString(rule.DefectKind))
                .Add("title", CanonicalJson.OptionalString(rule.Title))
                .Add("acceptanceCriteria", criteria));
        }
        return new CanonicalObject(builder.ToImmutable());
    }

    public Result<EngineConfig, string> Validate(string source)
    {
        if (SchemaVersion != 1) return new Error<string>($"{source}: schemaVersion {SchemaVersion.ToString(CultureInfo.InvariantCulture)} is not supported (expected 1).");
        if (Repository.Id <= 0) return new Error<string>($"{source}: repository.id must be the repository's numeric GitHub id.");
        if (string.IsNullOrWhiteSpace(Repository.Host) || string.IsNullOrWhiteSpace(Repository.Owner) || string.IsNullOrWhiteSpace(Repository.Name))
        {
            return new Error<string>($"{source}: repository needs host, owner and name.");
        }
        if (!IsValidHost(Repository.Host))
        {
            return new Error<string>($"{source}: repository.host must be a lowercase hostname, not \"{Repository.Host}\".");
        }
        if (Grouping is not (GroupByRule or GroupByFile)) return new Error<string>($"{source}: grouping must be \"rule\" or \"file\", not \"{Grouping}\".");
        if (string.IsNullOrWhiteSpace(Writer)) return new Error<string>($"{source}: writer must name the one place allowed to apply.");
        switch (Rules)
        {
            case Some<ImmutableDictionary<string, RuleConfig>> someRules:
                foreach (var (ruleId, rule) in someRules.Value.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    switch (rule.DefectKind)
                    {
                        case Some<string> dk when string.IsNullOrWhiteSpace(dk.Value) || dk.Value.Length > 200:
                            return new Error<string>($"{source}: rules.{ruleId}.defectKind must be 1..200 non-whitespace characters.");
                        case Some<string> or None:
                            break;
                    }
                    switch (rule.Title)
                    {
                        case Some<string> title when string.IsNullOrWhiteSpace(title.Value):
                            return new Error<string>($"{source}: rules.{ruleId}.title must not be empty.");
                        case Some<string> or None:
                            break;
                    }
                    switch (rule.AcceptanceCriteria)
                    {
                        case Some<ImmutableArray<string>> criteria when criteria.Value.Any(string.IsNullOrWhiteSpace):
                            return new Error<string>($"{source}: rules.{ruleId}.acceptanceCriteria must not contain empty items.");
                        case Some<ImmutableArray<string>> or None:
                            break;
                    }
                }
                break;
            case None:
                break;
        }
        return new Ok<EngineConfig>(this);
    }

    private static bool IsValidHost(string host)
    {
        if (host.Length == 0) return false;
        foreach (var label in host.Split('.'))
        {
            if (label.Length == 0) return false;
            if (!IsLowerAlphaNum(label[0]) || !IsLowerAlphaNum(label[label.Length - 1])) return false;
            foreach (var c in label)
            {
                if (!IsLowerAlphaNum(c) && c != '-') return false;
            }
        }
        return true;
    }

    private static bool IsLowerAlphaNum(char c) => c is (>= 'a' and <= 'z') or (>= '0' and <= '9');
}
