using System.Text.Json.Nodes;
using DbDataKit.Agents;
using DbDataKit.Cli;

namespace DbDataKit.Operations.Tests;

/// <summary>The agent data rules of the install policy, enforced by <see cref="AgentDataRuleStage"/> through every adapter.</summary>
public sealed class AgentDataRulesTests
{
    private static readonly string[] AgentAdapters = ["mcp", "agent"];

    private static readonly ModelProviderDefinition CloudModel = new("cloud-model", "anthropic", "https://api.example.com", true, "chat", "api-key", "secret:dbdatakit:console:model:cloud-model", []);

    private static readonly ModelProviderDefinition LocalModel = new("local-model", "ollama", "http://localhost:11434/v1", false, "chat", "none", null, []);

    /// <summary>The external model connection the outside agents' MCP clients are registered through: their model runs in the cloud.</summary>
    private static readonly ModelProviderDefinition OutsideAgents = new("outside-agents", "external", "", true, "chat", "none", null, []);

    /// <summary>An external model connection whose outside agents run their model on the install's own machines.</summary>
    private static readonly ModelProviderDefinition OutsideLocal = new("outside-local", "external", "", false, "chat", "none", null, []);

    private static AgentDataRules Rules(string dataRules, params ModelProviderDefinition[] providers)
    {
        var result = AgentPolicyLoader.Load("agent-policy: 1\ndata-rules:\n" + dataRules, "agent-policy.yml");
        Assert.True(result.Ok, string.Join('\n', result.Diagnostics));
        return AgentDataRules.From(result.Policy!, "agent-policy.yml", providers.Length == 0 ? [CloudModel, LocalModel, OutsideAgents, OutsideLocal] : providers);
    }

    private static OperationPipeline Pipeline(AgentDataRules rules, OperationAuditLog? audit = null) =>
        new(new OperationPipelineOptions { Rules = [new AgentDataRuleStage(rules)], Audit = audit });

    /// <summary>An agent's caller: the built-in agent on the model provider <paramref name="via"/>, or an outside agent through the MCP client <paramref name="via"/> registered through <paramref name="connection"/>.</summary>
    private static OperationCaller AgentOf(string adapter, string? via = "cloud-model", string? connection = "outside-agents") =>
        adapter == "mcp"
            ? OperationCaller.Of("ana", ["viewer", "author"], OperationConnection.McpClient, via) with { ModelConnection = connection }
            : OperationCaller.Of("ana", ["viewer", "author"], OperationConnection.EmbeddedAgent, via);

    private static OperationCaller PersonOf(string adapter) =>
        OperationCaller.Of("ana", ["viewer", "author"], adapter == "cli" ? OperationConnection.CommandLine : OperationConnection.Web);

    private static Notes Seeded()
    {
        var notes = new Notes();
        notes.All.Add(new Note("n1", "Q3 plan", 1, [], false, "bo"));
        return notes;
    }

    private static Task<Answer> SearchAsync(string adapter, OperationCaller caller, OperationPipeline pipeline, string channel) =>
        Adapters.CallAsync(adapter, Seeded(), "note search", new JsonObject { ["channel"] = channel }, ["--channel", channel], caller, null, pipeline);

    [Fact]
    public async Task An_agents_read_in_prod_on_a_refusing_provider_is_refused_naming_the_rule_and_where_it_was_set_and_in_dev_it_runs()
    {
        var audit = new OperationAuditLog();
        var pipeline = Pipeline(Rules("""
              - match: { model-provider: cloud-model, channel: prod }
                actions: { reads-data: refuse }
              - match: { agent: outside, channel: prod }
                actions: { reads-data: refuse }
            """), audit);

        foreach (var adapter in AgentAdapters)
        {
            var subject = adapter == "mcp" ? "every outside agent" : "the model provider 'cloud-model'";
            var prod = await SearchAsync(adapter, AgentOf(adapter), pipeline, "prod");
            Assert.Equal($"'note search' is refused for ana's agent by the rule 'reads-data: refuse' of {subject} for the channel 'prod', set in agent-policy.yml. Nothing ran.", prod.Error);
            Assert.Equal($"the rule 'reads-data: refuse' of {subject} for the channel 'prod', set in agent-policy.yml", audit.Entries[^1].Rule);
            Assert.Equal(OperationErrorKinds.Rule, audit.Entries[^1].Outcome);

            var dev = await SearchAsync(adapter, AgentOf(adapter), pipeline, "dev");
            Assert.Null(dev.Error);
            Assert.Equal("Q3 plan", (string?)dev.Output!["notes"]![0]!["title"]);
        }
    }

