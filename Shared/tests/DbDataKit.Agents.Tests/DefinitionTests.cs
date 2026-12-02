using System.Text.Json;
using DbDataKit.Agents;
using DbDataKit.Cli;
using DbDataKit.Config.Yaml;
using Json.Schema;

namespace DbDataKit.Agents.Tests;

/// <summary>Plan 27a AG09: the strict readers of <c>agent/1</c> and <c>agent-policy/1</c>, the schemas, and <c>agent check</c>.</summary>
public sealed class DefinitionTests
{
    private const string Complete = """
        agent: 1
        name: build-helper
        title: Build helper
        description: Helps with Build projects
        owner: platform-team
        audience: back-end
        model: { slot: default }
        instructions: [instructions/role.md]
        skills: [dbdatabuild]
        tools:
          - command: project compile
          - command: connection deploy
            prompting: ask
          - action: add-comment
            prompting: do-not-ask
        scopes:
          build-projects: all
          semantic-models: [Sales]
          store-models: ["Customers.Orders:read", Customers]
        knowledge: { from: [install, project], exclude: [old], always: [howto.md] }
        memory: { person: true, workspace: true }
        subagents: [semantic-modeler]
        limits: { turns: 60, cost: 5.00 }
        output: [table, vega-lite]
        """;

    [Fact]
    public void A_complete_definition_loads()
    {
        var result = AgentDefinitionLoader.Load(Complete, "agents/build-helper/agent.yml");

        Assert.True(result.Ok, string.Join('\n', result.Diagnostics));
        var d = result.Definition!;
        Assert.Equal(("build-helper", AgentAudience.BackEnd, "default"), (d.Name, d.Audience, d.ModelSlot));
        Assert.Equal(["instructions/role.md"], d.Instructions);
        Assert.Equal(["dbdatabuild"], d.Skills);
        Assert.Equal(["project_compile", "connection_deploy", "add_comment"], d.Tools.Select(t => t.ToolName));
        Assert.Equal([null, Prompting.Ask, Prompting.DoNotAsk], d.Tools.Select(t => t.Prompting));
        Assert.Equal(["command", "command", "action"], d.Tools.Select(t => t.Kind));
        Assert.Equal(["build-projects", "semantic-models", "store-models"], d.Scopes.Select(s => s.Kind));
        Assert.True(d.Scopes[0].All);
        Assert.Equal(["Customers.Orders:read", "Customers"], d.Scopes[2].Names);
        Assert.Equal(["install", "project"], d.Knowledge.From);
        Assert.Equal(["old"], d.Knowledge.Exclude);
        Assert.Equal(["howto.md"], d.Knowledge.Always);
        Assert.Equal(new AgentMemory(true, true), d.Memory);
        Assert.Equal(["semantic-modeler"], d.Subagents);
        Assert.Equal(new LimitSet(Turns: 60, Cost: 5.00m), d.Limits);
        Assert.Equal(["table", "vega-lite"], d.Output);
        Assert.Equal(11, d.Tools[0].Line);                                                       // a tool knows where it is written
    }

