using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Server;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The console links a Runner group with a Gateway group it manages: the Gateway's address goes into the Runner group's settings and a rule into the
/// trust policy, both committed to the console's configuration repository, and the policy it publishes lets the Runner group call the Gateway group.
/// Nothing is sent to either server and no code is made.
/// </summary>
public sealed class ConsoleLinkTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication app = null!;
    private HttpClient http = null!;
    private PairableServer gateway = null!;
    private PairableServer workspace = null!;
    private PairableServer runner = null!;

    public async ValueTask InitializeAsync()
    {
        gateway = await PairableServer.StartAsync(product: "dbdatakit-gateway", instanceId: "gateway-1");
        runner = await PairableServer.StartAsync(product: "dbdatakit-runner", instanceId: "runner-1");
        workspace = await PairableServer.StartAsync(product: "dbdatakit-workspace", instanceId: "workspace-1");
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
        await app.StartAsync();
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
        var every = ServerRole.Admin | ServerRole.Operator | ServerRole.Author | ServerRole.Approver;
        await gateway.JoinAsync(app, every, "Edge gateway", group: "edge");
        await runner.JoinAsync(app, every, "Runner", group: "eu");
        await workspace.JoinAsync(app, every, "Authoring");
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        foreach (var s in new[] { gateway, runner, workspace }) await s.DisposeAsync();
        TestFolders.Delete(directory);
    }

    private Task<HttpResponseMessage> Link(ConsoleRole role, object body)
    {
        var session = TestPeople.Session(app.Services, "Ana", role);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/instances/link") { Content = JsonContent.Create(body) };
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        return http.SendAsync(request);
    }

    private string Volume => app.Services.GetRequiredService<ConsoleConfigRepository>().Directory;

    [Fact]
    public async Task A_runner_group_is_linked_with_a_gateway_group_by_its_settings_and_a_policy_rule_that_the_published_policy_carries()
    {
        var linked = await Link(ConsoleRole.Admin, new { from = "runner-1", to = "gateway-1" });
        Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
        var answer = JsonNode.Parse(await linked.Content.ReadAsStringAsync())!;
        Assert.Equal("{ caller: runner/eu, call: gateway/edge, areas: [data, lineage] }", (string)answer["rule"]!);
        var address = $"gateway/edge {gateway.Url.GetLeftPart(UriPartial.Authority)}";
        Assert.Equal(address, (string)answer["address"]!);

        // the Runner group's settings name the Gateway, and the policy has the rule
        Assert.Contains(address, File.ReadAllText(Path.Combine(Volume, "servers", "runner-1", "runner.yaml")));
        Assert.Contains("caller: runner/eu", File.ReadAllText(Path.Combine(Volume, DbDataKit.Trust.TrustPolicy.FileName)));
        // the policy the console publishes lets a Runner of group eu call the data and lineage of a Gateway of group edge, and nothing else
        await gateway.PublishAsync(app);
        var policy = gateway.Trust.Policy()!.Policy;
        var from = DbDataKit.Trust.SuiteName.Of("runner", "eu", "runner-7");
        var to = DbDataKit.Trust.SuiteName.Of("gateway", "edge", "gateway-1");
        Assert.True(policy.MayCall(from, to, "data"));
        Assert.True(policy.MayCall(from, to, "lineage"));
        Assert.False(policy.MayCall(DbDataKit.Trust.SuiteName.Of("runner", "us", "runner-8"), to, "data"));

        // linking again changes nothing and adds no second rule
        var again = JsonNode.Parse(await (await Link(ConsoleRole.Admin, new { from = "runner-1", to = "gateway-1" })).Content.ReadAsStringAsync())!;
        Assert.Null((string?)again["rule"]);
        Assert.Single(File.ReadAllLines(Path.Combine(Volume, DbDataKit.Trust.TrustPolicy.FileName)), l => l.Contains("caller: runner/eu", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Only_a_runner_and_a_gateway_can_be_linked()
    {
        foreach (var wrong in new[] { new { from = "workspace-1", to = "gateway-1" }, new { from = "runner-1", to = "workspace-1" }, new { from = "gateway-1", to = "runner-1" }, new { from = "runner-1", to = "runner-1" } })
            Assert.Equal(HttpStatusCode.BadRequest, (await Link(ConsoleRole.Admin, wrong)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Link(ConsoleRole.Admin, new { from = "runner-1", to = "nobody" })).StatusCode);
        Assert.False(File.Exists(Path.Combine(Volume, "servers", "runner-1", "runner.yaml")));
    }

    [Fact]
    public async Task A_viewer_cannot_link_servers()
    {
        var response = await Link(ConsoleRole.Viewer, new { from = "runner-1", to = "gateway-1" });
        Assert.True(response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized, response.StatusCode.ToString());
        Assert.False(File.Exists(Path.Combine(Volume, "servers", "runner-1", "runner.yaml")));
    }
}
