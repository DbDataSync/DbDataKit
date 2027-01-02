using System.Net;
using DbDataKit.Lineage;
using DbDataKit.Serving.Notify;

namespace DbDataKit.Serving.Notify.Tests;

/// <summary>How a server reads the lineage of the Gateway groups it is linked with (fake gateways: the real Gateway's side, over the suite certificates and the policy, is in <c>DbDataGateway.Tests</c>), and what the compatibility check makes of it.</summary>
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

    private const string Model = "dbdatakit://g~test/semantic-model/sales-dw/sales";
    private const string Page = "dbdatakit://g~test/page/sales-dw/overview";

    // the Gateway's lineage with the nodes it serves: a semantic model that reads the price, and a page that reads the model, both in test
    private static HttpResponseMessage Graph()
    {
        var model = new DependencyNode(Model, new PackageNode(new PackageNodeKey("sales-dw", NodeKinds.SemanticModel, "sales"), [new TableRead(Table, ["price"])], [], NodeReports.None));
        var page = new DependencyNode(Page, new PackageNode(new PackageNodeKey("sales-dw", NodeKinds.Page, "overview"), [], [], NodeReports.None, [new EntityModelRead(Model, ["orders.total"])]));
        var document = LineageJson.Write(LineageGraph.Empty);
        document["definitions"] = LineageJson.WriteDefinitions([model, page]);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(document.ToJsonString(), System.Text.Encoding.UTF8, "application/json") };
    }

    private static GatewayLineageClient Client(IGatewayLinks links, Func<GatewayLink, HttpMessageHandler> handler) =>
        new(links, (link, _) => Task.FromResult(handler(link)));

    [Fact]
    public async Task The_nodes_of_each_link_are_read_with_no_token_and_the_check_names_each_reader_and_its_channel()
    {
        var gateway = new Fake(Graph);
        var result = await Client(new Links(Link("edge")), _ => gateway).FetchAsync();

        var call = Assert.Single(gateway.Calls);
        Assert.Equal(("/api/v1/lineage", false), call);   // the server calls as itself, by its suite certificate
        Assert.Empty(result.Unreachable);
        var findings = CompatibilityCheck.Check([new ContractedColumn("drop the column 'price' of 'sales.orders'", Table + "#price", Table).AsChange()], result.Definitions.SelectMany(d => d.Nodes));
        Assert.Equal([(Page, (string?)Model), (Model, null)], findings.Select(f => (f.Reader, f.Via)));
        Assert.All(findings, f => Assert.Equal("test", f.Channel));
        var hold = CompatibilityCheck.Hold("Dropping 'price'", findings, result.Unreachable, [], "--allow-consumer");
        Assert.Contains("the page 'overview' of 'sales-dw'", hold.Warning);
        Assert.Contains("--allow-consumer " + Page, hold.Warning);
    }

    [Fact]
    public async Task No_link_asks_nothing_and_finds_nothing_unreachable()
    {
        var gateway = new Fake(Graph);
        var result = await Client(new Links(), _ => gateway).FetchAsync();
        Assert.Empty(gateway.Calls);
        Assert.Empty(result.Definitions);
        Assert.Empty(result.Unreachable);
    }

    [Fact]
    public async Task A_gateway_that_refuses_or_is_down_is_named_unreachable_and_the_others_are_still_read()
    {
        var refusing = new Fake(() => new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("""{"error":"This call needs the viewer or publisher role."}""") });
        var good = new Fake(Graph);
        var result = await Client(new Links(Link("bad"), Link("good")), p => p.Name == "bad" ? refusing : good).FetchAsync();
        Assert.Equal(["good"], result.Definitions.Select(g => g.Server));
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
