using System.Globalization;
using System.Text;
using DbDataKit.Cli;
using DbDataKit.Operations;

namespace DbDataKit.Agents;

/// <summary>One difference between two policies, said in a sentence: what changes for the agents of the install, and whether it makes the install less strict.</summary>
public sealed record PolicyChange(string Setting, bool Loosens, string Text);

/// <summary>
/// The editor of the install policy (plan 27a AG17): writes an <see cref="AgentPolicy"/> as the <c>agent-policy/1</c> file the loader reads (the round trip is a test) and says what a change means. A change that makes the install <b>less strict</b> (a lower
/// minimum, a limit raised or removed, a data rule relaxed) is listed with its effect in a sentence, and the host asks the person to confirm it and records who did (plan 27 section 4, the security posture).
/// </summary>
public static class PolicyEditing
{
    public static string Write(AgentPolicy policy)
    {
        var text = new StringBuilder("agent-policy: 1\n");
        var minimums = policy.Prompting.Minimums.OrderBy(m => (int)m.Key).ToList();
        var tools = policy.Prompting.Tools.OrderBy(t => t.Key, StringComparer.Ordinal).ToList();
        if (minimums.Count > 0 || tools.Count > 0)
        {
            text.Append("prompting:\n");
            if (minimums.Count > 0)
            {
                text.Append("  minimums:\n");
                foreach (var (trait, setting) in minimums) text.Append("    ").Append(trait.Names().First()).Append(": ").Append(ToolPromptingReport.Name(setting)).Append('\n');
            }
            if (tools.Count > 0)
            {
                text.Append("  tools:\n");
                foreach (var (tool, setting) in tools) text.Append("    ").Append(tool).Append(": ").Append(ToolPromptingReport.Name(setting)).Append('\n');
            }
        }

        var limits = policy.Limits;
        var scopes = new[] { ("conversation", limits.Conversation), ("person", limits.Person), ("install", limits.Install) }.Where(s => !s.Item2.IsNone).ToList();
        if (scopes.Count > 0 || limits.NotifyAtPercent != 80)
        {
            text.Append("limits:\n");
            foreach (var (name, set) in scopes)
            {
                text.Append("  ").Append(name).Append(":\n");
                if (set.Turns is { } turns) text.Append("    turns: ").Append(turns.ToString(CultureInfo.InvariantCulture)).Append('\n');
                if (set.ToolCalls is { } calls) text.Append("    tool-calls: ").Append(calls.ToString(CultureInfo.InvariantCulture)).Append('\n');
                if (set.Tokens is { } tokens) text.Append("    tokens: ").Append(tokens.ToString(CultureInfo.InvariantCulture)).Append('\n');
                if (set.Cost is { } cost) text.Append("    cost: ").Append(cost.ToString("0.00##", CultureInfo.InvariantCulture)).Append('\n');
            }
            if (limits.NotifyAtPercent != 80) text.Append("  notify-at: ").Append(limits.NotifyAtPercent.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        if (!policy.CloudFallback) text.Append("fallback:\n  cloud: refuse\n");

        if (policy.DataRules.Count > 0)
        {
            text.Append("data-rules:\n");
            foreach (var item in Items(policy.DataRules))
            {
                text.Append("  - match: ").Append(item[0].Match.Yaml).Append('\n');
                text.Append("    actions: { ").Append(string.Join(", ", item.Select(r => $"{r.Trait}: {r.Kind}"))).Append(" }\n");
            }
        }
        if (!policy.PersonMemory || !policy.WorkMemory)
        {
            text.Append("memory:\n");
            if (!policy.PersonMemory) text.Append("  person: off\n");
            if (!policy.WorkMemory) text.Append("  work: off\n");
        }
        if (policy.EvaluationMinimums.Count > 0)
        {
            text.Append("evaluation:\n  minimums:\n");
            foreach (var (agent, channels) in policy.EvaluationMinimums.OrderBy(a => a.Key, StringComparer.Ordinal))
                text.Append("    ").Append(agent).Append(": { ").Append(string.Join(", ", channels.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key}: {Score(c.Value)}"))).Append(" }\n");
        }
        return text.ToString();
    }

    /// <summary>What changes from <paramref name="before"/> to <paramref name="after"/>, loosenings first.</summary>
    public static IReadOnlyList<PolicyChange> Describe(AgentPolicy before, AgentPolicy after)
    {
        var changes = new List<PolicyChange>();

        foreach (var trait in before.Prompting.Minimums.Keys.Concat(after.Prompting.Minimums.Keys).Distinct().OrderBy(t => (int)t))
        {
            var name = trait.Names().First();
            before.Prompting.Minimums.TryGetValue(trait, out var was);
            after.Prompting.Minimums.TryGetValue(trait, out var now);
            var hadBefore = before.Prompting.Minimums.ContainsKey(trait);
            var hasNow = after.Prompting.Minimums.ContainsKey(trait);
            if (hadBefore == hasNow && was == now) continue;
            var from = hadBefore ? ToolPromptingReport.Name(was) : "none";
            var to = hasNow ? ToolPromptingReport.Name(now) : "none";
            var loosens = hadBefore && (!hasNow || PromptingResolver.Strictness(now) < PromptingResolver.Strictness(was));
            changes.Add(new PolicyChange($"minimum for {name}", loosens,
                loosens ? $"Lowers the minimum for {name} from {from} to {to}: {Effect(now, hasNow, name)}"
                : hadBefore ? $"Raises the minimum for {name} from {from} to {to}: {ToolPromptingReport.Meaning(now)}" : $"Sets a minimum for {name}: {ToolPromptingReport.Meaning(now)}"));
        }

        foreach (var tool in before.Prompting.Tools.Keys.Concat(after.Prompting.Tools.Keys).Distinct().OrderBy(t => t, StringComparer.Ordinal))
        {
            var hadBefore = before.Prompting.Tools.TryGetValue(tool, out var was);
            var hasNow = after.Prompting.Tools.TryGetValue(tool, out var now);
            if (hadBefore == hasNow && was == now) continue;
            var loosens = hadBefore && (!hasNow || PromptingResolver.Strictness(now) < PromptingResolver.Strictness(was));
            changes.Add(new PolicyChange($"setting for {tool}", loosens,
                !hasNow ? $"Removes the install's setting for {tool} ({ToolPromptingReport.Name(was)}): the tool's own default and the minimums for its traits apply."
                : loosens ? $"Lowers the install's setting for {tool} from {ToolPromptingReport.Name(was)} to {ToolPromptingReport.Name(now)}: {ToolPromptingReport.Meaning(now)}"
                : $"Sets {tool} to {ToolPromptingReport.Name(now)}: {ToolPromptingReport.Meaning(now)}"));
        }

        foreach (var (scope, was, now) in new[] { ("conversation", before.Limits.Conversation, after.Limits.Conversation), ("person", before.Limits.Person, after.Limits.Person), ("install", before.Limits.Install, after.Limits.Install) })
        {
            Compare(changes, scope, "model turns", was.Turns, now.Turns);
            Compare(changes, scope, "tool calls", was.ToolCalls, now.ToolCalls);
            Compare(changes, scope, "tokens", was.Tokens, now.Tokens);
            Compare(changes, scope, "cost", was.Cost, now.Cost);
        }

        if (before.Limits.NotifyAtPercent != after.Limits.NotifyAtPercent)
        {
            var loosens = after.Limits.NotifyAtPercent > before.Limits.NotifyAtPercent;
            changes.Add(new PolicyChange("notify at", loosens, loosens
                ? $"Raises the point at which administrators are told from {before.Limits.NotifyAtPercent}% to {after.Limits.NotifyAtPercent}% of a limit: they hear later."
                : $"Lowers the point at which administrators are told from {before.Limits.NotifyAtPercent}% to {after.Limits.NotifyAtPercent}% of a limit: they hear sooner."));
        }

        DescribeRules(changes, before.DataRules, after.DataRules);

        foreach (var (kind, was, now) in new[] { ("person", before.PersonMemory, after.PersonMemory), ("work", before.WorkMemory, after.WorkMemory) })
            if (was != now)
                changes.Add(new PolicyChange($"{kind} memories", now, now
                    ? $"Agents may remember things about {(kind == "person" ? "the person" : "the work")} again, unless an agent's own file turns it off. (memory: {kind}: on)"
                    : $"No agent writes or reads {kind} memories: what is kept stays in the list, and is not given to a model. (memory: {kind}: off)"));

        foreach (var agent in before.EvaluationMinimums.Keys.Concat(after.EvaluationMinimums.Keys).Distinct().OrderBy(a => a, StringComparer.Ordinal))
            foreach (var channel in (before.EvaluationMinimums.GetValueOrDefault(agent)?.Keys ?? []).Concat(after.EvaluationMinimums.GetValueOrDefault(agent)?.Keys ?? []).Distinct().OrderBy(c => c, StringComparer.Ordinal))
            {
                var was = before.EvaluationMinimum(agent, channel);
                var now = after.EvaluationMinimum(agent, channel);
                if (was == now) continue;
                var loosens = was is { } w && (now is null || now < w);
                changes.Add(new PolicyChange($"evaluation minimum of {agent} in {channel}", loosens, now is null
                    ? $"Removes the minimum score of {agent} before a promotion to {channel} (it was {Score(was!.Value)}): a version is promoted whatever its evaluation scored."
                    : was is null ? $"Sets a minimum score of {Score(now.Value)} for {agent} before a promotion to {channel}: a version whose last evaluation scored less is promoted only after the person confirms a warning."
                    : $"{(loosens ? "Lowers" : "Raises")} the minimum score of {agent} before a promotion to {channel} from {Score(was.Value)} to {Score(now.Value)}."));
            }

        if (before.CloudFallback != after.CloudFallback)
            changes.Add(new PolicyChange("fallback to cloud providers", after.CloudFallback, after.CloudFallback
                ? "A slot bound to a local model may fall through to a cloud provider when the local one fails: the conversation can then reach the provider. (fallback: cloud: allow)"
                : "A slot never falls through to a cloud provider: a failing local model ends the conversation with a message instead (a tenant-only install). (fallback: cloud: refuse)"));

        return [.. changes.OrderByDescending(c => c.Loosens).ThenBy(c => c.Setting, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The rules grouped back into the items of <c>data-rules:</c>: the rules of one item (the same <see cref="AgentDataRule.Item"/> and match, next to each other) together, in the order given; a rule made in code
    /// (<see cref="AgentDataRule.Item"/> 0) is an item of its own.
    /// </summary>
    private static List<List<AgentDataRule>> Items(IReadOnlyList<AgentDataRule> rules)
    {
        var items = new List<List<AgentDataRule>>();
        foreach (var rule in rules)
        {
            if (items.Count > 0 && rule.Item > 0 && items[^1][0].Item == rule.Item && items[^1][0].Match == rule.Match && items[^1].All(r => r.Trait != rule.Trait)) items[^1].Add(rule);
            else items.Add([rule]);
        }
        return items;
    }

    /// <summary>
    /// Each agent data rule added, removed or changed, by its match and trait: a rule that is less strict than before (or gone) loosens the install. When two items have the same match, the strictest of them counts, as
    /// it does for a call.
    /// </summary>
    private static void DescribeRules(List<PolicyChange> changes, IReadOnlyList<AgentDataRule> before, IReadOnlyList<AgentDataRule> after)
    {
        static Dictionary<(AgentDataMatch, string), AgentDataRule> Strictest(IReadOnlyList<AgentDataRule> rules) =>
            rules.GroupBy(r => (r.Match, r.Trait)).ToDictionary(g => g.Key, g => g.MaxBy(r => AgentDataRules.Strictness(r.Kind))!);
        var was = Strictest(before);
        var now = Strictest(after);
        foreach (var key in was.Keys.Concat(now.Keys).Distinct().OrderBy(k => k.Item1.Yaml, StringComparer.Ordinal).ThenBy(k => k.Item2, StringComparer.Ordinal))
        {
            was.TryGetValue(key, out var old);
            now.TryGetValue(key, out var rule);
            if (old?.Kind == rule?.Kind) continue;
            var shown = rule ?? old!;
            var loosens = AgentDataRules.Strictness(rule?.Kind) < AgentDataRules.Strictness(old?.Kind);
            var agents = Agents(shown.Match);
            var path = $"data-rules: match: {shown.Match.Yaml}, actions: {shown.Trait}";
            changes.Add(new PolicyChange($"agent data rule of {shown.Subject}", loosens, rule?.Kind switch
            {
                OperationRules.Refuse => $"Refuses {agents} the tools that read data. ({path}: refuse)",
                OperationRules.Ask => $"Makes {agents} ask the person every time before a tool that reads data. ({path}: ask)",
                _ => $"Lets {agents} run the tools that read data, unless another rule refuses them: rows and values can reach its model. ({path}: {rule?.Kind ?? "removed"})",
            }));
        }
    }

    /// <summary>The agents a match is about, in words: <c>an agent on the model provider 'cloud-model' in the channel 'prod'</c>, <c>an outside agent in the channel 'prod'</c>, <c>every agent</c>.</summary>
    private static string Agents(AgentDataMatch match)
    {
        var kind = match.Agent switch { "outside" => "an outside agent", "built-in" => "the built-in agent", _ => "an agent" };
        var who = match.ModelProvider is not null ? $"{kind} on the model provider '{match.ModelProvider}'" + (match.ModelLocation is null ? "" : $" when it is a {match.ModelLocation} one")
            : match.ModelLocation is not null ? $"{kind} on any {match.ModelLocation} model provider"
            : match.Agent is not null || match.Channel is not null ? kind : "every agent";
        return who + (match.Channel is null ? "" : $" in the channel '{match.Channel}'");
    }

    private static string Score(decimal score) => score.ToString("0.0#", CultureInfo.InvariantCulture);

    private static string Effect(Prompting setting, bool has, string trait) => !has
        ? $"agents may then set what any tool with that trait asks, down to the tool's own default."
        : setting == Prompting.AskOnce ? $"a tool that {Verb(trait)} then asks once per conversation instead of every time."
        : $"a tool that {Verb(trait)} then runs without asking.";

    private static string Verb(string trait) => trait switch
    {
        "reads-definitions" => "reads definitions",
        "reads-data" => "reads data",
        "writes-definitions" => "writes definitions or files",
        "writes-data" => "writes data",
        "changes-structure" => "changes structure",
        "deletes" => "deletes",
        "outward" => "sends something outside the suite",
        "elevated" => "holds elevated access",
        _ => $"has the trait {trait}",
    };

    private static void Compare<T>(List<PolicyChange> changes, string scope, string unit, T? was, T? now) where T : struct, IComparable<T>
    {
        if (Nullable.Equals(was, now)) return;
        var loosens = was is not null && (now is null || now.Value.CompareTo(was.Value) > 0);
        var text = now is null ? $"Removes the {scope} limit on {unit} ({Show(was)}): there is no limit on {unit} for the {scope}."
            : was is null ? $"Sets a {scope} limit on {unit}: {Show(now)}."
            : $"{(loosens ? "Raises" : "Lowers")} the {scope} limit on {unit} from {Show(was)} to {Show(now)}.";
        changes.Add(new PolicyChange($"{scope} limit on {unit}", loosens, text));
    }

    private static string Show<T>(T? value) where T : struct => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
}
