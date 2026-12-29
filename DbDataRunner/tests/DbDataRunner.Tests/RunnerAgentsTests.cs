using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Agents;
using DbDataKit.Agents.Publishing;
using DbDataKit.Runner;
using DbDataKit.Runner.Api;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataRunner.Tests;

/// <summary>
/// The agents a runner holds, through its API as a console reaches it: an agent is published and its model slot bound with the same calls as a package; <c>POST /api/v1/agents/{name}/evaluate</c> refuses, naming what the channel lacks,
/// and otherwise installs the built-in package <c>dbdatakit-agents</c> once and queues its task; <c>GET /api/v1/agents/{name}/evaluations</c> answers the kept scores, which a promotion of the agent reads.
/// </summary>
public sealed class RunnerAgentsTests
{
    private const string Agent = "agent: 1\nname: triage\naudience: back-end\nmodel: {slot: default}\n";

    private static async Task<HttpStatusCode> Send(IDefinitionsLink link, HttpMethod method, string path, object body)
    {
        using var response = await link.SendAsync(method, path, JsonContent.Create(body), CancellationToken.None);
        Assert.True(response.IsSuccessStatusCode, $"{method} {path}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        return response.StatusCode;
    }

    private static async Task Publish(IDefinitionsLink publisher)
    {
        Assert.Equal(HttpStatusCode.OK, await Send(publisher, HttpMethod.Put, "bindings/dev/agent/triage", new { slots = new Dictionary<string, string> { ["model:default"] = "claude/claude-test" } }));
        Assert.Equal(HttpStatusCode.OK, await Send(publisher, HttpMethod.Put, "definitions/agent/triage", new { manifest = Agent, channel = "dev" }));
    }

    [Fact]
    public async Task An_evaluation_is_refused_naming_what_the_channel_lacks_and_otherwise_starts_the_built_in_task()
    {
        await using var h = new RunnerHarness(channels: ["dev", "prod"]);
        await h.StartAsync();
        var start = new { channel = "dev", on_behalf_of = "Ada via Main console" };

        Assert.Equal(HttpStatusCode.Forbidden, (await h.PostAsync("/api/v1/agents/triage/evaluate", ServerRole.Viewer, start)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostAsync("/api/v1/agents/triage/evaluate", ServerRole.Operator, new { channel = "staging" })).Status);
        var (missing, why) = await h.PostAsync("/api/v1/agents/triage/evaluate", ServerRole.Operator, start);
        Assert.Equal(HttpStatusCode.Conflict, missing);
        Assert.Contains("The run needs the agent 'triage', which is not active in channel 'dev'", (string)why!["error"]!);

        // published through the same API as a package: the binding of its model slot in the channel, then the definition (which the runner refuses while the slot is unbound there)
        var publisher = h.Link(ServerRole.Publisher);
        await Publish(publisher);

        var (queued, run) = await h.PostAsync("/api/v1/agents/triage/evaluate", ServerRole.Operator, start);
        Assert.Equal(HttpStatusCode.Accepted, queued);
        Assert.Equal(($"{AgentsPackage.Name}/dev/{AgentsPackage.Evaluate}", "triage"), ((string?)run!["task"], (string?)run["agent"]));
        Assert.True(Guid.TryParse((string?)run["run_id"], out _));
        var installed = new RunnerPublishing(h.State).Publisher.HeadsOf(RunnerPublishing.Kind, AgentsPackage.Name);
        Assert.Equal(("dev", 1), (Assert.Single(installed).Channel, installed[0].Active));

        var refused = h.Audit.Read(new AuditQuery(Verb: RunnerAgentsApi.Verb, Limit: 50));
        Assert.Equal(3, refused.Count);
        Assert.All(refused, e => Assert.Equal(AuditEvent.Refused, e.Entry.Outcome));
    }

    [Fact]
    public async Task The_kept_scores_are_read_by_version_and_a_promotion_below_the_minimum_warns_naming_the_score()
    {
        await using var h = new RunnerHarness(channels: ["dev", "prod"]);
        await h.StartAsync();
        await Publish(h.Link(ServerRole.Publisher));
        var at = DateTimeOffset.Parse("2026-12-20T10:00:00Z");
        var store = new EvaluationStore(h.State);
        store.Save(new EvaluationRunRow("run-1", "triage", "1", "dev", "claude/claude-test", "{}", "runner", 0.5m, 1, 2, 0.01m, at, at.AddMinutes(1),
            [new EvaluationCaseRow("run-1", "late-order", "Is order 17 late?", 1m, true, "Yes.", "[]", 10, 2, 0.005m, null), new EvaluationCaseRow("run-1", "refund", "Refund 9?", 0m, false, "No.", "[]", 10, 2, 0.005m, null)]));

        var (listed, runs) = await h.GetAsync("/api/v1/agents/triage/evaluations?channel=dev&version=1");
        Assert.Equal(HttpStatusCode.OK, listed);
        var only = Assert.Single(runs!["runs"]!.AsArray());
        Assert.Equal(("run-1", 0.5m), ((string?)only!["id"], (decimal)only["score"]!));
        Assert.Empty((await h.GetAsync("/api/v1/agents/triage/evaluations?channel=dev&version=2")).Body!["runs"]!.AsArray());
        var (one, detail) = await h.GetAsync("/api/v1/agents/triage/evaluations?run=run-1");
        Assert.Equal(HttpStatusCode.OK, one);
        Assert.Equal(["late-order", "refund"], detail!["cases"]!.AsArray().Select(c => (string)c!["name"]!));
        Assert.Equal(HttpStatusCode.NotFound, (await h.GetAsync("/api/v1/agents/other/evaluations?run=run-1")).Status);

        // the console's promotion reads the score through the same link it promotes through, as the signed-in person
        var promote = new PromoteRequest(AgentDefinitions.Agent, "triage", "dev", "prod");
        var warning = await AgentPromotionGate.WarningAsync(h.Link(ServerRole.Viewer), promote, 0.8m, CancellationToken.None);
        Assert.Contains("scored 0.50 in its last evaluation (1 of 2 cases passed), below the minimum of 0.80 set for prod", warning);
        Assert.Null(await AgentPromotionGate.WarningAsync(h.Link(ServerRole.Viewer), promote, 0.5m, CancellationToken.None));
    }

    [Fact]
    public async Task With_require_signatures_an_unsigned_agent_is_refused_like_a_package()
    {
        await using var h = new RunnerHarness(channels: ["dev", "prod"]);
        await h.StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await h.CallAsync(HttpMethod.Put, "/api/v1/settings/require_signatures", ServerRole.Admin, new { value = true })).Status);
        var publisher = h.Link(ServerRole.Publisher);
        await Send(publisher, HttpMethod.Put, "bindings/dev/agent/triage", new { slots = new Dictionary<string, string> { ["model:default"] = "claude/claude-test" } });