    [Theory]
    [InlineData("agent: 1\nname: Bad Name\naudience: back-end\nmodel: { slot: d }", 2, "not an agent name")]
    [InlineData("agent: 1\nname: a\naudience: middle\nmodel: { slot: d }", 3, "not an audience")]
    [InlineData("agent: 1\nname: a\naudience: back-end\nmodel: { slot: d }\nbogus: 1", 5, "bogus")]
    [InlineData("agent: 1\nname: a\naudience: back-end", 1, "model")]
    [InlineData("agent: 1\nname: a\naudience: back-end\nmodel: default", 4, "`model` is a mapping")]
    [InlineData("agent: 1\nname: a\naudience: back-end\nmodel: { slot: d }\ntools:\n  - command: x\n    prompting: sometimes", 7, "not a prompting setting")]
    [InlineData("agent: 1\nname: a\naudience: back-end\nmodel: { slot: d }\ntools:\n  - command: x\n    action: y", 6, "either a `command` or an `action`")]
    [InlineData("agent: 1\nname: a\naudience: back-end\nmodel: { slot: d }\ntools:\n  - prompting: ask", 6, "names a `command` or an `action`")]
    [InlineData("agent: 1\nname: a\naudience: back-end\nmodel: { slot: d }\ntools:\n  - command: x\n  - command: x", 7, "more than once")]
    [InlineData("agent: 1\nname: a\naudience: back-end\nmodel: { slot: d }\nscopes: { warehouses: all }", 5, "warehouses")]
    [InlineData("agent: 1\nname: a\naudience: back-end\nmodel: { slot: d }\nscopes: { store-models: [\"A:sudo\"] }", 5, "not one")]
    [InlineData("agent: 1\nname: a\naudience: back-end\nmodel: { slot: d }\nlimits: { turns: 0 }", 5, "whole number")]
    [InlineData("agent: 1\nname: a\naudience: back-end\nmodel: { slot: d }\nlimits: { cost: -1 }", 5, "above zero")]
    [InlineData("agent: 1\nname: a\naudience: back-end\nmodel: { slot: d }\ninstructions: [../secret.md]", 5, "inside the agent's project")]
    [InlineData("agent: 1\nname: a\naudience: back-end\nmodel: { slot: d }\noutput: [pie]", 5, "not a view kind")]
    [InlineData("agent: 1\nname: a\naudience: back-end\nmodel: { slot: d }\nmemory: { person: maybe }", 5, "`true` or `false`")]
    public void A_bad_part_is_refused_with_file_line_and_words(string yaml, int line, string words)
    {
        var result = AgentDefinitionLoader.Load(yaml, "agent.yml");

        Assert.False(result.Ok);
        Assert.Null(result.Definition);
        var error = result.Diagnostics.First(d => d.Severity == ConfigSeverity.Error);
        Assert.Equal("agent.yml", error.Path);
        Assert.Equal(line, error.Line);
        Assert.Contains(words, error.Message + " " + error.Fix);
    }

    [Fact]
    public void A_newer_format_and_an_empty_file_are_refused_naming_the_file()
    {
        var newer = AgentDefinitionLoader.Load("agent: 2\nname: a\naudience: back-end\nmodel: { slot: d }", "agents/x/agent.yml").Diagnostics.Single();
        Assert.Equal(AgentDefinitionLoader.FormatNumber, newer.Code);
        Assert.Contains("agents/x/agent.yml", newer.Message);
        Assert.Contains("format 2", newer.Message);
        Assert.Contains("format 1", newer.Message);

        Assert.Equal(AgentDefinitionLoader.BadAgent, AgentDefinitionLoader.Load("", "a.yml").Diagnostics.Single().Code);
        Assert.Equal(AgentDefinitionLoader.FormatNumber, AgentDefinitionLoader.Load("name: a", "a.yml").Diagnostics.Single().Code);
    }

    // ---- agent check

    private static AgentCatalog Catalog(Func<string, string, bool>? scopes = null) => new(
        new Dictionary<string, Traits>
        {
            ["project_compile"] = Traits.ReadsDefinitions,
            ["connection_deploy"] = TraitTable.For(EffectClass.TargetWrites),
            ["add_comment"] = Traits.WritesData,
        },
        new HashSet<string> { "dbdatabuild" }, new HashSet<string> { "semantic-modeler", "build-helper" }, scopes ?? ((_, _) => true));

    [Fact]
    public void A_definition_whose_parts_all_exist_checks_clean()
    {
        var definition = AgentDefinitionLoader.Load(Complete, "agent.yml").Definition!;

        Assert.Empty(AgentChecker.Check(definition, "agent.yml", Catalog()));
    }

