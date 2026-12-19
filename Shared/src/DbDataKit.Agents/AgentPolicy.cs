using System.Globalization;
using DbDataKit.Cli;
using DbDataKit.Config.Yaml;

namespace DbDataKit.Agents;

/// <summary>The limits of an install by scope, and the percentage of any limit at which administrators are told.</summary>
public sealed record PolicyLimits(LimitSet Conversation, LimitSet Person, LimitSet Install, int NotifyAtPercent)
{
    public static readonly PolicyLimits None = new(LimitSet.None, LimitSet.None, LimitSet.None, 80);
}

/// <summary>
/// The install policy, <c>agent-policy/1</c> (plan 27a AG09, plan 27 section 3.5): the settings that are not text. Policy <i>text</i> is a guardrail item of the install knowledge project, not part of this.
/// </summary>
public sealed record AgentPolicy(PromptingPolicy Prompting, PolicyLimits Limits, bool CloudFallback = true, bool PersonMemory = true, bool WorkMemory = true)
{
    public static readonly AgentPolicy None = new(PromptingPolicy.None, PolicyLimits.None);

    /// <summary>The agent data rules, the list under <c>data-rules:</c>, one per item and trait, in the order of the file. Design: docs/agent-tools.md#agent-data-rules</summary>
    public IReadOnlyList<AgentDataRule> DataRules { get; init; } = [];

    /// <summary>
    /// The lowest score an agent's evaluation may have before a version of it is promoted to a channel, by agent and channel, from <c>evaluation: { minimums: { sales-helper: { main: 0.8 } } }</c>;
    /// an agent or channel with no entry has no minimum. Design: Shared/src/DbDataKit.Agents/README.md#evaluation-sets-evaluation-plan-27a-ag23
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyDictionary<string, decimal>> EvaluationMinimums { get; init; } = new Dictionary<string, IReadOnlyDictionary<string, decimal>>(StringComparer.Ordinal);

    /// <summary>The minimum score of <paramref name="agent"/> before a promotion to <paramref name="channel"/>, or null when none is set.</summary>
    public decimal? EvaluationMinimum(string agent, string channel) =>
        EvaluationMinimums.TryGetValue(agent, out var channels) && channels.TryGetValue(channel, out var minimum) ? minimum : null;

    /// <summary>Whether a slot's list may fall through to a cloud provider after its first model: a tenant-only install says <c>fallback: { cloud: refuse }</c> and a failing local model never sends the conversation to a cloud one.</summary>
    public bool AllowsFallbackTo(bool cloud) => !cloud || CloudFallback;
}

public sealed class AgentPolicyResult(AgentPolicy? policy, IReadOnlyList<ConfigDiagnostic> diagnostics)
{
    public AgentPolicy? Policy { get; } = policy;

    public IReadOnlyList<ConfigDiagnostic> Diagnostics { get; } = diagnostics;

    public bool Ok => Policy is not null && !Diagnostics.HasErrors();
}

/// <summary>
/// Strict reader of the install policy, <c>agent-policy/1</c> (plan 27a AG09): prompting minimums per trait and settings for named tools, limits per scope, the fall-through to cloud providers, memory and the agent
/// data rules (a list of a <c>match</c> and <c>actions</c>; the earlier mapping of <c>channels</c>, <c>model-providers</c>, <c>mcp-clients</c> and <c>cloud-providers</c> is refused naming the file). Codes: <c>DBD-AGT-010</c> a value or the shape,
/// <c>-011</c> the format number.
/// </summary>
public static class AgentPolicyLoader
{
    public const string BadPolicy = "DBD-AGT-010";
    public const string FormatNumber = "DBD-AGT-011";

    public const int Version = 1;

    public const string Kind = "agent-policy";

    public static readonly string[] Keys = ["agent-policy", "prompting", "limits", "fallback", "data-rules", "memory", "evaluation"];

    /// <summary>The keys of <c>evaluation:</c>: the minimum scores before a promotion.</summary>
    public static readonly string[] EvaluationKeys = ["minimums"];

    public static readonly string[] MemoryKeys = ["person", "work"];

    public static readonly string[] PromptingKeys = ["minimums", "tools"];

    public static readonly string[] LimitKeys = ["conversation", "person", "install", "notify-at"];