    [Fact]
    public async Task A_combined_match_holds_only_where_every_key_fits()
    {
        // an outside agent in prod: not in dev, and not the built-in agent in prod
        var pipeline = Pipeline(Rules("  - { match: { agent: outside, channel: prod }, actions: { reads-data: refuse } }\n"));
        Assert.NotNull((await SearchAsync("mcp", AgentOf("mcp", "claude-desktop"), pipeline, "prod")).Error);
        Assert.Null((await SearchAsync("mcp", AgentOf("mcp", "claude-desktop"), pipeline, "dev")).Error);
        Assert.Null((await SearchAsync("agent", AgentOf("agent", "cloud-model"), pipeline, "prod")).Error);

        var builtIn = Pipeline(Rules("  - { match: { agent: built-in }, actions: { reads-data: refuse } }\n"));
        Assert.Equal("'note search' is refused for ana's agent by the rule 'reads-data: refuse' of the built-in agent, set in agent-policy.yml. Nothing ran.",
            (await SearchAsync("agent", AgentOf("agent", "local-model"), builtIn, "dev")).Error);
        Assert.Null((await SearchAsync("mcp", AgentOf("mcp", "claude-desktop"), builtIn, "dev")).Error);
    }

    [Fact]
    public async Task A_persons_own_call_is_never_affected()
    {
        var pipeline = Pipeline(Rules("""
              - match: { channel: prod }
                actions: { reads-data: refuse }
              - match: {}
                actions: { reads-data: refuse }
            """));
        foreach (var adapter in new[] { "cli", "web" })
        {
            var answer = await SearchAsync(adapter, PersonOf(adapter), pipeline, "prod");
            Assert.Null(answer.Error);
            Assert.Equal("Q3 plan", (string?)answer.Output!["notes"]![0]!["title"]);
        }
    }

    [Fact]
    public async Task A_channels_rule_holds_for_every_agent_in_that_channel_and_prod_is_a_channel_like_any_other()
    {
        foreach (var channel in new[] { "prod", "test" })
        {
            var pipeline = Pipeline(Rules($"  - match: {{ channel: {channel} }}\n    actions: {{ reads-data: refuse }}\n"));
            foreach (var adapter in AgentAdapters)
            {
                var refused = await SearchAsync(adapter, AgentOf(adapter, "local-model"), pipeline, channel);
                Assert.Equal($"'note search' is refused for ana's agent by the rule 'reads-data: refuse' of the channel '{channel}', set in agent-policy.yml. Nothing ran.", refused.Error);
                Assert.Null((await SearchAsync(adapter, AgentOf(adapter, "local-model"), pipeline, "other")).Error);
            }
        }
    }

    [Fact]
    public async Task The_strictest_rule_wins_whatever_the_others_allow_and_the_order_does_not_matter()
    {
        const string allowFirst = """
              - { match: { channel: dev }, actions: { reads-data: allow } }
              - { match: { model-provider: cloud-model }, actions: { reads-data: refuse } }
              - { match: { model-provider: local-model }, actions: { reads-data: allow } }
              - { match: { agent: outside }, actions: { reads-data: allow } }
            """;
        var reversed = string.Join('\n', allowFirst.Split('\n', StringSplitOptions.RemoveEmptyEntries).Reverse()) + "\n";
        foreach (var rules in new[] { allowFirst, reversed })
        {
            var pipeline = Pipeline(Rules(rules));
            var refused = await SearchAsync("agent", AgentOf("agent", "cloud-model"), pipeline, "dev");
            Assert.Equal("'note search' is refused for ana's agent by the rule 'reads-data: refuse' of the model provider 'cloud-model', set in agent-policy.yml. Nothing ran.", refused.Error);
            Assert.Null((await SearchAsync("agent", AgentOf("agent", "local-model"), pipeline, "dev")).Error);
            // a model provider's rule holds for an outside agent only through the connection its client was registered through, never by the client's name
            Assert.Null((await SearchAsync("mcp", AgentOf("mcp", "claude-desktop"), pipeline, "dev")).Error);
            Assert.Null((await SearchAsync("mcp", AgentOf("mcp", "cloud-model"), pipeline, "dev")).Error);
            Assert.NotNull((await SearchAsync("mcp", AgentOf("mcp", "claude-desktop", connection: "cloud-model"), pipeline, "dev")).Error);
        }
    }