    [Fact]
    public void A_tool_a_skill_a_subagent_and_a_scope_that_do_not_exist_are_each_refused_where_they_are_written()
    {
        var yaml = Complete.Replace("project compile", "project compil").Replace("[dbdatabuild]", "[dbdatabild]").Replace("[semantic-modeler]", "[semantic-modeller]");
        var definition = AgentDefinitionLoader.Load(yaml, "agent.yml").Definition!;

        var diags = AgentChecker.Check(definition, "agent.yml", Catalog((kind, name) => name != "Sales"));

        Assert.Equal([AgentChecker.UnknownTool, AgentChecker.UnknownSkill, AgentChecker.UnknownSubagent, AgentChecker.UnresolvedScope], diags.Select(d => d.Code));
        var tool = diags[0];
        Assert.Equal(11, tool.Line);
        Assert.Contains("Did you mean `project compile`?", tool.Message);
        Assert.Contains("Did you mean `dbdatabuild`?", diags[1].Message);
        Assert.Contains("Did you mean `semantic-modeler`?", diags[2].Message);
        Assert.Contains("`Sales`", diags[3].Message);
        Assert.Equal(18, diags[3].Line);
    }

    [Fact]
    public void A_prompting_setting_below_the_policy_minimum_is_refused_with_a_suggestion()
    {
        var definition = AgentDefinitionLoader.Load(Complete, "agent.yml").Definition!;
        var policy = new AgentPolicy(new PromptingPolicy(new Dictionary<Traits, Prompting> { [Traits.WritesData] = Prompting.Ask }, new Dictionary<string, Prompting>()), PolicyLimits.None);

        var diags = AgentChecker.Check(definition, "agent.yml", Catalog(), policy);

        var d = Assert.Single(diags);                                                         // add_comment says do-not-ask and writes data
        Assert.Equal(AgentChecker.BelowMinimum, d.Code);
        Assert.Equal(14, d.Line);
        Assert.Contains("`do-not-ask`", d.Message);
        Assert.Contains("minimum `ask`", d.Message);
        Assert.Contains("only an administrator can lower the minimum", d.Fix);
    }

    [Fact]
    public void An_agent_is_not_its_own_subagent_and_a_store_scope_is_resolved_without_its_operation()
    {
        var definition = AgentDefinitionLoader.Load(Complete.Replace("[semantic-modeler]", "[build-helper]"), "agent.yml").Definition!;
        var asked = new List<string>();

        var diags = AgentChecker.Check(definition, "agent.yml", Catalog((kind, name) => { asked.Add($"{kind}/{name}"); return true; }));

        Assert.Contains("cannot be its own subagent", Assert.Single(diags).Message);
        Assert.Contains("store-models/Customers.Orders", asked);                               // `:read` is not part of the name
    }

    // ---- agent-policy/1

    private const string Policy = """
        agent-policy: 1
        prompting:
          minimums:
            writes-definitions: ask-once
            writes-data: ask
          tools:
            connection_deploy: ask
        limits:
          conversation: { turns: 100, tool-calls: 300, tokens: 2000000, cost: 20.00 }
          person: { cost: 100.00 }
          install: { cost: 2000.00 }
          notify-at: 90
        data-rules:
          - match: { model-location: cloud }
            actions: { reads-data: refuse }
        """;

    [Fact]
    public void A_complete_policy_loads()
    {
        var result = AgentPolicyLoader.Load(Policy, "policy/agent-policy.yml");

        Assert.True(result.Ok, string.Join('\n', result.Diagnostics));
        var p = result.Policy!;
        Assert.Equal(Prompting.AskOnce, p.Prompting.Minimums[Traits.WritesDefinitions]);
        Assert.Equal(Prompting.Ask, p.Prompting.Minimums[Traits.WritesData]);
        Assert.Equal(Prompting.Ask, p.Prompting.Tools["connection_deploy"]);
        Assert.Equal(new LimitSet(100, 300, 2_000_000, 20.00m), p.Limits.Conversation);
        Assert.Equal(new LimitSet(Cost: 100.00m), p.Limits.Person);
        Assert.Equal(new LimitSet(Cost: 2000.00m), p.Limits.Install);
        Assert.Equal(90, p.Limits.NotifyAtPercent);
        var rule = Assert.Single(p.DataRules);
        Assert.Equal((new AgentDataMatch(ModelLocation: "cloud"), "reads-data: refuse", 1), (rule.Match, rule.Setting, rule.Item));
        Assert.True(p.CloudFallback);
    }

