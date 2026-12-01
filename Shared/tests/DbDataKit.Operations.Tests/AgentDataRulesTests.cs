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

    private static AgentDataRules Rules(string dataRules)
    {
        var result = AgentPolicyLoader.Load("agent-policy: 1\ndata-rules:\n" + dataRules, "agent-policy.yml");
        Assert.True(result.Ok, string.Join('\n', result.Diagnostics));
        return AgentDataRules.From(result.Policy!, "agent-policy.yml", [CloudModel, LocalModel]);
    }

    private static OperationPipeline Pipeline(AgentDataRules rules, OperationAuditLog? audit = null) =>
        new(new OperationPipelineOptions { Rules = [new AgentDataRuleStage(rules)], Audit = audit });

    private static OperationCaller AgentOf(string adapter, string? via = "cloud-model") =>
        OperationCaller.Of("ana", ["viewer", "author"], adapter == "mcp" ? OperationConnection.McpClient : OperationConnection.EmbeddedAgent, via);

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
    public async Task An_agents_read_in_prod_through_a_refusing_provider_is_refused_naming_the_rule_and_where_it_was_set_and_in_dev_it_runs()
    {
        var audit = new OperationAuditLog();
        var pipeline = Pipeline(Rules("""
              model-providers:
                cloud-model: { reads-data: { prod: refuse } }
              mcp-clients:
                cloud-model: { reads-data: { prod: refuse } }
            """), audit);

        foreach (var adapter in AgentAdapters)
        {
            var subject = adapter == "mcp" ? "the MCP client 'cloud-model'" : "the model provider 'cloud-model'";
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
    public async Task A_persons_own_call_is_never_affected()
    {
        var pipeline = Pipeline(Rules("""
              channels:
                prod: { reads-data: refuse }
              model-providers:
                cloud-model: { reads-data: refuse }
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
            var pipeline = Pipeline(Rules($"  channels:\n    {channel}: {{ reads-data: refuse }}\n"));
            foreach (var adapter in AgentAdapters)
            {
                var refused = await SearchAsync(adapter, AgentOf(adapter, "local-model"), pipeline, channel);
                Assert.Equal($"'note search' is refused for ana's agent by the rule 'reads-data: refuse' of the channel '{channel}', set in agent-policy.yml. Nothing ran.", refused.Error);
                Assert.Null((await SearchAsync(adapter, AgentOf(adapter, "local-model"), pipeline, "other")).Error);
            }
        }
    }

    [Fact]
    public async Task The_strictest_rule_wins_whatever_the_others_allow()
    {
        var pipeline = Pipeline(Rules("""
              channels:
                dev: { reads-data: allow }
              model-providers:
                cloud-model: { reads-data: refuse }
                local-model: { reads-data: allow }
              mcp-clients:
                claude-desktop: { reads-data: allow }
            """));

        var refused = await SearchAsync("agent", AgentOf("agent", "cloud-model"), pipeline, "dev");
        Assert.Equal("'note search' is refused for ana's agent by the rule 'reads-data: refuse' of the model provider 'cloud-model', set in agent-policy.yml. Nothing ran.", refused.Error);
        Assert.Null((await SearchAsync("agent", AgentOf("agent", "local-model"), pipeline, "dev")).Error);
        // a model provider's rule is about the built-in agent on it; an MCP client of the same name is another thing
        Assert.Null((await SearchAsync("mcp", AgentOf("mcp", "claude-desktop"), pipeline, "dev")).Error);
        Assert.Null((await SearchAsync("mcp", AgentOf("mcp", "cloud-model"), pipeline, "dev")).Error);
    }

    [Fact]
    public async Task An_operation_that_does_not_read_data_is_not_narrowed()
    {
        var notes = new Notes();
        var pipeline = Pipeline(Rules("  channels:\n    prod: { reads-data: refuse }\n  model-providers:\n    cloud-model: { reads-data: refuse }\n"));
        var caller = AgentOf("agent") with { Channel = "prod" };
        var answer = await Adapters.CallAsync("agent", notes, "note list", new JsonObject(), [], caller, null, pipeline);
        Assert.Null(answer.Error);
    }

    [Fact]
    public async Task An_agent_that_does_not_name_its_model_provider_is_held_to_every_providers_rule_without_being_told_its_name()
    {
        var pipeline = Pipeline(Rules("  model-providers:\n    cloud-model: { reads-data: refuse }\n"));
        var refused = await SearchAsync("agent", AgentOf("agent", via: null), pipeline, "dev");
        Assert.Equal("'note search' is refused for ana's agent by the rule 'reads-data: refuse' of a model provider, which holds for an agent that does not name its model provider, set in agent-policy.yml. Nothing ran.", refused.Error);
        Assert.DoesNotContain("cloud-model", refused.Error);
        // an MCP client's agent is not held to a model provider's rule
        Assert.Null((await SearchAsync("mcp", AgentOf("mcp", via: null), pipeline, "dev")).Error);
    }

    [Fact]
    public async Task The_channel_the_input_names_is_compared_without_regard_to_case()
    {
        var pipeline = Pipeline(Rules("  channels:\n    prod: { reads-data: refuse }\n"));
        Assert.NotNull((await SearchAsync("mcp", AgentOf("mcp"), pipeline, "PROD")).Error);
    }

    [Fact]
    public async Task The_earlier_cloud_providers_form_still_reads_and_refuses_an_agent_on_a_cloud_provider_only()
    {
        var pipeline = Pipeline(Rules("  cloud-providers: { reads-data: refuse }\n"));

        var cloud = await SearchAsync("agent", AgentOf("agent", "cloud-model"), pipeline, "dev");
        Assert.Equal("'note search' is refused for ana's agent by the rule 'reads-data: refuse' of the model provider 'cloud-model', set in agent-policy.yml under data-rules: cloud-providers. Nothing ran.", cloud.Error);
        Assert.Null((await SearchAsync("agent", AgentOf("agent", "local-model"), pipeline, "dev")).Error);
        Assert.Null((await SearchAsync("mcp", AgentOf("mcp", "claude-desktop"), pipeline, "dev")).Error);
    }

    [Fact]
    public async Task The_earlier_forms_ask_makes_the_agents_read_on_a_cloud_provider_wait_for_the_person()
    {
        var pipeline = Pipeline(Rules("  cloud-providers: { reads-data: ask }\n"));
        var approver = new RecordingApprover(false);
        var answer = await Adapters.CallAsync("agent", Seeded(), "note search", new JsonObject { ["channel"] = "dev" }, [], AgentOf("agent"), approver, pipeline);
        Assert.Equal("ana did not approve 'note search' (not now). Nothing ran and nothing changed.", answer.Error);
        Assert.Equal("the rule 'reads-data: ask' of the model provider 'cloud-model', set in agent-policy.yml under data-rules: cloud-providers", Assert.Single(approver.Asked).Rule);
    }

    [Fact]
    public async Task A_host_gives_the_stage_the_rules_as_they_are_now()
    {
        var current = AgentDataRules.None;
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Rules = [new AgentDataRuleStage(() => current)] });
        Assert.Null((await SearchAsync("mcp", AgentOf("mcp"), pipeline, "prod")).Error);
        current = Rules("  channels:\n    prod: { reads-data: refuse }\n");
        Assert.NotNull((await SearchAsync("mcp", AgentOf("mcp"), pipeline, "prod")).Error);
    }

    [Fact]
    public async Task A_web_call_signed_in_with_an_mcp_clients_token_is_that_clients_agent_and_its_rules_hold()
    {
        var pipeline = Pipeline(Rules("  mcp-clients:\n    claude-desktop: { reads-data: { prod: refuse } }\n"));
        var person = PersonOf("web");
        var throughClient = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity(
        [
            new(DbDataKit.Web.Auth.PasswordCredentials.MethodClaim, DbDataKit.Web.Auth.AgentClientClaims.Method),
            new(DbDataKit.Web.Auth.AgentClientClaims.Client, "claude-desktop"),
        ], "test"));
        var signedIn = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([], "test"));

        var agent = DbDataKit.Web.Auth.AgentClientClaims.Caller(throughClient, person);
        Assert.Equal((OperationConnection.McpClient, "claude-desktop", "ana"), (agent.Connection, agent.Via, agent.Person));
        Assert.Equal("'note search' is refused for ana's agent by the rule 'reads-data: refuse' of the MCP client 'claude-desktop' for the channel 'prod', set in agent-policy.yml. Nothing ran.",
            (await SearchAsync("web", agent, pipeline, "prod")).Error);
        Assert.Same(person, DbDataKit.Web.Auth.AgentClientClaims.Caller(signedIn, person));
        Assert.Null((await SearchAsync("web", person, pipeline, "prod")).Error);
        // the client's claim counts only on a principal that signed in with a client's token
        var forged = new System.Security.Claims.ClaimsPrincipal(new System.Security.Claims.ClaimsIdentity([new(DbDataKit.Web.Auth.AgentClientClaims.Client, "x")], "test"));
        Assert.Null(DbDataKit.Web.Auth.AgentClientClaims.ClientOf(forged));
    }

    [Fact]
    public void Every_rule_kind_of_this_version_is_one_every_operation_accepts()
    {
        var search = new Notes().Search;
        Assert.All(AgentDataRules.Kinds, kind => Assert.Null(OperationRules.Check(search, kind)));
        Assert.True(search.Traits.HasFlag(Traits.ReadsData));
    }
}
