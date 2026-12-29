using System.Globalization;
using DbDataKit.Agents;
using DbDataKit.State;

namespace DbDataKit.Runner.Scheduler;

/// <summary>The definitions a run is given and the model each of its agents is bound to (<see cref="TaskStart.Definitions"/>, <see cref="TaskStart.AgentModels"/>).</summary>
public sealed record RunDefinitionSet(IReadOnlyDictionary<string, int> Definitions, IReadOnlyDictionary<string, string> AgentModels)
{
    public static readonly RunDefinitionSet None = new(new Dictionary<string, int>(), new Dictionary<string, string>());
}

/// <summary>A definition a run needs is not active in its channel, or an agent's model slot is not bound there; the message names it, the channel and what to do.</summary>
public sealed class RunDefinitionsException(string message) : InvalidOperationException(message);

/// <summary>
/// What a run of a package is given besides its slots: the agents the package version depends on (<c>depends_on: [agent:triage]</c>), with the skills and subagents each of those depends on, at the version active in the run's channel
/// when the run starts, and for each agent the model its slot (<c>model:&lt;slot&gt;</c>) is bound to in that channel. A run of the built-in package <c>dbdatakit-agents</c> is given the agent its input <c>agent</c> names.
/// Design: docs/agent-tools.md#unattended-agents-on-a-runner
/// </summary>
public static class RunDefinitions
{
    /// <summary>The runner's built-in package that runs an agent's evaluation set.</summary>
    public const string EvaluationPackage = "dbdatakit-agents";

    /// <summary>The input of a run of <see cref="EvaluationPackage"/> that names the agent.</summary>
    public const string AgentInput = "agent";

    /// <summary>The kinds a run is given: the rest of a package's <c>depends_on</c> is not the run's to read.</summary>
    private static readonly string[] Given = [AgentDefinitions.Agent, AgentDefinitions.Skill];

    /// <summary>The definitions of a run whose package version depends on <paramref name="dependsOn"/>; throws <see cref="RunDefinitionsException"/> naming the first that cannot be given.</summary>
    public static RunDefinitionSet Resolve(DefinitionStore store, DefinitionPublisher publisher, string channel, IEnumerable<string> dependsOn)
    {
        var definitions = new Dictionary<string, int>(StringComparer.Ordinal);
        var models = new Dictionary<string, string>(StringComparer.Ordinal);
        var pending = new Queue<string>(dependsOn);
        while (pending.TryDequeue(out var reference))
        {
            var at = reference.IndexOf('@', StringComparison.Ordinal);
            var key = at < 0 ? reference : reference[..at];
            var colon = key.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0) continue;
            var (kind, name) = (key[..colon], key[(colon + 1)..]);
            if (!Given.Contains(kind, StringComparer.Ordinal) || definitions.ContainsKey(key)) continue;
            var active = publisher.Head(kind, name, channel)?.Active
                ?? throw new RunDefinitionsException($"The run needs the {kind} '{name}', which is not active in channel '{channel}'. Publish it to this runner and activate it in '{channel}'.");
            var stored = store.Get(kind, name, active)
                ?? throw new RunDefinitionsException($"The version {active} of the {kind} '{name}', active in channel '{channel}', is not on this runner.");
            definitions[key] = active;
            foreach (var next in stored.DependsOn) pending.Enqueue(next);
            if (kind != AgentDefinitions.Agent) continue;

            var slots = AgentDefinitions.ModelSlots(stored.Content);
            if (slots.Count == 0) throw new RunDefinitionsException($"The version {active} of the agent '{name}' does not read, so its model slot is not known.");
            var slot = publisher.ResolveSlots(kind, name, channel, slots)[0];
            models[name] = slot.BoundTo
                ?? throw new RunDefinitionsException($"The agent '{name}' needs its slot '{slot.Slot}' bound to a model in channel '{channel}': bind it to a model-provider connection and a model (connection/model).");
        }

        return definitions.Count == 0 ? RunDefinitionSet.None : new RunDefinitionSet(definitions, models);
    }

    /// <summary>The <c>depends_on</c> a run of a package version starts from: the version's own, and for <see cref="EvaluationPackage"/> the agent its input names.</summary>
    public static IReadOnlyList<string> Roots(string package, IReadOnlyList<string> dependsOn, IReadOnlyDictionary<string, string>? inputs) =>
        package == EvaluationPackage && inputs?.GetValueOrDefault(AgentInput) is { Length: > 0 } agent ? [.. dependsOn, $"{AgentDefinitions.Agent}:{agent}"] : dependsOn;

    internal static int? Number(string version) =>
        int.TryParse(version, NumberStyles.None, CultureInfo.InvariantCulture, out var number) ? number : null;
}