    [Fact]
    public void A_policy_can_refuse_the_fall_through_to_a_cloud_provider_and_it_reads_back_and_is_described_as_a_tightening()
    {
        var tenant = AgentPolicyLoader.Load("agent-policy: 1\nfallback:\n  cloud: refuse\n", "p.yml").Policy!;
        Assert.False(tenant.CloudFallback);
        Assert.False(tenant.AllowsFallbackTo(cloud: true));
        Assert.True(tenant.AllowsFallbackTo(cloud: false));
        Assert.True(AgentPolicy.None.AllowsFallbackTo(cloud: true));
        Assert.False(AgentPolicyLoader.Load(PolicyEditing.Write(tenant), "p.yml").Policy!.CloudFallback);
        var tightens = PolicyEditing.Describe(AgentPolicy.None, tenant).Single();
        Assert.False(tightens.Loosens);
        Assert.True(PolicyEditing.Describe(tenant, AgentPolicy.None).Single().Loosens);
        var bad = AgentPolicyLoader.Load("agent-policy: 1\nfallback: { cloud: never }", "p.yml");
        Assert.Contains(bad.Diagnostics, d => d.Message.Contains("not a fallback rule"));
    }

    private const string DataRules = """
        agent-policy: 1
        fallback:
          cloud: refuse
        data-rules:
          - match: { channel: prod }
            actions: { reads-data: refuse }
          - match: { channel: dev }
            actions: { reads-data: allow }
          - match: { model-provider: cloud-model, channel: prod }
            actions: { reads-data: refuse }
          - match: { model-provider: local-model }
            actions: { reads-data: allow }
          - match: { agent: outside, channel: prod }
            actions: { reads-data: refuse }
          - match: { model-location: cloud }
            actions: { reads-data: ask }
          - match: {}
            actions: { reads-data: allow }
        """;

    [Fact]
    public void The_agent_data_rules_load_as_a_list_and_read_back()
    {
        var result = AgentPolicyLoader.Load(DataRules, "agent-policy.yml");
        Assert.True(result.Ok, string.Join('\n', result.Diagnostics));
        var p = result.Policy!;
        string Show(AgentDataRule r) => $"{r.Item} {r.Match.Yaml} {r.Setting}";
        Assert.Equal(
            ["1 { channel: prod } reads-data: refuse", "2 { channel: dev } reads-data: allow", "3 { channel: prod, model-provider: cloud-model } reads-data: refuse",
             "4 { model-provider: local-model } reads-data: allow", "5 { channel: prod, agent: outside } reads-data: refuse", "6 { model-location: cloud } reads-data: ask", "7 {} reads-data: allow"],
            p.DataRules.Select(Show));
        Assert.Equal("the model provider 'cloud-model' for the channel 'prod'", p.DataRules[2].Subject);
        Assert.Equal("every outside agent for the channel 'prod'", p.DataRules[4].Subject);
        Assert.Equal("every cloud model provider", p.DataRules[5].Subject);
        Assert.Equal("every agent", p.DataRules[6].Subject);
        Assert.False(p.CloudFallback);

        var written = PolicyEditing.Write(p);
        var back = AgentPolicyLoader.Load(written, "agent-policy.yml");
        Assert.True(back.Ok, written + string.Join('\n', back.Diagnostics));
        Assert.Equal(p.DataRules.Select(Show), back.Policy!.DataRules.Select(Show));
        Assert.False(back.Policy.CloudFallback);
        Assert.Equal(written, PolicyEditing.Write(back.Policy));
        Assert.Empty(PolicyEditing.Describe(p, back.Policy));
    }

