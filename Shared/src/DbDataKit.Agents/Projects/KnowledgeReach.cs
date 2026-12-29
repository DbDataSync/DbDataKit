using DbDataKit.Knowledge;

namespace DbDataKit.Agents.Projects;

/// <summary>Whether a knowledge item reaches an agent: <see cref="Reach"/> is one of <see cref="KnowledgeReach"/>'s words, <see cref="Why"/> says why in a sentence.</summary>
public sealed record InstructionReach(string Agent, string Reach, string Why);

/// <summary>
/// Which agents a knowledge item reaches, decided by the same scope matching an agent's turn uses (<see cref="BoundKnowledgeProvider"/>): <c>given</c> from the start of every conversation, <c>in-play</c> once the work touches what it is about,
/// <c>search</c> for a reference (found by search, never given by scope) or <c>none</c>.
/// </summary>
public static class KnowledgeReach
{
    public const string Given = "given";
    public const string InPlay = "in-play";
    public const string Search = "search";
    public const string None = "none";

    // the subject types an agent's scopes name (AgentScopes); a product, a tag or a property has no scope kind
    private static readonly Dictionary<string, string> ScopeKinds = new(StringComparer.Ordinal)
    {
        ["semantic-model"] = "semantic-models", ["store-model"] = "store-models", ["build-project"] = "build-projects", ["connection"] = "connections", ["app"] = "apps", ["integration"] = "integrations",
    };

    /// <param name="item">The item.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="source">The knowledge source the item is in, as the agent's <c>knowledge.from</c> names it.</param>
    public static InstructionReach Of(KnowledgeItem item, AgentDefinition agent, string source)
    {
        InstructionReach Say(string reach, string why) => new(agent.Name, reach, why);
        var audience = agent.Audience == AgentAudience.BackEnd ? "back-end" : "front-end";
        if ((agent.Knowledge.From.Count > 0 && !agent.Knowledge.From.Contains(source, StringComparer.Ordinal)) || agent.Knowledge.Exclude.Contains(source, StringComparer.Ordinal))
            return Say(None, $"The agent's `knowledge` leaves out the {source} knowledge.");
        if (agent.Knowledge.Exclude.Contains(item.Id, StringComparer.Ordinal)) return Say(None, "The agent's `knowledge.exclude` names it.");
        if (!item.For.Includes(audience, agent.Name, null))
            return Say(None, item.For.Includes(audience, null, null) ? "It is for other agents." : $"It is not for {audience} agents.");
        if (item.Role == KnowledgeRole.Reference)
            return agent.Knowledge.Always.Contains(item.Id, StringComparer.Ordinal)
                ? Say(Given, "The agent's `knowledge.always` names it.")
                : Say(Search, "A reference: the agent finds it by search when it is relevant.");
        var bound = BoundKnowledgeProvider.Bind(agent, [new KnowledgeSource(source, [item])], AgentScopes.InPlay(agent));
        if (bound.All.Any()) return Say(Given, item.About.Count == 0 ? "It is about nothing in particular, so it applies everywhere." : "Something it is about is in the agent's scopes.");
        // a subject of a kind the agent's scopes list by name, and not among them, never comes into play
        var reachable = item.About.Where(s => !ScopeKinds.TryGetValue(s.Type, out var kind) || agent.Scopes.FirstOrDefault(c => c.Kind == kind) is not { All: false }).ToList();
        return reachable.Count > 0
            ? Say(InPlay, $"Given once the work touches {string.Join(" or ", reachable.Select(s => s.Key))}.")
            : Say(None, "The agent's scopes do not include anything it is about.");
    }
}