    [Fact]
    public async Task An_operation_that_does_not_read_data_is_not_narrowed()
    {
        var notes = new Notes();
        var pipeline = Pipeline(Rules("  - { match: { channel: prod }, actions: { reads-data: refuse } }\n  - { match: { model-provider: cloud-model }, actions: { reads-data: refuse } }\n"));
        var caller = AgentOf("agent") with { Channel = "prod" };
        var answer = await Adapters.CallAsync("agent", notes, "note list", new JsonObject(), [], caller, null, pipeline);
        Assert.Null(answer.Error);
    }

    [Fact]
    public async Task An_agents_call_that_does_not_name_its_model_provider_or_mcp_client_is_refused_whatever_the_rules_and_a_persons_call_runs()
    {
        var audit = new OperationAuditLog();
        var pipeline = Pipeline(Rules("  - { match: {}, actions: { reads-data: allow } }\n"), audit);
        foreach (var adapter in AgentAdapters)
        {
            // an operation that reads nothing, under a rule that allows every agent: still refused, as a fault of the code that made the caller
            var refused = await Adapters.CallAsync(adapter, Seeded(), "note list", new JsonObject(), [], AgentOf(adapter, via: null), null, pipeline);
            Assert.Equal("'note list' is refused: this agent's call does not name its model provider or MCP client. Nothing ran.", refused.Error);
            Assert.Equal(OperationErrorKinds.Caller, audit.Entries[^1].Outcome);
            Assert.Equal("'note search' is refused: this agent's call does not name its model provider or MCP client. Nothing ran.",
                (await SearchAsync(adapter, AgentOf(adapter, via: ""), pipeline, "dev")).Error);
        }
        foreach (var adapter in new[] { "cli", "web" })
        {
            Assert.Null(PersonOf(adapter).Via);
            Assert.Null((await Adapters.CallAsync(adapter, Seeded(), "note list", new JsonObject(), [], PersonOf(adapter), null, pipeline)).Error);
        }
    }

    [Fact]
    public async Task The_channel_the_input_names_is_compared_without_regard_to_case()
    {
        var pipeline = Pipeline(Rules("  - { match: { channel: prod }, actions: { reads-data: refuse } }\n"));
        Assert.NotNull((await SearchAsync("mcp", AgentOf("mcp"), pipeline, "PROD")).Error);
    }

    [Fact]
    public async Task A_call_in_no_channel_meets_the_rules_that_name_no_channel_only()
    {
        var search = new Notes().Search;
        var outside = AgentOf("mcp", "claude-desktop");
        Assert.Null(outside.Channel);
        var byChannel = new AgentDataRuleStage(Rules("  - { match: { channel: prod }, actions: { reads-data: refuse } }\n  - { match: { agent: outside, channel: prod }, actions: { reads-data: refuse } }\n"));
        Assert.Equal(OperationRuleDecision.Allow, await byChannel.DecideAsync(search, outside, new JsonObject(), CancellationToken.None));
        var byAgent = new AgentDataRuleStage(Rules("  - { match: { agent: outside }, actions: { reads-data: refuse } }\n"));
        Assert.Equal(OperationRules.Refuse, (await byAgent.DecideAsync(search, outside, new JsonObject(), CancellationToken.None)).Kind);
    }

