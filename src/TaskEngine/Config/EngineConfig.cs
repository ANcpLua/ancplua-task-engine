using System.Collections.Immutable;
using System.Globalization;
using System.Text.RegularExpressions;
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
public sealed partial record EngineConfig(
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

    [GeneratedRegex(@"^[a-z0-9](?:[a-z0-9-]*[a-z0-9])?(?:\.[a-z0-9](?:[a-z0-9-]*[a-z0-9])?)*$", RegexOptions.CultureInvariant)]
    private static partial Regex HostPattern();

    public PolicyConfig EffectivePolicy => Policy.Or(new PolicyConfig());

    public ImmutableArray<string> EffectiveLabels => Labels.Or(DefaultLabels);

    public Option<RuleConfig> RuleFor(string ruleId) => Rules switch
    {
        Some<ImmutableDictionary<string, RuleConfig>> s when s.Value.TryGetValue(ruleId, out var rule) => new Some<RuleConfig>(rule),
        Some<ImmutableDictionary<string, RuleConfig>> or None => new None(),
    };

    /// <summary>Hash of the whole configuration in canonical form; part of the RunKey.</summary>
    public Result<string, string> Hash() =>
        CanonicalJson.Hash(CanonicalJson.Array(CanonicalJson.Str("config:v1"), ToCanonicalValue()));

    private CanonicalValue ToCanonicalValue()
    {
        var repository = CanonicalJson.Obj(
            ("host", CanonicalJson.Str(Repository.Host)),
            ("owner", CanonicalJson.Str(Repository.Owner)),
            ("name", CanonicalJson.Str(Repository.Name)),
            ("id", CanonicalJson.Int(Repository.Id)));

        CanonicalValue policy = Policy switch
        {
            Some<PolicyConfig> p => CanonicalJson.Obj(("reopenResolved", CanonicalJson.Bool(p.Value.ReopenResolved))),
            None => CanonicalNull.Instance,
        };

        CanonicalValue labels = Labels switch
        {
            Some<ImmutableArray<string>> l => new CanonicalArray(l.Value.Select(CanonicalJson.Str).ToImmutableArray()),
            None => CanonicalNull.Instance,
        };

        CanonicalValue rules = Rules switch
        {
            Some<ImmutableDictionary<string, RuleConfig>> map => BuildRulesObject(map.Value),
            None => CanonicalNull.Instance,
        };

        var effectivePolicy = CanonicalJson.Obj(("reopenResolved", CanonicalJson.Bool(EffectivePolicy.ReopenResolved)));
        var effectiveLabels = new CanonicalArray(EffectiveLabels.Select(CanonicalJson.Str).ToImmutableArray());

        return CanonicalJson.Obj(
            ("schemaVersion", CanonicalJson.Int(SchemaVersion)),
            ("repository", repository),
            ("grouping", CanonicalJson.Str(Grouping)),
            ("policy", policy),
            ("writer", CanonicalJson.Str(Writer)),
            ("labels", labels),
            ("rules", rules),
            ("effectivePolicy", effectivePolicy),
            ("effectiveLabels", effectiveLabels));
    }

    private static CanonicalObject BuildRulesObject(ImmutableDictionary<string, RuleConfig> rules) =>
        new(ImmutableDictionary<string, CanonicalValue>.Empty.WithComparers(StringComparer.Ordinal).SetItems(
            rules.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => new KeyValuePair<string, CanonicalValue>(
                p.Key,
                CanonicalJson.Obj(
                    ("defectKind", CanonicalJson.OptionalString(p.Value.DefectKind)),
                    ("title", CanonicalJson.OptionalString(p.Value.Title)),
                    ("acceptanceCriteria", p.Value.AcceptanceCriteria switch
                    {
                        Some<ImmutableArray<string>> c => new CanonicalArray(c.Value.Select(CanonicalJson.Str).ToImmutableArray()),
                        None => CanonicalNull.Instance,
                    }))))));

    public Result<EngineConfig, string> Validate(string source)
    {
        if (SchemaVersion != 1)
        {
            return new Error<string>($"{source}: schemaVersion {SchemaVersion.ToString(CultureInfo.InvariantCulture)} is not supported (expected 1).");
        }
        if (Repository.Id <= 0)
        {
            return new Error<string>($"{source}: repository.id must be the repository's numeric GitHub id.");
        }
        if (string.IsNullOrWhiteSpace(Repository.Host)
            || string.IsNullOrWhiteSpace(Repository.Owner)
            || string.IsNullOrWhiteSpace(Repository.Name))
        {
            return new Error<string>($"{source}: repository needs host, owner and name.");
        }
        if (!HostPattern().IsMatch(Repository.Host))
        {
            return new Error<string>($"{source}: repository.host must be a lowercase hostname, not \"{Repository.Host}\".");
        }
        if (Grouping is not (GroupByRule or GroupByFile))
        {
            return new Error<string>($"{source}: grouping must be \"rule\" or \"file\", not \"{Grouping}\".");
        }
        if (string.IsNullOrWhiteSpace(Writer))
        {
            return new Error<string>($"{source}: writer must name the one place allowed to apply.");
        }
        if (Labels.Or([]).Any(string.IsNullOrWhiteSpace))
        {
            return new Error<string>($"{source}: labels must not contain empty or null items.");
        }

        switch (Rules)
        {
            case Some<ImmutableDictionary<string, RuleConfig>> someRules:
                foreach (var (ruleId, rule) in someRules.Value.OrderBy(p => p.Key, StringComparer.Ordinal))
                {
                    if (rule is null)
                    {
                        return new Error<string>($"{source}: rules.{ruleId} must not be null.");
                    }
                    if (rule.DefectKind.IsSome()
                        && (string.IsNullOrWhiteSpace(rule.DefectKind.Or("")) || rule.DefectKind.Or("").Length > 200))
                    {
                        return new Error<string>($"{source}: rules.{ruleId}.defectKind must be 1..200 non-whitespace characters.");
                    }
                    if (rule.Title.IsSome() && string.IsNullOrWhiteSpace(rule.Title.Or("")))
                    {
                        return new Error<string>($"{source}: rules.{ruleId}.title must not be empty.");
                    }
                    if (rule.AcceptanceCriteria.Or([]).Any(string.IsNullOrWhiteSpace))
                    {
                        return new Error<string>($"{source}: rules.{ruleId}.acceptanceCriteria must not contain empty items.");
                    }
                }
                break;
            case None:
                break;
        }
        return new Ok<EngineConfig>(this);
    }
}