    [Fact]
    public void The_earlier_nested_form_is_refused_naming_the_file_and_cloud_providers_is_told_to_use_model_location_cloud()
    {
        var result = AgentPolicyLoader.Load("""
            agent-policy: 1
            data-rules:
              channels:
                prod: { reads-data: refuse }
              mcp-clients:
                claude-desktop: { reads-data: refuse }
              cloud-providers: { reads-data: ask, fallback: refuse }
            """, "agent-policy.yml");

        Assert.False(result.Ok);
        Assert.Null(result.Policy);
        var errors = result.Diagnostics.Where(d => d.Severity == ConfigSeverity.Error).ToList();
        Assert.All(errors, e => Assert.Equal("agent-policy.yml", e.Path));
        Assert.Contains(errors, e => e.Message.Contains("`data-rules` in agent-policy.yml is a mapping", StringComparison.Ordinal) && e.Message.Contains("list of rules", StringComparison.Ordinal));
        var cloud = Assert.Single(errors, e => e.Message.Contains("`cloud-providers` in agent-policy.yml is no longer read", StringComparison.Ordinal));
        Assert.Contains("use `match: { model-location: cloud }`", cloud.Message, StringComparison.Ordinal);
        Assert.Contains("`- { match: { model-location: cloud }, actions: { reads-data: ask } }`", cloud.Fix, StringComparison.Ordinal);
        Assert.Contains("`fallback: { cloud: refuse }`", cloud.Fix, StringComparison.Ordinal);
        Assert.Equal(7, cloud.Line);
        var clients = Assert.Single(errors, e => e.Message.Contains("`mcp-clients` in agent-policy.yml is no longer read", StringComparison.Ordinal));
        Assert.Contains("`match: { agent: outside }`", clients.Fix, StringComparison.Ordinal);
    }

    [Fact]
    public void The_mcp_client_key_of_a_match_is_refused_naming_the_file_and_saying_outside_agents_are_matched_by_their_connection()
    {
        var result = AgentPolicyLoader.Load("agent-policy: 1\ndata-rules:\n  - match: { mcp-client: claude-desktop, channel: prod }\n    actions: { reads-data: refuse }\n", "agent-policy.yml");
        Assert.False(result.Ok);
        var error = Assert.Single(result.Diagnostics, d => d.Severity == ConfigSeverity.Error);
        Assert.Equal(("agent-policy.yml", 3), (error.Path, error.Line));
        Assert.Contains("`mcp-client` in `match` of the rule 1 of `data-rules` in agent-policy.yml is no longer read: an outside agent is matched by the connection it comes through (`model-provider`)", error.Message, StringComparison.Ordinal);
        Assert.Contains("agent: outside", error.Fix, StringComparison.Ordinal);
    }

