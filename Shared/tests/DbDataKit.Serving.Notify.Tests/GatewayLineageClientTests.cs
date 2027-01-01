using System.Net;
using DbDataKit.Lineage;
using DbDataKit.Serving.Notify;

namespace DbDataKit.Serving.Notify.Tests;

/// <summary>How a server reads the lineage of the Gateway groups it is linked with (fake gateways: the real Gateway's side, over the suite certificates and the policy, is in <c>DbDataGateway.Tests</c>), and what the contract guard makes of it.</summary>
public sealed class GatewayLineageClientTests
{
    private const string Table = "sqlserver://dw/sales.orders";

    private sealed class Links(params GatewayLink[] all) : IGatewayLinks
    {
        public IReadOnlyList<GatewayLink> All() => all;
    }

    private sealed class Unreadable : IGatewayLinks
    {
        public IReadOnlyList<GatewayLink> All() => throw new InvalidDataException("runner.yaml: `gateways` is not a list");
    }

    private sealed class Fake(Func<HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(string Path, bool Token)> Calls { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Add((request.RequestUri!.AbsolutePath, request.Headers.Contains(DbDataKit.Web.Trust.ManagementAuthentication.TokenHeader)));
            return Task.FromResult(answer());
        }
    }

    private static GatewayLink Link(string name) => new(name, new Uri("https://127.0.0.1:1"), name);

    private static HttpResponseMessage Graph()
    {
        var consumer = new LineageNode("dbdatakit://g~test/dashboard/sales", NodeKind.Consumer, "sales", false, new Dictionary<string, string> { ["consumer"] = "dashboard", ["channel"] = "test" });
        var graph = new LineageGraph([new(Table, NodeKind.Dataset, "sales.orders"), new(Table + "#price", NodeKind.Column, "price"), new("dbdatakit://g/semantic/sales", NodeKind.Serving, "sales"), consumer],
            [new(Table + "#price", "dbdatakit://g/semantic/sales", EdgeKind.Binds, Granularity.Column, Confidence.Derived), new("dbdatakit://g/semantic/sales", consumer.Id, EdgeKind.Reads, Granularity.Table, Confidence.Declared)]);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(LineageJson.Write(graph).ToJsonString(), System.Text.Encoding.UTF8, "application/json") };
    }

    private static GatewayLineageClient Client(IGatewayLinks links, Func<GatewayLink, HttpMessageHandler> handler) =>
        new(links, (link, _) => Task.FromResult(handler(link)));

    [Fact]
    public async Task The_graph_of_each_link_is_read_with_no_token_and_the_guard_names_the_channel()
    {
        var gateway = new Fake(Graph);
        var result = await Client(new Links(Link("edge")), _ => gateway).FetchAsync();

        var call = Assert.Single(gateway.Calls);
        Assert.Equal(("/api/v1/lineage", false), call);   // the server calls as itself, by its suite certificate
        Assert.Empty(result.Unreachable);
        var verdict = ContractGuard.Check([new ContractedColumn("drop the column 'price' of 'sales.orders'", Table + "#price", Table)], result.Graphs, result.Unreachable, []);
        Assert.Contains("the dashboard 'sales' published in channel 'test'", Assert.Single(verdict.Refusals));
    }

    [Fact]
    public async Task No_link_asks_nothing_and_finds_nothing_unreachable()
    {
        var gateway = new Fake(Graph);
        var result = await Client(new Links(), _ => gateway).FetchAsync();
        Assert.Empty(gateway.Calls);
        Assert.Empty(result.Graphs);
        Assert.Empty(result.Unreachable);
    }

    [Fact]
    public async Task A_gateway_that_refuses_or_is_down_is_named_unreachable_and_the_others_are_still_read()
    {
        var refusing = new Fake(() => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("""{"error":"This call needs the viewer or publisher role."}""") });
        var good = new Fake(Graph);
        var result = await Client(new Links(Link("bad"), Link("good")), p => p.Name == "bad" ? refusing : good).FetchAsync();
        Assert.Equal(["good"], result.Graphs.Select(g => g.Server));
        var (server, why) = Assert.Single(result.Unreachable);
        Assert.Equal("bad", server);
        Assert.Contains("403", why);
        Assert.Contains("viewer or publisher role", why);
    }

    [Fact]
    public async Task A_list_of_links_that_cannot_be_read_is_an_unreachable_source_not_a_silent_pass()
    {
        var result = await Client(new Unreadable(), _ => new Fake(Graph)).FetchAsync();
        var (server, why) = Assert.Single(result.Unreachable);
        Assert.Equal("gateways", server);
        Assert.Contains("is not a list", why);
    }
}
