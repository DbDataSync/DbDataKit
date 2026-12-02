using System.Text;
using DbDataKit.Config.Yaml;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Operations;

namespace DbDataKit.Agents;

/// <summary>
/// Which agents' calls an agent data rule is about: the <c>match</c> of a rule in <c>data-rules:</c>. Each key that is set must fit the call; a key left out fits every call. <see cref="ModelLocation"/> names the locality of
/// the model provider's connection (<c>cloud</c> or <c>local</c>), so a rule on <c>cloud</c> holds for a provider added after it was written. <see cref="Agent"/> names the kind of agent: <c>outside</c> (an agent
/// through an MCP client) or <c>built-in</c> (the product's own agent on a model provider). Design: docs/agent-tools.md#agent-data-rules
/// </summary>
public sealed record AgentDataMatch(string? Channel = null, string? ModelProvider = null, string? ModelLocation = null, string? Agent = null)
{
    /// <summary>The keys of <c>match</c>, as the file spells them, in the order a rule is written.</summary>
    public static readonly string[] Keys = ["channel", "agent", "model-provider", "model-location"];

    /// <summary>The values of <c>agent</c>: an outside agent through an MCP client, or the product's own agent on a model provider.</summary>
    public static readonly string[] AgentKinds = ["outside", "built-in"];

    /// <summary>The value of the key as the file spells it, or null when the match does not set it.</summary>
    public string? this[string key] => key switch
    {
        "channel" => Channel,
        "model-provider" => ModelProvider,
        "model-location" => ModelLocation,
        "agent" => Agent,
        _ => throw new ArgumentOutOfRangeException(nameof(key), key, "Not a key of an agent data rule's match."),
    };

    /// <summary>The match as one flow mapping of the file: <c>{ model-provider: cloud-model, channel: prod }</c>; <c>{}</c> for a match that sets nothing.</summary>
    public string Yaml
    {
        get
        {
            var set = Keys.Where(k => this[k] is not null).Select(k => $"{k}: {AgentDataRules.YamlName(this[k]!)}").ToList();
            return set.Count == 0 ? "{}" : "{ " + string.Join(", ", set) + " }";
        }
    }

    /// <summary>
    /// Whom the rule is about, in words, as a refusal and the policy editor say it: <c>the model provider 'cloud-model' for the channel 'prod'</c>, <c>every cloud model provider</c>, <c>the channel 'prod'</c>,
    /// <c>every outside agent</c>, <c>every agent</c>.
    /// </summary>
    public string Words
    {
        get
        {
            var who = new List<string>();
            if (Agent is not null) who.Add(Agent == "outside" ? "every outside agent" : "the built-in agent");
            if (ModelProvider is not null) who.Add($"the model provider '{ModelProvider}'" + (ModelLocation is null ? "" : $" when it is a {ModelLocation} one"));
            else if (ModelLocation is not null) who.Add($"every {ModelLocation} model provider");
            if (who.Count == 0) return Channel is null ? "every agent" : $"the channel '{Channel}'";
            return string.Join(" on ", who) + (Channel is null ? "" : $" for the channel '{Channel}'");
        }
    }
}

/// <summary>
/// One action of an agent data rule: which agents' calls it is about (<see cref="Match"/>), the trait of the operations it acts on (<c>reads-data</c>) and its kind (<c>allow</c>, <c>ask</c> or <c>refuse</c>). An item
/// of <c>data-rules:</c> whose <c>actions</c> name several traits gives one of these per trait, each with the item's place in the list (<see cref="Item"/>, from 1). Design: docs/agent-tools.md#agent-data-rules
/// </summary>
public sealed record AgentDataRule(AgentDataMatch Match, string Trait, string Kind)
{
    /// <summary>The place of the rule's item in <c>data-rules:</c>, from 1; 0 for a rule made in code.</summary>
    public int Item { get; init; }

    /// <summary>The rule as a person reads it: <c>reads-data: refuse</c>.</summary>
    public string Setting => $"{Trait}: {Kind}";

    /// <summary>Whom the rule is about, in words: <c>the model provider 'cloud-model' for the channel 'prod'</c>.</summary>
    public string Subject => Match.Words;
}