    /// <summary>The keys of one rule of <c>data-rules:</c>.</summary>
    public static readonly string[] RuleKeys = ["match", "actions"];

    /// <summary>The keys of <c>fallback:</c>: where a slot's list may fall through to.</summary>
    public static readonly string[] FallbackKeys = ["cloud"];

    public static string Schema()
    {
        using var stream = typeof(AgentPolicyLoader).Assembly.GetManifestResourceStream("DbDataKit.Agents.schemas.agent-policy.schema.json")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    public static string Refusal(string file, int format) => format > Version
        ? $"the {Kind} definition '{file}' is in format {format}, and this program reads format {Version} of {Kind}. Upgrade this program; the file was written by a newer version."
        : $"the {Kind} definition '{file}' is in format {format}, which this program does not read (it reads format {Version} of {Kind}).";

    public static AgentPolicyResult Load(string yaml, string file)
    {
        var diags = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(yaml.TrimStart('﻿'), file, diags);
        if (root is null && !diags.HasErrors()) diags.Add(DefaultDiagnosticCatalog.Instance.Create(BadPolicy, file, 1, 1, "The policy file is empty.", "Write `agent-policy: 1` and the settings."));
        if (root is null || diags.HasErrors()) return new(null, diags);
        var policy = new Reader(file, diags).Read(root);
        return new(diags.HasErrors() ? null : policy, diags);
    }

    private sealed class Reader(string fileName, List<ConfigDiagnostic> diags) : AgentFileReader(fileName, diags, BadPolicy)
    {
        public AgentPolicy? Read(YamlNode root)
        {
            if (root is not YamlMapping map) { Bad(root, "A policy is a mapping with `agent-policy: 1`."); return null; }
            if (!CheckFormat(map)) return null;
            CheckKeys(map, Keys, "the install policy");
            var fallback = FallbackPart(map);
            var (person, work) = MemoryPart(map);
            return new AgentPolicy(PromptingPart(map), Limits(map), fallback, person, work) { DataRules = Rules(map), EvaluationMinimums = EvaluationPart(map) };
        }

        private bool CheckFormat(YamlMapping map)
        {
            var node = map.Get("agent-policy");
            if (node is null) { Add(FormatNumber, map, $"`agent-policy` is missing: the file says which format of {Kind} it is in.", "Add `agent-policy: 1`."); return false; }
            if (node is not YamlScalar { Value: var text } || !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var format) || format < 1)
            { Add(FormatNumber, node, "`agent-policy` must be a positive whole number."); return false; }
            if (format == Version) return true;
            Add(FormatNumber, node, Refusal(File, format), format > Version ? $"Upgrade the tool, or write the file in format {Version}." : null);
            return false;
        }

        private Prompting? Setting(YamlNode node)
        {
            if (node is YamlScalar s && Array.IndexOf(AgentDefinitionLoader.PromptingNames, s.Value) is var i and >= 0) return (Prompting)i;
            Bad(node, $"`{(node as YamlScalar)?.Value}` is not a prompting setting.", $"Use one of: {string.Join(", ", AgentDefinitionLoader.PromptingNames)}.");
            return null;
        }

        private PromptingPolicy PromptingPart(YamlMapping map)
        {
            var minimums = new Dictionary<Traits, Prompting>();
            var tools = new Dictionary<string, Prompting>(StringComparer.Ordinal);
            if (map.Get("prompting") is not { } node) return PromptingPolicy.None;
            if (node is not YamlMapping m) { Bad(node, "`prompting` is a mapping: `minimums` (per trait) and `tools` (per tool)."); return PromptingPolicy.None; }
            CheckKeys(m, PromptingKeys, "`prompting`");
            if (m.Get("minimums") is YamlMapping mins)
                foreach (var e in mins.Entries)
                {
                    var trait = TraitTable.Parse(e.Key.Value);
                    if (trait is null)
                    {
                        var near = DidYouMean.Closest(e.Key.Value, Enum.GetValues<Traits>().Where(t => t != Traits.None).SelectMany(t => t.Names()));
                        Add(SharedCodes.UnknownKey, e.Key, $"`{e.Key.Value}` is not a trait." + (near is not null ? $" Did you mean `{near}`?" : ""), $"Traits: {string.Join(", ", Enum.GetValues<Traits>().Where(t => t != Traits.None).SelectMany(t => t.Names()))}.");
                    }
                    else if (Setting(e.Value) is { } setting) minimums[trait.Value] = setting;
                }
            else if (m.Get("minimums") is { } bad) Bad(bad, "`minimums` is a mapping of a trait to a setting: `writes-data: ask`.");
            if (m.Get("tools") is YamlMapping named)
            {
                foreach (var e in named.Entries)
                    if (Setting(e.Value) is { } setting) tools[e.Key.Value] = setting;
            }
            else if (m.Get("tools") is { } bad2) Bad(bad2, "`tools` is a mapping of a tool name to a setting: `connection_deploy: ask`.");
            return new PromptingPolicy(minimums, tools);
        }

        private PolicyLimits Limits(YamlMapping map)
        {
            if (map.Get("limits") is not { } node) return PolicyLimits.None;
            if (node is not YamlMapping m) { Bad(node, "`limits` is a mapping: `conversation`, `person`, `install` and `notify-at`."); return PolicyLimits.None; }
            CheckKeys(m, LimitKeys, "`limits`");
            LimitSet Scope(string key)
            {
                if (m.Get(key) is not { } n) return LimitSet.None;
                if (n is not YamlMapping sm) { Bad(n, $"`{key}` is a mapping: `{{ turns: 100, cost: 20.00 }}`."); return LimitSet.None; }
                CheckKeys(sm, AgentDefinitionLoader.LimitKeys, $"`{key}`");
                return ReadLimits(sm);
            }
            var notify = 80;
            if (m.Get("notify-at") is { } at)
            {
                if (at is YamlScalar s && int.TryParse(s.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var v) && v is >= 1 and <= 99) notify = v;
                else Bad(at, "`notify-at` is a percentage from 1 to 99: the share of a limit at which administrators are told.");
            }
            return new PolicyLimits(Scope("conversation"), Scope("person"), Scope("install"), notify);
        }

        private (bool Person, bool Work) MemoryPart(YamlMapping map)
        {
            if (map.Get("memory") is not { } node) return (true, true);
            if (node is not YamlMapping m) { Bad(node, "`memory` is a mapping: `{ person: off, work: on }`."); return (true, true); }
            CheckKeys(m, MemoryKeys, "`memory`");
            bool Kind(string key)
            {
                if (m.Get(key) is not { } n) return true;
                if (n is YamlScalar { Value: "on" }) return true;
                if (n is YamlScalar { Value: "off" }) return false;
                Bad(n, $"`{(n as YamlScalar)?.Value}` is not a memory setting.", "Use `on` or `off`: `off` turns that kind of memory off for every agent of the install.");
                return true;
            }
            return (Kind("person"), Kind("work"));
        }

        /// <summary>
        /// The list under <c>data-rules:</c>: each item a <c>match</c> (the keys of <see cref="AgentDataMatch.Keys"/>, each naming one value) and <c>actions</c> (a trait and <c>allow</c>, <c>ask</c> or
        /// <c>refuse</c>). The earlier mapping form is refused, naming the file and, for <c>cloud-providers</c>, the rule that replaces it.
        /// </summary>
        private List<AgentDataRule> Rules(YamlMapping map)
        {
            var rules = new List<AgentDataRule>();
            if (map.Get("data-rules") is not { } node) return rules;
            if (node is YamlMapping earlier) { Earlier(earlier); return rules; }
            if (node is not YamlSequence list) { Bad(node, "`data-rules` is a list of rules, each a `match` and `actions`: `- { match: { channel: prod }, actions: { reads-data: refuse } }`."); return rules; }
            for (var i = 0; i < list.Items.Count; i++)
            {
                var place = $"rule {i + 1} of `data-rules`";
                if (list.Items[i] is not YamlMapping item) { Bad(list.Items[i], $"The {place} is a mapping: `match` and `actions`."); continue; }
                CheckKeys(item, RuleKeys, $"the {place}");
                var match = Match(item, place);
                var actions = Actions(item, place);
                if (match is null) continue;
                foreach (var (trait, kind) in actions) rules.Add(new AgentDataRule(match, trait, kind) { Item = i + 1 });
            }
            return rules;
        }

        private AgentDataMatch? Match(YamlMapping item, string place)
        {
            if (item.Get("match") is not { } node) { Bad(item, $"The {place} has no `match`: say which agents' calls it is about.", "Write `match: { channel: prod }`, or `match: {}` for every agent's call."); return null; }
            if (node is not YamlMapping m) { Bad(node, $"`match` of the {place} is a mapping: `{{ model-provider: cloud-model, channel: prod }}`."); return null; }
            var ok = true;
            if (m.GetEntry("mcp-client") is { } client)
            {
                Add(BadPolicy, client.Key, $"`mcp-client` in `match` of the {place} in {File} is no longer read: an outside agent is matched by the connection it comes through (`model-provider`), or every outside agent with `agent: outside`.",
                    "Write `model-provider: <the external connection>` or `agent: outside` in its place.");
                ok = false;
            }
            CheckKeys(new YamlMapping([.. m.Entries.Where(e => e.Key.Value != "mcp-client")], m.Line, m.Column), AgentDataMatch.Keys, $"`match` of the {place}");
            string? Value(string key)
            {
                if (m.Get(key) is not { } v) return null;
                if (v is not YamlScalar { Value: var text } || string.IsNullOrWhiteSpace(text)) { Bad(v, $"`{key}` in `match` of the {place} names one {Noun(key)}."); ok = false; return null; }
                if (key == "model-location" && Array.IndexOf(ModelProviderConnection.Localities, text) < 0)
                {
                    Bad(v, $"`{text}` is not a model location.", $"Use one of: {string.Join(", ", ModelProviderConnection.Localities)}: the `locality` of a model provider's connection.");
                    ok = false;
                    return null;
                }
                if (key == "agent" && Array.IndexOf(AgentDataMatch.AgentKinds, text) < 0)
                {
                    Bad(v, $"`{text}` is not a kind of agent.", $"Use one of: {string.Join(", ", AgentDataMatch.AgentKinds)}: `outside` for an agent through an MCP client, `built-in` for the product's own agent.");
                    ok = false;
                    return null;
                }
                return text;
            }
            var match = new AgentDataMatch(Value("channel"), Value("model-provider"), Value("model-location"), Value("agent"));
            return ok ? match : null;

            static string Noun(string key) => key switch
            {
                "channel" => "channel",
                "model-provider" => "model provider",
                "model-location" => "model location, `cloud` or `local`",
                _ => "kind of agent, `outside` or `built-in`",
            };
        }

        private List<(string Trait, string Kind)> Actions(YamlMapping item, string place)
        {
            var actions = new List<(string, string)>();
            if (item.Get("actions") is not { } node) { Bad(item, $"The {place} has no `actions`: say what happens to the calls it matches.", "Write `actions: { reads-data: refuse }`."); return actions; }
            if (node is not YamlMapping m || m.Entries.Count == 0) { Bad(node, $"`actions` of the {place} maps a trait to `allow`, `ask` or `refuse`: `{{ reads-data: refuse }}`."); return actions; }
            CheckKeys(m, AgentDataRules.TraitNames, $"`actions` of the {place}");
            foreach (var trait in AgentDataRules.TraitNames)
                if (m.Get(trait) is { } value && Kind(value) is { } kind) actions.Add((trait, kind));
            return actions;
        }

        /// <summary>Refuses the earlier form of <c>data-rules:</c>, a mapping of sections, naming the file; <c>cloud-providers</c> gets the rule that replaces it.</summary>
        private void Earlier(YamlMapping m)
        {
            Add(BadPolicy, m, $"`data-rules` in {File} is a mapping of `channels`, `model-providers`, `mcp-clients` or `cloud-providers`, a form this version no longer reads: `data-rules` is a list of rules, each a `match` and `actions`.",
                "Write each rule as an item of the list: `channels: { prod: { reads-data: refuse } }` becomes `- { match: { channel: prod }, actions: { reads-data: refuse } }`.");
            if (m.GetEntry("mcp-clients") is { } clients)
                Add(BadPolicy, clients.Key, $"`mcp-clients` in {File} is no longer read: an outside agent is matched by the connection it comes through, not by its client's name.",
                    "Write `match: { model-provider: <the external connection> }`, or `match: { agent: outside }` for every outside agent.");
            if (m.GetEntry("cloud-providers") is not { } cloud) return;
            var c = cloud.Value as YamlMapping;
            var reads = (c?.Get("reads-data") as YamlScalar)?.Value;
            var fallback = (c?.Get("fallback") as YamlScalar)?.Value;
            var instead = new List<string>();
            if (reads is not null) instead.Add($"the rule `- {{ match: {{ model-location: cloud }}, actions: {{ reads-data: {reads} }} }}` under `data-rules`");
            if (fallback is not null) instead.Add($"`fallback: {{ cloud: {fallback} }}` at the top of the file");
            Add(BadPolicy, cloud.Key, $"`cloud-providers` in {File} is no longer read: use `match: {{ model-location: cloud }}`, which holds for every model provider whose connection is a cloud one.",
                instead.Count == 0 ? "Write the rule `- { match: { model-location: cloud }, actions: { reads-data: refuse } }` under `data-rules`." : $"Write {string.Join(", and ", instead)}.");
        }

        private string? Kind(YamlNode node)
        {
            if (node is YamlScalar s && Array.IndexOf(AgentDataRules.Kinds, s.Value) >= 0) return s.Value;
            Bad(node, $"`{(node as YamlScalar)?.Value}` is not an agent data rule.", $"Use one of: {string.Join(", ", AgentDataRules.Kinds)}.");
            return null;
        }

        /// <summary><c>evaluation: { minimums: { &lt;agent&gt;: { &lt;channel&gt;: 0.8 } } }</c>: each a score from 0 to 1.</summary>
        private Dictionary<string, IReadOnlyDictionary<string, decimal>> EvaluationPart(YamlMapping map)
        {
            var minimums = new Dictionary<string, IReadOnlyDictionary<string, decimal>>(StringComparer.Ordinal);
            if (map.Get("evaluation") is not { } node) return minimums;
            if (node is not YamlMapping m) { Bad(node, "`evaluation` is a mapping: `{ minimums: { sales-helper: { main: 0.8 } } }`."); return minimums; }
            CheckKeys(m, EvaluationKeys, "`evaluation`");
            if (m.Get("minimums") is not { } list) return minimums;
            if (list is not YamlMapping agents) { Bad(list, "`minimums` maps an agent to its channels' minimum scores: `sales-helper: { main: 0.8 }`."); return minimums; }
            foreach (var agent in agents.Entries)
            {
                if (!AgentDefinitionLoader.IsName(agent.Key.Value)) { Bad(agent.Key, $"`{agent.Key.Value}` is not the name of an agent."); continue; }
                if (agent.Value is not YamlMapping channels) { Bad(agent.Value, $"The minimums of `{agent.Key.Value}` map a channel to a score from 0 to 1: `{{ main: 0.8 }}`."); continue; }
                var scores = new Dictionary<string, decimal>(StringComparer.Ordinal);
                foreach (var channel in channels.Entries)
                {
                    if (channel.Value is YamlScalar { Value: var text } && decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var score) && score is >= 0 and <= 1) scores[channel.Key.Value] = score;
                    else Bad(channel.Value, $"The minimum of `{agent.Key.Value}` in `{channel.Key.Value}` is `{(channel.Value as YamlScalar)?.Value}`: a score is from 0 to 1, such as 0.8.");
                }
                if (scores.Count > 0) minimums[agent.Key.Value] = scores;
            }
            return minimums;
        }

        /// <summary><c>fallback: { cloud: refuse }</c>: a tenant-only install, where a slot's list never falls through to a cloud provider; <c>allow</c> (the default) lets it.</summary>
        private bool FallbackPart(YamlMapping map)
        {
            if (map.Get("fallback") is not { } node) return true;
            if (node is not YamlMapping m) { Bad(node, "`fallback` is a mapping: `{ cloud: refuse }`."); return true; }
            CheckKeys(m, FallbackKeys, "`fallback`");
            if (m.Get("cloud") is not { } fb) return true;
            if (fb is YamlScalar { Value: "allow" }) return true;
            if (fb is YamlScalar { Value: "refuse" }) return false;
            Bad(fb, $"`{(fb as YamlScalar)?.Value}` is not a fallback rule.", "Use `allow` or `refuse`: `refuse` is a tenant-only install, a slot never falls through to a cloud provider.");
            return true;
        }
    }
}
