using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Operations;

namespace DbDataKit.Agents;

/// <summary>What an agent data rule is set on: a channel, a model provider (an embedded agent's model) or an MCP client (an outside agent).</summary>
public enum AgentDataSource
{
    Channel,
    ModelProvider,
    McpClient,
}

/// <summary>
/// One agent data rule: on what it is set (<see cref="Source"/> and <see cref="Name"/>), the trait of the operations it is about (<c>reads-data</c>) and its kind (<c>allow</c> or <c>refuse</c>; <c>ask</c> only
/// from the earlier <c>cloud-providers</c> form). A rule of a model provider or an MCP client may hold in one channel only (<see cref="Channel"/>). Design: docs/agent-tools.md#agent-data-rules
/// </summary>
public sealed record AgentDataRule(AgentDataSource Source, string Name, string Trait, string Kind)
{
    /// <summary>The channel a model provider's or an MCP client's rule holds in; null when it holds in every channel. A channel's own rule has none.</summary>
    public string? Channel { get; init; }

    /// <summary>True for a rule read from the earlier form <c>data-rules: cloud-providers</c>: one such rule per cloud model provider.</summary>
    public bool FromCloudProviders { get; init; }

    /// <summary>The rule as a person reads it: <c>reads-data: refuse</c>.</summary>
    public string Setting => $"{Trait}: {Kind}";

    /// <summary>The section of the install policy that holds rules of this source.</summary>
    public string Section => FromCloudProviders ? "cloud-providers" : AgentDataRules.SectionOf(Source);

    /// <summary>What the rule is set on, in words: <c>the model provider 'cloud-model' for the channel 'prod'</c>.</summary>
    public string Subject => (Source switch
    {
        AgentDataSource.Channel => $"the channel '{Name}'",
        AgentDataSource.ModelProvider => $"the model provider '{Name}'",
        _ => $"the MCP client '{Name}'",
    }) + (Channel is null ? "" : $" for the channel '{Channel}'");
}

/// <summary>
/// The agent data rules a host enforces and the file they were set in. <see cref="From"/> reads them from the install policy; the earlier form <c>data-rules: cloud-providers: { reads-data: ... }</c>
/// becomes one rule per model provider whose definition says it is a cloud one, so the stage reads every rule in one shape.
/// </summary>
/// <param name="Rules">The rules, in no particular order: the strictest that applies wins.</param>
/// <param name="Where">Where the rules were set, as a refusal names it: <c>agent-policy.yml</c>.</param>
public sealed record AgentDataRules(IReadOnlyList<AgentDataRule> Rules, string Where)
{
    public static readonly AgentDataRules None = new([], "");

    /// <summary>The traits a rule can name in this version.</summary>
    public static readonly string[] TraitNames = ["reads-data"];

    /// <summary>The kinds a rule of this version takes.</summary>
    public static readonly string[] Kinds = [OperationRules.Allow, OperationRules.Refuse];

    public static string SectionOf(AgentDataSource source) => source switch
    {
        AgentDataSource.Channel => "channels",
        AgentDataSource.ModelProvider => "model-providers",
        _ => "mcp-clients",
    };

    /// <summary>The rules of an install policy, with its earlier <c>cloud-providers</c> rule as a rule of each cloud model provider in <paramref name="providers"/>.</summary>
    /// <param name="policy">The install policy.</param>
    /// <param name="where">The policy's file as a refusal names it.</param>
    /// <param name="providers">The model providers of the install; only the cloud ones get the earlier rule.</param>
    public static AgentDataRules From(AgentPolicy policy, string where, IEnumerable<ModelProviderDefinition> providers)
    {
        ArgumentNullException.ThrowIfNull(policy);
        ArgumentNullException.ThrowIfNull(providers);
        var rules = new List<AgentDataRule>(policy.DataRules);
        if (policy.CloudReadsData != DataRule.Allow)
        {
            var kind = policy.CloudReadsData == DataRule.Refuse ? OperationRules.Refuse : OperationRules.Ask;
            rules.AddRange(providers.Where(p => p.Cloud).Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(name => new AgentDataRule(AgentDataSource.ModelProvider, name, "reads-data", kind) { FromCloudProviders = true }));
        }
        return new AgentDataRules(rules, where);
    }
}

/// <summary>
/// The rule stage of the agent data rules (<see cref="IOperationRuleStage"/>). For an operation whose traits say it reads data, it answers with the strictest rule that applies to the call: refuse, then
/// ask, then allow. A rule applies when it is set on the call's channel, or on the model provider (an embedded agent) or the MCP client (an outside agent) the call runs through, in every channel or
/// in the call's channel. Names compare without regard to case. A call that does not name its model provider or MCP client is held to every rule of that kind. The stage only narrows: the role
/// check before it has already allowed the person. Design: docs/agent-tools.md#agent-data-rules
/// </summary>
public sealed class AgentDataRuleStage : IOperationRuleStage
{
    private readonly Func<AgentDataRules> _rules;

    /// <param name="rules">The rules as they are now; called once per agent's call of an operation that reads data, so a host can give a set it reloads when the policy changes.</param>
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
        if (!operation.Traits.HasFlag(DbDataKit.Cli.Traits.ReadsData)) return ValueTask.FromResult(OperationRuleDecision.Allow);
        var set = _rules();
        AgentDataRule? ask = null;
        foreach (var rule in set.Rules)
        {
            if (rule.Trait != "reads-data" || !Applies(rule, caller)) continue;
            if (rule.Kind == OperationRules.Refuse) return ValueTask.FromResult(OperationRuleDecision.Refuse(Words(rule, caller, set.Where)));
            if (rule.Kind == OperationRules.Ask) ask ??= rule;
        }
        return ValueTask.FromResult(ask is null ? OperationRuleDecision.Allow : OperationRuleDecision.Ask(Words(ask, caller, set.Where)));
    }

    private static bool Applies(AgentDataRule rule, OperationCaller caller)
    {
        if (rule.Channel is not null && !Same(rule.Channel, caller.Channel)) return false;
        return rule.Source switch
        {
            AgentDataSource.Channel => Same(rule.Name, caller.Channel),
            AgentDataSource.ModelProvider => caller.Connection == OperationConnection.EmbeddedAgent && (caller.Via is null || Same(rule.Name, caller.Via)),
            _ => caller.Connection == OperationConnection.McpClient && (caller.Via is null || Same(rule.Name, caller.Via)),
        };
    }

    private static bool Same(string name, string? other) => other is not null && string.Equals(name, other, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The rule in words, as the refusal and the audit carry it: the setting, what it is set on and the file. A caller that named no model provider or MCP client is not told the name of the one whose rule
    /// held, only its kind.
    /// </summary>
    private static string Words(AgentDataRule rule, OperationCaller caller, string where)
    {
        var subject = rule.Source != AgentDataSource.Channel && caller.Via is null
            ? (rule.Source == AgentDataSource.ModelProvider ? "a model provider, which holds for an agent that does not name its model provider" : "an MCP client, which holds for an agent that does not name its MCP client")
              + (rule.Channel is null ? "" : $", in the channel '{rule.Channel}'")
            : rule.Subject;
        var place = string.IsNullOrEmpty(where) ? "" : $", set in {where}";
        return $"the rule '{rule.Setting}' of {subject}{place}{(rule.FromCloudProviders ? " under data-rules: cloud-providers" : "")}";
    }
}