    [Fact]
    public async Task A_rule_on_cloud_model_location_holds_for_a_cloud_provider_added_after_it_and_not_for_a_local_one()
    {
        const string rule = "  - { match: { model-location: cloud }, actions: { reads-data: refuse } }\n";
        var later = new ModelProviderDefinition("cloud-model-2", "openai-compatible", "https://models.example.com/v1", true, "chat", "bearer", "k", []);
        var providers = new List<ModelProviderDefinition> { CloudModel, LocalModel, OutsideAgents, OutsideLocal };
        var current = Rules(rule, [.. providers]);
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Rules = [new AgentDataRuleStage(() => current)] });

        Assert.Equal("'note search' is refused for ana's agent by the rule 'reads-data: refuse' of every cloud model provider, set in agent-policy.yml. Nothing ran.",
            (await SearchAsync("agent", AgentOf("agent", "cloud-model"), pipeline, "dev")).Error);
        // the provider is added a month later: the same rule holds for it, as the host reads the providers again on every call
        providers.Add(later);
        current = Rules(rule, [.. providers]);
        Assert.NotNull((await SearchAsync("agent", AgentOf("agent", "cloud-model-2"), pipeline, "dev")).Error);
        Assert.Null((await SearchAsync("agent", AgentOf("agent", "local-model"), pipeline, "dev")).Error);
        // an outside agent is matched by the locality of the external connection its client was registered through
        Assert.NotNull((await SearchAsync("mcp", AgentOf("mcp", "claude-desktop"), pipeline, "dev")).Error);
        Assert.Null((await SearchAsync("mcp", AgentOf("mcp", "claude-desktop", connection: "outside-local"), pipeline, "dev")).Error);
    }

    [Fact]
    public async Task Tess_agent_through_a_cloud_external_connection_is_refused_by_the_cloud_rule_and_not_by_the_built_in_agents_rule()
    {
        // Tess registered her Claude Desktop through the external connection outside-agents, whose locality is cloud
        var tess = OperationCaller.Of("tess", ["viewer"], OperationConnection.McpClient, "claude-desktop") with { ModelConnection = "outside-agents" };
        var cloud = Pipeline(Rules("  - { match: { model-location: cloud }, actions: { reads-data: refuse } }\n"));
        Assert.Equal("'note search' is refused for tess's agent by the rule 'reads-data: refuse' of every cloud model provider, set in agent-policy.yml. Nothing ran.",
            (await SearchAsync("mcp", tess, cloud, "dev")).Error);

        var builtInOnly = Pipeline(Rules("  - { match: { agent: built-in, model-location: cloud }, actions: { reads-data: refuse } }\n"));
        Assert.Null((await SearchAsync("mcp", tess, builtInOnly, "dev")).Error);
        Assert.NotNull((await SearchAsync("agent", AgentOf("agent", "cloud-model"), builtInOnly, "dev")).Error);

        // an administrator offers a choice: through outside-agents-no-data the client's agent may not read data, through outside-agents it may
        var noData = new ModelProviderDefinition("outside-agents-no-data", "external", "", true, "chat", "none", null, []);
        var choice = Pipeline(Rules("  - { match: { model-provider: outside-agents-no-data }, actions: { reads-data: refuse } }\n", CloudModel, OutsideAgents, noData));
        Assert.Null((await SearchAsync("mcp", tess, choice, "dev")).Error);
        Assert.Equal("'note search' is refused for tess's agent by the rule 'reads-data: refuse' of the model provider 'outside-agents-no-data', set in agent-policy.yml. Nothing ran.",
            (await SearchAsync("mcp", tess with { ModelConnection = "outside-agents-no-data" }, choice, "dev")).Error);
    }

    [Fact]
    public async Task A_rule_that_asks_makes_the_agents_read_wait_for_the_person()
    {
        var pipeline = Pipeline(Rules("  - { match: { model-location: cloud }, actions: { reads-data: ask } }\n"));
        var approver = new RecordingApprover(false);
        var answer = await Adapters.CallAsync("agent", Seeded(), "note search", new JsonObject { ["channel"] = "dev" }, [], AgentOf("agent"), approver, pipeline);
        Assert.Equal("ana did not approve 'note search' (not now). Nothing ran and nothing changed.", answer.Error);
        Assert.Equal("the rule 'reads-data: ask' of every cloud model provider, set in agent-policy.yml", Assert.Single(approver.Asked).Rule);
    }

    [Fact]
    public async Task A_host_gives_the_stage_the_rules_as_they_are_now()
    {
        // no rule yet; the install has the client's external connection, so its location reads
        var current = AgentDataRules.From(AgentPolicy.None, "agent-policy.yml", [OutsideAgents]);
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Rules = [new AgentDataRuleStage(() => current)] });
        Assert.Null((await SearchAsync("mcp", AgentOf("mcp"), pipeline, "prod")).Error);
        current = Rules("  - { match: { channel: prod }, actions: { reads-data: refuse } }\n");
        Assert.NotNull((await SearchAsync("mcp", AgentOf("mcp"), pipeline, "prod")).Error);
    }

    [Fact]
    public async Task A_web_call_signed_in_with_an_mcp_clients_token_is_that_clients_agent_and_its_rules_hold()
    {
        var pipeline = Pipeline(Rules("  - { match: { agent: outside, channel: prod }, actions: { reads-data: refuse } }\n"));
        var person = PersonOf("web");
        var throughClient = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
        [
            new(DbDataKit.Web.Auth.PasswordCredentials.MethodClaim, DbDataKit.Web.Auth.AgentClientClaims.Method),
            new(DbDataKit.Web.Auth.AgentClientClaims.Client, "claude-desktop"),
            new(DbDataKit.Web.Auth.AgentClientClaims.Connection, "outside-agents"),
        ], "test"));
        var signedIn = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([], "test"));

        var agent = DbDataKit.Web.Auth.AgentClientClaims.Caller(throughClient, person);
        Assert.Equal((OperationConnection.McpClient, "claude-desktop", "outside-agents", "ana"), (agent.Connection, agent.Via, agent.ModelConnection, agent.Person));
        Assert.Equal("'note search' is refused for ana's agent by the rule 'reads-data: refuse' of every outside agent for the channel 'prod', set in agent-policy.yml. Nothing ran.",
            (await SearchAsync("web", agent, pipeline, "prod")).Error);
        Assert.Same(person, DbDataKit.Web.Auth.AgentClientClaims.Caller(signedIn, person));
        Assert.Null((await SearchAsync("web", person, pipeline, "prod")).Error);
        // the client's claim counts only on a principal that signed in with a client's token
        var forged = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new(DbDataKit.Web.Auth.AgentClientClaims.Client, "x")], "test"));
        Assert.Null(DbDataKit.Web.Auth.AgentClientClaims.ClientOf(forged));
    }

    [Fact]
    public async Task A_policy_that_does_not_read_stops_every_agents_call_naming_the_file_and_its_first_error_and_a_persons_call_runs()
    {
        var broken = AgentPolicyLoader.Load("agent-policy: 1\ndata-rules:\n\t- { match: {}, actions: { reads-data: allow } }\n", "agent-policy.yml");
        Assert.False(broken.Ok);
        var first = broken.Diagnostics.First(d => d.Severity == DbDataKit.Config.Yaml.ConfigSeverity.Error);
        var current = AgentDataRules.From(broken, "agent-policy.yml", [CloudModel, LocalModel]);
        var audit = new OperationAuditLog();
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Rules = [new AgentDataRuleStage(() => current)], Audit = audit });
        var expected = $"agent-policy.yml does not read, and no agent's call runs until it is fixed: {first}";

        foreach (var adapter in AgentAdapters)
        {
            // a read and an operation that reads no data alike: the file decides every agent's call, and it cannot be read
            Assert.Equal($"'note search' is refused for ana's agent: {expected}. Nothing ran.", (await SearchAsync(adapter, AgentOf(adapter), pipeline, "dev")).Error);
            Assert.Equal(OperationErrorKinds.Rule, audit.Entries[^1].Outcome);
            Assert.Equal($"'note list' is refused for ana's agent: {expected}. Nothing ran.",
                (await Adapters.CallAsync(adapter, Seeded(), "note list", new JsonObject(), [], AgentOf(adapter), null, pipeline)).Error);
        }
        foreach (var adapter in new[] { "cli", "web" })
            Assert.Null((await SearchAsync(adapter, PersonOf(adapter), pipeline, "dev")).Error);

        // once the file reads, it decides the agents' calls again
        current = Rules("  - { match: { channel: prod }, actions: { reads-data: refuse } }\n");
        Assert.Null((await SearchAsync("mcp", AgentOf("mcp"), pipeline, "dev")).Error);
        Assert.NotNull((await SearchAsync("mcp", AgentOf("mcp"), pipeline, "prod")).Error);
        // no policy file at all is no rules, not an error
        current = AgentDataRules.From((AgentPolicyResult?)null, "agent-policy.yml", [CloudModel, LocalModel]);
        Assert.Null((await SearchAsync("agent", AgentOf("agent"), pipeline, "prod")).Error);
    }

    [Fact]
    public async Task An_agent_on_a_model_provider_whose_location_cannot_be_read_is_stopped_whatever_the_rules_and_a_persons_call_runs()
    {
        // the rule would refuse a cloud provider's read; cloud-model's connection file stopped reading, so the install's list no longer has it
        var pipeline = Pipeline(Rules("  - { match: { model-location: cloud }, actions: { reads-data: refuse } }\n", LocalModel));

        Assert.Equal("'note search' is refused for ana's agent: the location of model provider 'cloud-model' can't be read. Nothing ran.",
            (await SearchAsync("agent", AgentOf("agent", "cloud-model"), pipeline, "dev")).Error);
        Assert.Equal("'note list' is refused for ana's agent: the location of model provider 'cloud-model' can't be read. Nothing ran.",
            (await Adapters.CallAsync("agent", Seeded(), "note list", new JsonObject(), [], AgentOf("agent", "cloud-model"), null, pipeline)).Error);
        // with no rule at all, the same
        Assert.Equal("'note search' is refused for ana's agent: the location of model provider 'unknown-model' can't be read. Nothing ran.",
            (await SearchAsync("agent", AgentOf("agent", "unknown-model"), Pipeline(AgentDataRules.From(AgentPolicy.None, "agent-policy.yml", [LocalModel])), "dev")).Error);
        // a provider whose location reads is decided by the rules; a person's call is not affected
        Assert.Null((await SearchAsync("agent", AgentOf("agent", "LOCAL-MODEL"), pipeline, "dev")).Error);
        Assert.Null((await SearchAsync("web", PersonOf("web"), pipeline, "dev")).Error);
    }

    [Fact]
    public async Task An_outside_agent_whose_external_connection_does_not_read_is_stopped_naming_it_whatever_the_rules()
    {
        // the rule would refuse a cloud connection's read; outside-agents' connection file stopped reading, so the install's list no longer has it
        var pipeline = Pipeline(Rules("  - { match: { model-location: cloud }, actions: { reads-data: refuse } }\n", LocalModel, OutsideLocal));

        Assert.Equal("'note search' is refused for ana's agent: the location of model provider 'outside-agents' can't be read. Nothing ran.",
            (await SearchAsync("mcp", AgentOf("mcp", "claude-desktop", connection: "outside-agents"), pipeline, "dev")).Error);
        Assert.Equal("'note list' is refused for ana's agent: the location of model provider 'outside-agents' can't be read. Nothing ran.",
            (await Adapters.CallAsync("mcp", Seeded(), "note list", new JsonObject(), [], AgentOf("mcp", "claude-desktop", connection: "outside-agents"), null, pipeline)).Error);
        // an outside agent through an external connection that reads is decided by the rules, and a person's call is not affected
        Assert.Null((await SearchAsync("mcp", AgentOf("mcp", "claude-desktop", connection: "outside-local"), pipeline, "dev")).Error);
        Assert.Null((await SearchAsync("web", PersonOf("web"), pipeline, "dev")).Error);
    }

    [Fact]
    public void Every_rule_kind_of_this_version_is_one_every_operation_accepts()
    {
        var search = new Notes().Search;
        Assert.All(AgentDataRules.Kinds, kind => Assert.Null(OperationRules.Check(search, kind)));
        Assert.True(search.Traits.HasFlag(Traits.ReadsData));
    }
}