    [Fact]
    public void Removing_or_relaxing_an_agent_data_rule_loosens_the_install_and_adding_one_does_not()
    {
        var strict = AgentPolicyLoader.Load("agent-policy: 1\ndata-rules:\n  - { match: { channel: prod }, actions: { reads-data: refuse } }\n", "p.yml").Policy!;
        var relaxed = AgentPolicyLoader.Load("agent-policy: 1\ndata-rules:\n  - { match: { channel: prod }, actions: { reads-data: allow } }\n", "p.yml").Policy!;
        var asks = AgentPolicyLoader.Load("agent-policy: 1\ndata-rules:\n  - { match: { channel: prod }, actions: { reads-data: ask } }\n", "p.yml").Policy!;

        var added = Assert.Single(PolicyEditing.Describe(AgentPolicy.None, strict));
        Assert.False(added.Loosens);
        Assert.Equal("Refuses an agent in the channel 'prod' the tools that read data. (data-rules: match: { channel: prod }, actions: reads-data: refuse)", added.Text);
        var removed = Assert.Single(PolicyEditing.Describe(strict, AgentPolicy.None));
        Assert.True(removed.Loosens);
        Assert.Contains("(data-rules: match: { channel: prod }, actions: reads-data: removed)", removed.Text);
        Assert.True(Assert.Single(PolicyEditing.Describe(strict, relaxed)).Loosens);
        Assert.Equal("agent data rule of the channel 'prod'", PolicyEditing.Describe(strict, relaxed)[0].Setting);
        Assert.True(Assert.Single(PolicyEditing.Describe(strict, asks)).Loosens);
        Assert.False(Assert.Single(PolicyEditing.Describe(relaxed, asks)).Loosens);
        // a second rule with the same match that is less strict changes nothing: the strictest counts
        var both = AgentPolicyLoader.Load("agent-policy: 1\ndata-rules:\n  - { match: { channel: prod }, actions: { reads-data: refuse } }\n  - { match: { channel: prod }, actions: { reads-data: allow } }\n", "p.yml").Policy!;
        Assert.Empty(PolicyEditing.Describe(strict, both));
    }

    [Theory]
    [InlineData("  - { match: { channel: prod }, actions: { reads-data: maybe } }", "not an agent data rule")]
    [InlineData("  - { match: { channel: prod }, actions: { writes-data: refuse } }", "writes-data")]
    [InlineData("  - { match: { channel: prod }, actions: {} }", "maps a trait")]
    [InlineData("  - { match: { channel: prod } }", "has no `actions`")]
    [InlineData("  - { actions: { reads-data: refuse } }", "has no `match`")]
    [InlineData("  - { match: { people: ana }, actions: { reads-data: refuse } }", "people")]
    [InlineData("  - { match: { model-location: orbit }, actions: { reads-data: refuse } }", "not a model location")]
    [InlineData("  - { match: { agent: robot }, actions: { reads-data: refuse } }", "not a kind of agent")]
    [InlineData("  - { match: { channel: [prod, dev] }, actions: { reads-data: refuse } }", "names one channel")]
    [InlineData("  - refuse", "is a mapping")]
    [InlineData("  prod", "is a list of rules")]
    public void A_wrong_agent_data_rule_is_refused_with_its_line(string rules, string expected)
    {
        var result = AgentPolicyLoader.Load("agent-policy: 1\ndata-rules:\n" + rules + "\n", "agent-policy.yml");
        Assert.False(result.Ok);
        Assert.Contains(result.Diagnostics, d => (d.Message + " " + d.Fix).Contains(expected, StringComparison.Ordinal) && d.Line >= 3);
    }

    [Theory]
    [InlineData("agent-policy: 1\nprompting:\n  minimums:\n    writes-stuff: ask", 4, "not a trait")]
    [InlineData("agent-policy: 1\nprompting:\n  minimums:\n    writes-data: always", 4, "not a prompting setting")]
    [InlineData("agent-policy: 1\nprompting:\n  tools:\n    x: never", 4, "not a prompting setting")]
    [InlineData("agent-policy: 1\nlimits:\n  notify-at: 100", 3, "percentage")]
    [InlineData("agent-policy: 1\nlimits:\n  person: { turns: 0 }", 3, "whole number")]
    [InlineData("agent-policy: 1\ndata-rules:\n  - { match: {}, actions: { reads-data: maybe } }", 3, "not an agent data rule")]
    [InlineData("agent-policy: 1\nbogus: 1", 2, "bogus")]
    public void A_bad_policy_is_refused_with_file_line_and_words(string yaml, int line, string words)
    {
        var result = AgentPolicyLoader.Load(yaml, "policy.yml");

        Assert.False(result.Ok);
        var error = result.Diagnostics.First(d => d.Severity == ConfigSeverity.Error);
        Assert.Equal(("policy.yml", line), (error.Path, error.Line));
        Assert.Contains(words, error.Message + " " + error.Fix);
    }