        using var refused = await publisher.SendAsync(HttpMethod.Put, "definitions/agent/triage", JsonContent.Create(new { manifest = Agent, channel = "dev" }), CancellationToken.None);

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains("This runner requires signed versions (require_signatures is on) and the agent 'triage' has no valid signature", await refused.Content.ReadAsStringAsync());
        Assert.Empty(new DefinitionStore(h.State).Versions(AgentDefinitions.Agent, "triage"));
    }

    [Theory]
    [InlineData(AgentsPackage.Name)]
    [InlineData(MetadataPackage.Name)]
    public async Task A_publisher_cannot_publish_under_a_built_in_package_name_so_no_package_of_its_own_keeps_a_score(string name)
    {
        await using var h = new RunnerHarness(channels: ["dev", "prod"]);
        await h.StartAsync();
        var manifest = name == AgentsPackage.Name ? BuiltInPackages.Agents() : BuiltInPackages.Metadata();

        using var refused = await h.Link(ServerRole.Publisher).SendAsync(HttpMethod.Put, $"definitions/{RunnerPublishing.Kind}/{name}", JsonContent.Create(new { manifest, channel = "dev" }), CancellationToken.None);

        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Contains($"'{name}' is the name of a package this runner ships with its program and installs itself", await refused.Content.ReadAsStringAsync());
        Assert.Empty(new DefinitionStore(h.State).Versions(RunnerPublishing.Kind, name));
    }
}