/// <summary>
/// The agent data rules a host enforces, the file they were set in, and the locality of each model provider the install has now (<see cref="Locations"/>), which a rule on <c>model-location</c> is matched against.
/// <c>From</c> reads them from the install policy (or the policy file as read, which may not read: <see cref="Problem"/>) and the install's model providers.
/// </summary>
/// <param name="Rules">The rules, in no particular order: every one that applies is read and the strictest wins.</param>
/// <param name="Where">Where the rules were set, as a refusal names it: <c>agent-policy.yml</c>.</param>
public sealed record AgentDataRules(IReadOnlyList<AgentDataRule> Rules, string Where)
{
    public static readonly AgentDataRules None = new([], "");

    /// <summary>The traits a rule can act on in this version.</summary>
    public static readonly string[] TraitNames = ["reads-data"];

    /// <summary>The kinds an action takes, loosest first.</summary>
    public static readonly string[] Kinds = [OperationRules.Allow, OperationRules.Ask, OperationRules.Refuse];

    /// <summary>The model providers by name (without regard to case) and the locality of each one's connection: <c>cloud</c> or <c>local</c>.</summary>
    public IReadOnlyDictionary<string, string> Locations { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Why the rules cannot be read, naming the file and its first error (<c>agent-policy.yml does not read, and no agent's call runs until it is fixed: agent-policy.yml:3:1: error DBD-101: ...</c>); null when they read. While it is set, every
    /// agent's call is refused with it, whatever the operation: a file that does not read never loosens what it says.
    /// </summary>
    public string? Problem { get; init; }

    /// <summary>How strict a kind is: allow 0, ask 1, refuse 2.</summary>
    public static int Strictness(string? kind) => kind switch { OperationRules.Refuse => 2, OperationRules.Ask => 1, _ => 0 };

    /// <summary>
    /// The words that say a policy file does not read, naming the file, what follows and its first error: <c>agent-policy.yml does not read, and no agent's call runs until it is fixed: agent-policy.yml:3:1:
    /// error DBD-101: ...</c>. A refusal of an agent's call and the console's refusal to start both say it, each with its own consequence.
    /// </summary>
    /// <param name="where">The policy's file as a refusal names it.</param>
    /// <param name="result">The file as read; its first error is named.</param>
    /// <param name="consequence">What follows while the file does not read.</param>
    public static string Unreadable(string where, AgentPolicyResult result, string consequence = "no agent's call runs until it is fixed")
    {
        ArgumentNullException.ThrowIfNull(result);
        var first = result.Diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error);
        var problem = $"{where} does not read, and {consequence}";
        return first is null ? problem : $"{problem}: {first}";
    }

    /// <summary>
    /// The rules of an install policy file as read (null when the install has no policy file), with the locality of each model provider in <paramref name="providers"/>. A file that does not read gives no rules
    /// and a <see cref="Problem"/> naming the file and its first error.
    /// </summary>
    public static AgentDataRules From(AgentPolicyResult? read, string where, IEnumerable<ModelProviderDefinition> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);
        if (read is null) return From(AgentPolicy.None, where, providers);
        if (read.Ok) return From(read.Policy!, where, providers);
        return From(AgentPolicy.None, where, providers) with { Problem = Unreadable(where, read) };
    }

    /// <summary>The rules of an install policy, with the locality of each model provider in <paramref name="providers"/> for the rules on <c>model-location</c>.</summary>
    /// <param name="policy">The install policy.</param>
    /// <param name="where">The policy's file as a refusal names it.</param>
    /// <param name="providers">The model providers of the install as they are now; a provider added after a rule was written is matched by its locality like the others.</param>
    public static AgentDataRules From(AgentPolicy policy, string where, IEnumerable<ModelProviderDefinition> providers)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(providers);
        var locations = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in providers) locations.TryAdd(p.Name, p.Location);
        return new AgentDataRules(policy.DataRules, where) { Locations = locations };
    }

    /// <summary>A name as a YAML scalar: as it is when it is plain, quoted otherwise.</summary>
    internal static string YamlName(string name) =>
        name.Length > 0 && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') && char.IsAsciiLetterOrDigit(name[0])
            ? name
            : new StringBuilder("\"").Append(name.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal)).Append('"').ToString();
}

