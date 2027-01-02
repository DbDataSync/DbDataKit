using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Runner.Api;
using DbDataKit.Server;
using DbDataKit.State;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The console links a Runner group with a Gateway group it manages: each group's settings name the other's address (the Runner group's
/// <c>gateways</c>, the Gateway group's <c>gateway/link.yaml</c>) and the trust policy gets a rule for each direction, all committed to the console's
/// configuration repository. A group's first join links it by default; a Gateway group is linked with one Runner group; unlinking, forgetting a
/// server or removing the rules ends the link, and the console lists the groups with no partner for Monitoring. Nothing is sent to either server and no
/// code is made.
/// </summary>
public sealed class ConsoleLinkTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication app = null!;
    private HttpClient http = null!;
    private PairableServer gateway = null!;
    private PairableServer workspace = null!;
    private PairableServer runner = null!;
    private readonly List<PairableServer> more = [];

    private const ServerRole Every = ServerRole.Admin | ServerRole.Operator | ServerRole.Author | ServerRole.Approver;

    private const string RunnerRule = "{ caller: runner/eu, call: gateway/edge, areas: [data, lineage] }";
    private const string GatewayRule = "{ caller: gateway/edge, call: runner/eu, areas: [runs] }";

    public async ValueTask InitializeAsync()
    {
        gateway = await PairableServer.StartAsync(product: "dbdatakit-gateway", instanceId: "gateway-1");
        runner = await PairableServer.StartAsync(product: "dbdatakit-runner", instanceId: "runner-1");
        workspace = await PairableServer.StartAsync(product: "dbdatakit-workspace", instanceId: "workspace-1");
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
        await app.StartAsync();
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
        // as the join route does: each group's first join links it with its partner by default
        await JoinedAsync(gateway, "Edge gateway", "edge");
        await JoinedAsync(runner, "Runner", "eu");
        await workspace.JoinAsync(app, Every, "Authoring");
    }

    private async Task<RegisteredInstance> JoinedAsync(PairableServer server, string name, string group)
    {
        var registered = await server.JoinAsync(app, Every, name, group: group);
        Links.LinkJoined(registered);
        return registered;
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        foreach (var s in new[] { gateway, runner, workspace }.Concat(more)) await s.DisposeAsync();
        TestFolders.Delete(directory);
    }

    private ConsoleGroupLinks Links => app.Services.GetRequiredService<ConsoleGroupLinks>();

    private async Task<(HttpStatusCode Status, JsonNode? Body)> Call(ConsoleRole role, HttpMethod method, string path, object? body = null)
    {
        var session = TestPeople.Session(app.Services, "Ana", role);
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : JsonContent.Create(body) };
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
    }

    private Task<(HttpStatusCode Status, JsonNode? Body)> Link(ConsoleRole role, object body) => Call(role, HttpMethod.Post, "/api/instances/link", body);

    private Task<(HttpStatusCode Status, JsonNode? Body)> List() => Call(ConsoleRole.Viewer, HttpMethod.Get, "/api/instances/links");

    private string Volume => app.Services.GetRequiredService<ConsoleConfigRepository>().Directory;

    private string PolicyText => File.ReadAllText(Path.Combine(Volume, TrustPolicy.FileName));

    private string RunnerFile(string id) => Path.Combine(Volume, "servers", id, "runner.yaml");

    private string GatewayFile(string id) => Path.Combine(Volume, "servers", id, "gateway", "link.yaml");

    private static string AddressOf(PairableServer server, string kind, string group) => $"{kind}/{group} {server.Url.GetLeftPart(UriPartial.Authority)}";

    private async Task<PairableServer> StartAsync(string product, string id)
    {
        var server = await PairableServer.StartAsync(product: product, instanceId: id);
        more.Add(server);
        return server;
    }

    [Fact]
    public async Task A_gateway_group_and_a_runner_group_that_join_are_linked_both_ways_with_no_setting()
    {
        // each group's settings name the other's address
        Assert.Contains(AddressOf(gateway, "gateway", "edge"), File.ReadAllText(RunnerFile("runner-1")));
        var link = File.ReadAllText(GatewayFile("gateway-1"));
        Assert.StartsWith("schema: gateway-link/1", link, StringComparison.Ordinal);
        Assert.Contains(AddressOf(runner, "runner", "eu"), link);
        Assert.Null(GatewayLinkConfig.Check(link, GatewayLinkConfig.FileName));
        // the policy has a rule for each direction, and both changes are committed
        Assert.Contains("caller: runner/eu", PolicyText);
        Assert.Contains("caller: gateway/edge", PolicyText);
        var config = app.Services.GetRequiredService<ConsoleConfigRepository>();
        Assert.Empty(config.Uncommitted());
        Assert.Contains(config.History(limit: 5), c => c.Message.Contains("Link Runner group eu with Gateway group edge", StringComparison.Ordinal));

        // the policy the console publishes lets the Runner group tell the Gateway group of changed data and read its lineage, and the Gateway group ask
        // the Runner group to run a task; nothing else, and no other group
        await gateway.PublishAsync(app);
        var policy = gateway.Trust.Policy()!.Policy;
        var r = SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "runner-7");
        var g = SuiteName.Of(LocalSuiteIssuer.TestDomain, "gateway", "edge", "gateway-9");
        Assert.True(policy.MayCall(r, g, "data"));
        Assert.True(policy.MayCall(r, g, "lineage"));
        Assert.True(policy.MayCall(g, r, "runs"));
        Assert.False(policy.MayCall(g, r, "packages"));
        Assert.False(policy.MayCall(SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "us", "runner-8"), g, "data"));
        Assert.False(policy.MayCall(SuiteName.Of(LocalSuiteIssuer.TestDomain, "gateway", "dmz", "gateway-8"), r, "runs"));

        // the list says the link is whole, and no group lacks a partner
        var (status, list) = await List();
        Assert.Equal(HttpStatusCode.OK, status);
        var only = Assert.Single(list!["links"]!.AsArray());
        Assert.Equal("eu", (string)only!["runnerGroup"]!);
        Assert.Equal("edge", (string)only["gatewayGroup"]!);
        Assert.True((bool)only["allowed"]!);
        Assert.Null((string?)only["problem"]);
        Assert.Empty(list["unlinked"]!.AsArray());
    }

    [Fact]
    public async Task A_limited_outbound_list_of_the_runner_group_follows_the_gateway_groups_instances()
    {
        var registry = app.Services.GetRequiredService<ConsoleInstances>().Registry;
        var first = RegisteredInstance.Authority(gateway.Url);
        var second = new Uri("https://gw2.example.com:7822");
        IReadOnlyList<string> Outbound() => (IReadOnlyList<string>)GroupConfigFile.Parse(File.ReadAllText(RunnerFile("runner-1")), "runner.yaml", RunnerGroupConfig.Format, RunnerGroupConfig.Keys).Values[DbDataKit.Outbound.OutboundSettings.Key]!;

        // a group with no list connects anywhere: the link writes no list
        Assert.DoesNotContain("outbound", File.ReadAllText(RunnerFile("runner-1")));

        // an administrator limits the list; linking again puts the Gateway group's instance on it, after the administrator's entries
        File.AppendAllText(RunnerFile("runner-1"), "outbound: [\"tcp://sql01.internal:1433\"]\n");
        var (status, _) = await Link(ConsoleRole.Admin, new { from = "runner-1", to = "gateway-1" });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["tcp://sql01.internal:1433", first], Outbound());

        // a second instance joins: it is added; it is forgotten: its entry goes, and the administrator's and the first instance's stay
        registry.AddAddress("gateway-1", second);
        Links.InstancesChanged("gateway-1");
        Assert.Equal(["tcp://sql01.internal:1433", first, RegisteredInstance.Authority(second)], Outbound());
        Assert.True(registry.RemoveAddress("gateway-1", second));
        Links.InstancesChanged("gateway-1");
        Assert.Equal(["tcp://sql01.internal:1433", first], Outbound());
        Assert.Null(RunnerGroupConfig.Check(File.ReadAllText(RunnerFile("runner-1")), RunnerGroupConfig.FileName));

        // unlinking takes the Gateway group's entries off the list and leaves the rest
        var (unlinked, _) = await Call(ConsoleRole.Admin, HttpMethod.Post, "/api/instances/unlink", new { from = "runner-1", to = "gateway-1" });
        Assert.Equal(HttpStatusCode.OK, unlinked);
        Assert.Equal(["tcp://sql01.internal:1433"], Outbound());
        Assert.Empty(app.Services.GetRequiredService<ConsoleConfigRepository>().Uncommitted());
    }

    [Fact]
    public async Task A_limited_outbound_list_of_the_gateway_group_follows_the_runner_group_it_is_linked_with()
    {
        var outboundFile = Path.Combine(Volume, "servers", "gateway-1", "gateway", "outbound.yaml");
        IReadOnlyList<string> Outbound() => OutboundListFile.Gateway.Read(File.ReadAllText(outboundFile), "gateway/outbound.yaml").Entries!;
        var eu = RegisteredInstance.Authority(runner.Url);

        // a Gateway group with no list connects anywhere: the link writes none
        Assert.False(File.Exists(outboundFile));

        // an administrator limits the list; linking again puts the Runner group's instance on it, after the administrator's entries
        File.WriteAllText(outboundFile, "schema: gateway-outbound/1\noutbound: [\"tcp://erp-db.internal:1433\"]\n");
        var (status, _) = await Link(ConsoleRole.Admin, new { from = "runner-1", to = "gateway-1" });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["tcp://erp-db.internal:1433", eu], Outbound());

        // the link moves to another Runner group: its instance replaces the old one's
        var second = await StartAsync("dbdatakit-runner", "runner-2");
        await JoinedAsync(second, "Runner US", "us");
        (status, _) = await Link(ConsoleRole.Admin, new { from = "runner-2", to = "gateway-1" });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(["tcp://erp-db.internal:1433", RegisteredInstance.Authority(second.Url)], Outbound());

        // unlinking takes the Runner group's entry off and leaves the administrator's
        var (unlinked, _) = await Call(ConsoleRole.Admin, HttpMethod.Post, "/api/instances/unlink", new { from = "runner-2", to = "gateway-1" });
        Assert.Equal(HttpStatusCode.OK, unlinked);
        Assert.Equal(["tcp://erp-db.internal:1433"], Outbound());
        Assert.Null(OutboundListFile.Gateway.Check(File.ReadAllText(outboundFile), "gateway/outbound.yaml"));
        Assert.Empty(app.Services.GetRequiredService<ConsoleConfigRepository>().Uncommitted());
    }

    [Theory]
    [InlineData(new[] { "https://gw.example.com:7822" }, new string[0], new[] { "https://gw.example.com:7822" }, null)]                       // listed already
    [InlineData(new[] { "tcp://gw.example.com:7822" }, new string[0], new[] { "https://gw.example.com:7822" }, null)]                         // listed in another form
    [InlineData(new[] { "https://*.example.com:7822" }, new string[0], new[] { "https://gw.example.com:7822" }, null)]                        // under a wildcard
    [InlineData(new string[0], new string[0], new[] { "https://gw.example.com:7822" }, new[] { "https://gw.example.com:7822" })]              // an empty list gets it
    [InlineData(new[] { "tcp://gw.example.com:7822" }, new[] { "https://gw.example.com:7822" }, new string[0], null)]                        // an administrator's form stays
    [InlineData(new[] { "https://gw.example.com:7822/" }, new[] { "https://gw.example.com:7822" }, new string[0], new string[0])]           // the link's form goes
    public void The_outbound_list_changes_only_by_the_entries_the_link_writes(string[] entries, string[] before, string[] now, string[]? expected) =>
        Assert.Equal(expected, ConsoleLinks.OutboundFor(entries, before, now, "runner.yaml"));

    [Fact]
    public void The_runner_group_names_each_instance_of_its_gateway_group_as_instances_join_and_are_forgotten()
    {
        var registry = app.Services.GetRequiredService<ConsoleInstances>().Registry;
        var second = new Uri("https://gw2.example.com:7822");
        var third = new Uri("https://gw3.example.com:7822");
        string Entry(Uri address) => $"gateway/edge {RegisteredInstance.Authority(address)}";
        IReadOnlyList<string> Gateways() => (IReadOnlyList<string>)GroupConfigFile.Parse(File.ReadAllText(RunnerFile("runner-1")), "runner.yaml", RunnerGroupConfig.Format, RunnerGroupConfig.Keys).Values[RunnerGroupConfig.GatewaysKey]!;

        // a second and a third instance join: the Runner group lists every instance, the first one's first
        registry.AddAddress("gateway-1", second);
        Assert.Single(Links.InstancesChanged("gateway-1"));
        registry.AddAddress("gateway-1", third);
        Links.InstancesChanged("gateway-1");
        Assert.Equal([AddressOf(gateway, "gateway", "edge"), Entry(second), Entry(third)], Gateways());
        Assert.Null(RunnerGroupConfig.Check(File.ReadAllText(RunnerFile("runner-1")), RunnerGroupConfig.FileName));

        // nothing changed: nothing is written; a Runner's instances are not a Gateway's
        Assert.Empty(Links.InstancesChanged("gateway-1"));
        Assert.Empty(Links.InstancesChanged("runner-1"));

        // one is forgotten: the Runner group stops naming it, and the link stays whole
        Assert.True(registry.RemoveAddress("gateway-1", second));
        Links.InstancesChanged("gateway-1");
        Assert.Equal([AddressOf(gateway, "gateway", "edge"), Entry(third)], Gateways());
        Assert.Null(Assert.Single(Links.Read().Links).Problem);
        Assert.Empty(app.Services.GetRequiredService<ConsoleConfigRepository>().Uncommitted());
    }

    [Fact]
    public async Task Linking_again_changes_nothing_and_adds_no_second_rule()
    {
        var (status, again) = await Link(ConsoleRole.Admin, new { from = "runner-1", to = "gateway-1" });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Empty(again!["rules"]!.AsArray());
        Assert.Null((string?)again["replaced"]);
        Assert.Equal(AddressOf(gateway, "gateway", "edge"), (string)again["address"]!);
        Assert.Equal(AddressOf(runner, "runner", "eu"), (string)again["runnerAddress"]!);
        Assert.Single(PolicyText.Split('\n'), l => l.Contains("caller: runner/eu", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_link_moves_a_gateway_group_to_another_runner_group_and_unlink_removes_both_sides_and_the_rules()
    {
        var second = await StartAsync("dbdatakit-runner", "runner-2");
        // a second Runner group joins: the Gateway group keeps its Runner group, and the new one has no partner
        await JoinedAsync(second, "Runner US", "us");
        Assert.False(File.Exists(RunnerFile("runner-2")));
        var (_, list) = await List();
        var lonely = Assert.Single(list!["unlinked"]!.AsArray());
        Assert.Equal("runner-2", (string)lonely!["id"]!);
        Assert.Contains("Runner group us is linked with no Gateway group", (string)lonely["warning"]!, StringComparison.Ordinal);

        // linking the Gateway group with it moves it: the old Runner group's settings and rules go
        var (status, moved) = await Link(ConsoleRole.Admin, new { from = "runner-2", to = "gateway-1" });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("eu", (string?)moved!["replaced"]);
        Assert.Equal(["{ caller: runner/us, call: gateway/edge, areas: [data, lineage] }", "{ caller: gateway/edge, call: runner/us, areas: [runs] }"], moved["rules"]!.AsArray().Select(x => (string)x!));
        Assert.DoesNotContain("gateway/edge", File.ReadAllText(RunnerFile("runner-1")));
        Assert.Contains(AddressOf(second, "runner", "us"), File.ReadAllText(GatewayFile("gateway-1")));
        Assert.DoesNotContain("runner/eu", PolicyText);
        (_, list) = await List();
        Assert.Equal("runner-1", (string)Assert.Single(list!["unlinked"]!.AsArray())!["id"]!);

        // unlinking takes both sides and the rules out, and both groups then lack a partner
        var (unlinked, gone) = await Call(ConsoleRole.Admin, HttpMethod.Post, "/api/instances/unlink", new { from = "runner-2", to = "gateway-1" });
        Assert.Equal(HttpStatusCode.OK, unlinked);
        Assert.Equal(2, gone!["rules"]!.AsArray().Count);
        Assert.DoesNotContain("runner/us", File.ReadAllText(GatewayFile("gateway-1")));
        Assert.DoesNotContain("gateway/edge", File.ReadAllText(RunnerFile("runner-2")));
        Assert.DoesNotContain("rules:", PolicyText);
        (_, list) = await List();
        Assert.Empty(list!["links"]!.AsArray());
        Assert.Equal(["gateway-1", "runner-1", "runner-2"], list["unlinked"]!.AsArray().Select(u => (string)u!["id"]!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task A_link_whose_rules_were_removed_from_the_policy_is_named_as_refused()
    {
        File.WriteAllText(Path.Combine(Volume, TrustPolicy.FileName), $"schema: {TrustPolicy.Schema}\n");
        var (_, list) = await List();
        var link = Assert.Single(list!["links"]!.AsArray());
        Assert.False((bool)link!["allowed"]!);
        Assert.Contains("The trust policy has no rule for the link of Runner group eu and Gateway group edge, so their calls are refused", (string)link["problem"]!, StringComparison.Ordinal);
        // the published policy no longer lets the Runner group call the Gateway group
        await gateway.PublishAsync(app);
        Assert.False(gateway.Trust.Policy()!.Policy.MayCall(SuiteName.Of(LocalSuiteIssuer.TestDomain, "runner", "eu", "runner-7"), SuiteName.Of(LocalSuiteIssuer.TestDomain, "gateway", "edge", "gateway-1"), "data"));
        // linking again writes the rules back
        var (_, again) = await Link(ConsoleRole.Admin, new { from = "runner-1", to = "gateway-1" });
        Assert.Equal([RunnerRule, GatewayRule], again!["rules"]!.AsArray().Select(x => (string)x!));
    }

    [Fact]
    public async Task Forgetting_a_runner_removes_its_groups_links_and_the_gateway_group_warns()
    {
        var (status, _) = await Call(ConsoleRole.Admin, HttpMethod.Delete, "/api/instances/runner-1");
        Assert.Equal(HttpStatusCode.NoContent, status);
        Assert.DoesNotContain("runner/eu", File.ReadAllText(GatewayFile("gateway-1")));
        Assert.DoesNotContain("runner/eu", PolicyText);
        Assert.Empty(app.Services.GetRequiredService<ConsoleConfigRepository>().Uncommitted());
        var (_, list) = await List();
        var lonely = Assert.Single(list!["unlinked"]!.AsArray());
        Assert.Equal("gateway-1", (string)lonely!["id"]!);
        Assert.Contains("Gateway group edge is linked with no Runner group", (string)lonely["warning"]!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_gateway_group_of_another_zone_is_not_linked_by_default()
    {
        File.WriteAllText(Path.Combine(Volume, TrustPolicy.FileName), $"schema: {TrustPolicy.Schema}\nzones:\n  - name: work\n    groups: [runner/eu, gateway/edge]\n    vault: {{ nodes: [{{ machine: vault-work.example.com }}] }}\n  - name: dmz\n    groups: [gateway/dmz]\n    vault: {{ provider: openbao, nodes: [{{ machine: vault-dmz.example.com }}] }}\n" + PolicyText.Split("rules:", 2)[1].Insert(0, "rules:"));
        var dmz = await StartAsync("dbdatakit-gateway", "gateway-2");
        var registered = await dmz.JoinAsync(app, Every, "DMZ gateway", group: "dmz");
        Assert.Empty(Links.LinkJoined(registered));
        Assert.False(File.Exists(GatewayFile("gateway-2")));
        var (_, list) = await List();
        Assert.Equal("gateway-2", (string)Assert.Single(list!["unlinked"]!.AsArray())!["id"]!);

        // a Gateway group of the Runner group's zone is linked
        var work = await StartAsync("dbdatakit-gateway", "gateway-3");
        File.WriteAllText(Path.Combine(Volume, TrustPolicy.FileName), PolicyText.Replace("groups: [runner/eu, gateway/edge]", "groups: [runner/eu, gateway/edge, gateway/main]", StringComparison.Ordinal));
        Assert.Single(Links.LinkJoined(await work.JoinAsync(app, Every, "Main gateway", group: "main")));
        Assert.Contains("runner/eu", File.ReadAllText(GatewayFile("gateway-3")));
    }

    [Fact]
    public async Task Only_a_runner_and_a_gateway_can_be_linked()
    {
        var before = File.ReadAllText(RunnerFile("runner-1"));
        foreach (var wrong in new[] { new { from = "workspace-1", to = "gateway-1" }, new { from = "runner-1", to = "workspace-1" }, new { from = "gateway-1", to = "runner-1" }, new { from = "runner-1", to = "runner-1" } })
            Assert.Equal(HttpStatusCode.BadRequest, (await Link(ConsoleRole.Admin, wrong)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Link(ConsoleRole.Admin, new { from = "runner-1", to = "nobody" })).Status);
        Assert.Equal(before, File.ReadAllText(RunnerFile("runner-1")));
        Assert.False(File.Exists(Path.Combine(Volume, "servers", "workspace-1", "gateway", "link.yaml")));
    }

    [Fact]
    public async Task A_viewer_reads_the_links_and_cannot_change_them()
    {
        foreach (var path in new[] { "/api/instances/link", "/api/instances/unlink" })
        {
            var (status, _) = await Call(ConsoleRole.Viewer, HttpMethod.Post, path, new { from = "runner-1", to = "gateway-1" });
            Assert.True(status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized, status.ToString());
        }
        Assert.Contains("gateway/edge", File.ReadAllText(RunnerFile("runner-1")));
        Assert.Equal(HttpStatusCode.OK, (await List()).Status);
    }

    [Fact]
    public async Task The_console_reads_only_a_runners_runs_and_quality_as_itself()
    {
        var relay = app.Services.GetRequiredService<ConsoleRelay>();
        var registry = app.Services.GetRequiredService<InstanceRegistry>();
        var onRunner = registry.Find("runner-1")!;
        foreach (var path in new[] { "/api/v1/status", "/api/v1/runs/x/cancel", "/api/v1/quality/release", "/api/v1/packages" })
            Assert.Equal(403, (await relay.ReadAsConsoleAsync(onRunner, path, default)).Status);
        // a Gateway is never read this way, even on a path a Runner has
        Assert.Equal(403, (await relay.ReadAsConsoleAsync(registry.Find("gateway-1")!, "/api/v1/runs", default)).Status);
        Assert.True(ServerProducts.ConsoleReads("/api/v1/runs?limit=5"));
        Assert.True(ServerProducts.ConsoleReads("api/v1/runs/7f3a/logs"));
        Assert.True(ServerProducts.ConsoleReads("/api/v1/quality/history?dataset=x&check=y"));
        Assert.False(ServerProducts.ConsoleReads("/api/v1/runs/7f3a/answer"));
    }
}
