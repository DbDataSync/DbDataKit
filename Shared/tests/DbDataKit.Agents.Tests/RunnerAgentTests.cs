using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Agents.Publishing;
using DbDataKit.State;
using Microsoft.Extensions.AI;

namespace DbDataKit.Agents.Tests;

/// <summary>
/// What an agent on a Runner relies on in this library: a model call travels between the task's process and the runner as JSON and reads back the same (<see cref="ModelExchange"/>); a promotion of an agent between runner groups is refused,
/// naming the score, when the source group's latest evaluation of the version is below the minimum set for the target channel (<see cref="AgentPromotionGate"/>).
/// </summary>
public sealed class RunnerAgentTests
{
    [Fact]
    public void A_model_call_reads_back_as_it_was_written()
    {
        var schema = AIFunctionFactory.Create((string id) => id, "order_show", "Show an order.").JsonSchema;
        ChatMessage[] messages =
        [
            new(ChatRole.System, "You triage orders."),
            new(ChatRole.User, "Is order 17 late?"),
            new(ChatRole.Assistant, [new FunctionCallContent("call-1", "order_show", new Dictionary<string, object?> { ["id"] = "17" })]),
            new(ChatRole.Tool, [new FunctionResultContent("call-1", "order 17: shipped late")]),
        ];
        var options = new ChatOptions { Temperature = 0.2f, MaxOutputTokens = 400, ToolMode = ChatToolMode.Auto, Tools = [AIFunctionFactory.CreateDeclaration("order_show", "Show an order.", schema)] };

        var read = ModelExchange.ReadRequest(ModelExchange.Request(messages, options));
        var again = ModelExchange.OptionsOf(read);

        Assert.Equal(messages.Select(m => m.Role), read.Messages.Select(m => m.Role));
        var call = Assert.IsType<FunctionCallContent>(Assert.Single(read.Messages[2].Contents));
        Assert.Equal(("call-1", "order_show", "17"), (call.CallId, call.Name, call.Arguments!["id"]?.ToString()));
        Assert.Equal("order 17: shipped late", Assert.IsType<FunctionResultContent>(Assert.Single(read.Messages[3].Contents)).Result?.ToString());
        Assert.Equal((0.2f, 400), (again.Temperature, again.MaxOutputTokens));
        var tool = Assert.IsAssignableFrom<AIFunctionDeclaration>(Assert.Single(again.Tools!));
        Assert.Equal("order_show", tool.Name);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(schema.GetRawText()), JsonNode.Parse(tool.JsonSchema.GetRawText())), tool.JsonSchema.GetRawText());

        var answer = new ChatResponse(new ChatMessage(ChatRole.Assistant, "Order 17 shipped late.")) { ModelId = "claude-test", Usage = new Microsoft.Extensions.AI.UsageDetails { InputTokenCount = 180, OutputTokenCount = 12 } };
        var back = ModelExchange.ReadResponse(ModelExchange.Response(answer));
        Assert.Equal(("Order 17 shipped late.", "claude-test", 180L, 12L), (back.Text, back.ModelId, back.Usage!.InputTokenCount ?? 0, back.Usage.OutputTokenCount ?? 0));
    }

    /// <summary>A source group that serves version 3 of the agent in <c>test</c> and keeps the evaluations given.</summary>
    private sealed class Source(params JsonObject[] runs) : IDefinitionsLink
    {
        public string Name => "runner-test";

        public List<string> Asked { get; } = [];

        public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
        {
            Asked.Add(path);
            JsonNode answer = path.StartsWith("definitions/agent/triage", StringComparison.Ordinal)
                ? new JsonObject { ["channels"] = new JsonArray(new JsonObject { ["channel"] = "test", ["active"] = 3 }) }
                : new JsonObject { ["runs"] = new JsonArray([.. runs.Where(r => path.Contains($"version={(string)r["version"]!}", StringComparison.Ordinal)).Select(r => (JsonNode)r.DeepClone())]) };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(answer.ToJsonString(), Encoding.UTF8, "application/json") });
        }
    }

    private static JsonObject Run(int version, decimal score, int passed, int total) => new() { ["version"] = version.ToString(), ["score"] = score, ["passed"] = passed, ["total"] = total };

    private static readonly PromoteRequest Promote = new(AgentDefinitions.Agent, "triage", "test", "prod");

    [Fact]
    public async Task A_promotion_below_the_minimum_is_refused_naming_the_score()
    {
        var source = new Source(Run(3, 0.5m, 1, 2));

        var refused = await Assert.ThrowsAsync<DefinitionPromotionException>(() => AgentPromotionGate.CheckAsync(source, Promote, 0.8m, CancellationToken.None));

        Assert.Equal((409, AgentPromotionGate.Code), (refused.Status, refused.Code));
        Assert.Equal("triage version 3 of test on runner-test cannot be promoted to prod: its last evaluation scored 0.50 (1 of 2 cases passed), below the minimum of 0.80 set for prod.", refused.Message);
        Assert.Contains("agents/triage/evaluations?channel=test&version=3", source.Asked);
    }

    [Fact]
    public async Task A_version_never_evaluated_is_refused_and_one_at_the_minimum_goes_on()
    {
        var unevaluated = await Assert.ThrowsAsync<DefinitionPromotionException>(() => AgentPromotionGate.CheckAsync(new Source(Run(2, 1m, 2, 2)), Promote, 0.8m, CancellationToken.None));
        Assert.Contains("this version has not been evaluated there", unevaluated.Message);

        await AgentPromotionGate.CheckAsync(new Source(Run(3, 0.8m, 4, 5)), Promote, 0.8m, CancellationToken.None);
        await AgentPromotionGate.CheckAsync(new Source(Run(3, 0.8m, 4, 5)), Promote with { Version = 3 }, 0.8m, CancellationToken.None);
    }

    [Fact]
    public async Task With_no_minimum_or_for_another_kind_nothing_is_read()
    {
        var source = new Source();

        await AgentPromotionGate.CheckAsync(source, Promote, null, CancellationToken.None);
        await AgentPromotionGate.CheckAsync(source, Promote with { Kind = AgentDefinitions.Skill }, 0.8m, CancellationToken.None);

        Assert.Empty(source.Asked);
    }
}