/// <summary>
/// The rule stage of the agent data rules (<see cref="IOperationRuleStage"/>). For an operation whose traits say it reads data, it answers with the strictest rule that applies to the call: refuse, then ask, then allow.
/// A rule applies when every key of its match fits the call: <c>channel</c> the call's channel (a call that belongs to no channel fits no rule that names one), <c>agent</c> how the agent connects (<c>outside</c>
/// through an MCP client, <c>built-in</c> on a model provider), <c>model-provider</c> and <c>model-location</c> the model provider the built-in agent runs on. Names compare without regard to case. A built-in agent's
/// call that does not name its model provider fits every <c>model-provider</c> and <c>model-location</c>. The stage only narrows: the role check before it has already allowed the person. When what decides an agent's access cannot be read, it stops every agent's call, whatever the operation and the rules, and says why: while the
/// policy does not read (<see cref="AgentDataRules.Problem"/>), and when the built-in agent's model provider is not among the install's model providers that read (its connection file does not read, or there
/// is none of that name), so its location is not known. Design: docs/agent-tools.md#agent-data-rules
/// </summary>
public sealed class AgentDataRuleStage : IOperationRuleStage
{
    private readonly Func<AgentDataRules> _rules;

    /// <param name="rules">The rules as they are now; called once per agent's call of an operation that reads data, so a host can give a set it reloads when the policy or the model providers change.</param>
    public AgentDataRuleStage(Func<AgentDataRules> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        _rules = rules;
    }

    public AgentDataRuleStage(AgentDataRules rules) : this(() => rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
    }

    public ValueTask<OperationRuleDecision> DecideAsync(Operation operation, OperationCaller caller, JsonObject input, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(caller);
        var set = _rules();
        if (set.Problem is { } problem) return ValueTask.FromResult(OperationRuleDecision.Stop(problem));
        if (ProviderOf(caller) is { } provider && !set.Locations.ContainsKey(provider))
            return ValueTask.FromResult(OperationRuleDecision.Stop($"the location of model provider '{provider}' can't be read"));
        if (!operation.Traits.HasFlag(DbDataKit.Cli.Traits.ReadsData)) return ValueTask.FromResult(OperationRuleDecision.Allow);
        AgentDataRule? ask = null;
        foreach (var rule in set.Rules)
        {
            if (rule.Trait != "reads-data" || !Applies(rule.Match, caller, set)) continue;
            if (rule.Kind == OperationRules.Refuse) return ValueTask.FromResult(OperationRuleDecision.Refuse(Words(rule, caller, set.Where)));
            if (rule.Kind == OperationRules.Ask) ask ??= rule;
        }
        return ValueTask.FromResult(ask is null ? OperationRuleDecision.Allow : OperationRuleDecision.Ask(Words(ask, caller, set.Where)));
    }

    /// <summary>Whether every key of <paramref name="match"/> fits the call.</summary>
    public static bool Applies(AgentDataMatch match, OperationCaller caller, AgentDataRules set)
    {
        ArgumentNullException.ThrowIfNull(match);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(set);
        if (match.Channel is not null && !Same(match.Channel, caller.Channel)) return false;
        var embedded = caller.Connection == OperationConnection.EmbeddedAgent;
        if (match.ModelProvider is not null && !(embedded && (caller.Via is null || Same(match.ModelProvider, caller.Via)))) return false;
        if (match.ModelLocation is not null && !(embedded && (caller.Via is null || (set.Locations.TryGetValue(caller.Via, out var location) && Same(match.ModelLocation, location))))) return false;
        if (match.Agent is not null && !(match.Agent == "outside" ? caller.Connection == OperationConnection.McpClient : embedded)) return false;
        return true;
    }

    /// <summary>The model provider the call's agent runs on, whose rules and location hold for it: the built-in agent's <see cref="OperationCaller.Via"/>; null for an outside agent, whose model runs outside.</summary>
    private static string? ProviderOf(OperationCaller caller) => caller.Connection == OperationConnection.EmbeddedAgent ? caller.Via : null;

    private static bool Same(string name, string? other) => other is not null && string.Equals(name, other, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The rule in words, as the refusal and the audit carry it: the setting, whom it is about and the file. A caller that named no model provider is not told the name of the one whose rule held.
    /// </summary>
    private static string Words(AgentDataRule rule, OperationCaller caller, string where)
    {
        var m = rule.Match;
        var subject = caller.Via is null && m.ModelProvider is not null
            ? "a model provider, which holds for an agent that does not name its model provider" + (m.Channel is null ? "" : $", in the channel '{m.Channel}'")
            : rule.Subject;
        var place = string.IsNullOrEmpty(where) ? "" : $", set in {where}";
        return $"the rule '{rule.Setting}' of {subject}{place}";
    }
}