    [Fact]
    public void A_trait_that_is_misspelt_suggests_the_nearest()
    {
        var error = AgentPolicyLoader.Load("agent-policy: 1\nprompting:\n  minimums:\n    write-data: ask", "p.yml").Diagnostics.Single();

        Assert.Contains("Did you mean `writes-data`?", error.Message);
    }

    // ---- the schemas agree with the readers

    [Fact]
    public void The_agent_schema_names_the_keys_the_reader_reads()
    {
        using var schema = JsonDocument.Parse(AgentDefinitionLoader.Schema());
        var root = schema.RootElement;
        string[] Props(JsonElement e) => [.. e.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order()];

        Assert.Equal(AgentDefinitionLoader.Keys.Order(), Props(root));
        Assert.Equal(AgentDefinitionLoader.ScopeKinds.Order(), Props(root.GetProperty("properties").GetProperty("scopes")));
        Assert.Equal(AgentDefinitionLoader.KnowledgeKeys.Order(), Props(root.GetProperty("properties").GetProperty("knowledge")));
        Assert.Equal(AgentDefinitionLoader.MemoryKeys.Order(), Props(root.GetProperty("properties").GetProperty("memory")));
        Assert.Equal(AgentDefinitionLoader.LimitKeys.Order(), Props(root.GetProperty("properties").GetProperty("limits")));
        Assert.Equal(AgentDefinitionLoader.ToolKeys.Order(), Props(root.GetProperty("properties").GetProperty("tools").GetProperty("items")));
        Assert.Equal(AgentDefinitionLoader.Audiences.Order(), root.GetProperty("properties").GetProperty("audience").GetProperty("enum").EnumerateArray().Select(e => e.GetString()!).Order());
        Assert.Equal(AgentDefinitionLoader.PromptingNames.Order(), root.GetProperty("properties").GetProperty("tools").GetProperty("items").GetProperty("properties").GetProperty("prompting").GetProperty("enum").EnumerateArray().Select(e => e.GetString()!).Order());
        Assert.Equal(AgentDefinitionLoader.OutputKinds.Order(), root.GetProperty("properties").GetProperty("output").GetProperty("items").GetProperty("enum").EnumerateArray().Select(e => e.GetString()!).Order());
    }

    [Fact]
    public void The_policy_schema_names_the_keys_and_traits_the_reader_reads()
    {
        using var schema = JsonDocument.Parse(AgentPolicyLoader.Schema());
        var root = schema.RootElement;
        string[] Props(JsonElement e) => [.. e.GetProperty("properties").EnumerateObject().Select(p => p.Name).Order()];
        var minimums = root.GetProperty("properties").GetProperty("prompting").GetProperty("properties").GetProperty("minimums");

        Assert.Equal(AgentPolicyLoader.Keys.Order(), Props(root));
        Assert.Equal(AgentPolicyLoader.PromptingKeys.Order(), Props(root.GetProperty("properties").GetProperty("prompting")));
        Assert.Equal(AgentPolicyLoader.LimitKeys.Order(), Props(root.GetProperty("properties").GetProperty("limits")));
        Assert.Equal(Enum.GetValues<Traits>().Where(t => t != Traits.None).SelectMany(t => t.Names()).Order(), Props(minimums));
        var rule = root.GetProperty("properties").GetProperty("data-rules").GetProperty("items");
        string[] Values(JsonElement e) => [.. e.GetProperty("enum").EnumerateArray().Select(v => v.GetString()!).Order()];
        Assert.Equal(AgentPolicyLoader.RuleKeys.Order(), Props(rule));
        Assert.Equal(AgentDataMatch.Keys.Order(), Props(rule.GetProperty("properties").GetProperty("match")));
        Assert.Equal(ModelProviderConnection.Localities.Order(), Values(rule.GetProperty("properties").GetProperty("match").GetProperty("properties").GetProperty("model-location")));
        Assert.Equal(AgentDataMatch.AgentKinds.Order(), Values(rule.GetProperty("properties").GetProperty("match").GetProperty("properties").GetProperty("agent")));
        Assert.Equal(AgentDataRules.TraitNames.Order(), Props(rule.GetProperty("properties").GetProperty("actions")));
        Assert.Equal(AgentDataRules.Kinds.Order(), Values(root.GetProperty("$defs").GetProperty("ruleKind")));
        Assert.Equal(AgentPolicyLoader.FallbackKeys.Order(), Props(root.GetProperty("properties").GetProperty("fallback")));
    }

    private static bool Valid(string schemaText, string json)
    {
        using var document = JsonDocument.Parse(json);
        return JsonSchema.FromText(schemaText).Evaluate(document.RootElement, new EvaluationOptions { OutputFormat = OutputFormat.List }).IsValid;
    }

    [Fact]
    public void The_schemas_accept_what_the_readers_accept_and_refuse_what_they_refuse()
    {
        var agent = AgentDefinitionLoader.Schema();
        Assert.True(Valid(agent, """{"agent":1,"name":"a","audience":"back-end","model":{"slot":"d"},"tools":[{"command":"x","prompting":"ask"}],"scopes":{"build-projects":"all","semantic-models":["Sales"]},"limits":{"turns":5,"cost":1.5},"knowledge":{"from":["install"]}}"""));
        Assert.False(Valid(agent, """{"agent":1,"name":"A b","audience":"back-end","model":{"slot":"d"}}"""));
        Assert.False(Valid(agent, """{"agent":1,"name":"a","audience":"middle","model":{"slot":"d"}}"""));
        Assert.False(Valid(agent, """{"agent":1,"name":"a","audience":"back-end","model":{"slot":"d"},"tools":[{"command":"x","action":"y"}]}"""));
        Assert.False(Valid(agent, """{"agent":1,"name":"a","audience":"back-end","model":{"slot":"d"},"bogus":1}"""));

        var policy = AgentPolicyLoader.Schema();
        Assert.True(Valid(policy, """{"agent-policy":1,"prompting":{"minimums":{"writes-data":"ask"},"tools":{"x":"ask-once"}},"limits":{"person":{"cost":1},"notify-at":80},"fallback":{"cloud":"refuse"},"data-rules":[{"match":{"model-location":"cloud"},"actions":{"reads-data":"refuse"}}]}"""));
        Assert.False(Valid(policy, """{"agent-policy":1,"prompting":{"minimums":{"writes-stuff":"ask"}}}"""));
        Assert.False(Valid(policy, """{"agent-policy":1,"limits":{"notify-at":100}}"""));
        Assert.True(Valid(policy, """{"agent-policy":1,"data-rules":[{"match":{"channel":"prod"},"actions":{"reads-data":"refuse"}},{"match":{"model-provider":"cloud-model","channel":"prod"},"actions":{"reads-data":"ask"}},{"match":{"agent":"outside"},"actions":{"reads-data":"allow"}},{"match":{},"actions":{"reads-data":"allow"}}]}"""));
        Assert.False(Valid(policy, """{"agent-policy":1,"data-rules":{"channels":{"prod":{"reads-data":"refuse"}}}}"""));
        Assert.False(Valid(policy, """{"agent-policy":1,"data-rules":[{"match":{"mcp-client":"claude-desktop"},"actions":{"reads-data":"refuse"}}]}"""));
        Assert.False(Valid(policy, """{"agent-policy":1,"data-rules":[{"match":{"model-location":"orbit"},"actions":{"reads-data":"refuse"}}]}"""));
        Assert.False(Valid(policy, """{"agent-policy":1,"data-rules":[{"match":{"channel":"prod"}}]}"""));
    }
}
