using System.Text.Json.Nodes;
using DbDataKit.Connections;
using DbDataKit.DataModel;
using DbDataKit.DataModel.Runner;
using DbDataKit.Dialect;
using DbDataKit.Lineage;
using DbDataKit.Server;
using DbDataKit.State;
using DbDataKit.Store;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>A model published to a Runner (as its package) and to a Gateway is one node in the console's graph, fed by the package's tables and by what the Gateway read.</summary>
public sealed class ConsoleServedModelLineageTests : IAsyncLifetime
{
    private const string Model = """
        schemaVersion: 2
        name: territories
        storage: {connection: mdm}
        entities:
          territory:
            key: [code]
            attributes:
              code: {type: VARCHAR(10), required: true}
        """;

    private const string OnRunner = "dbdatakit://runner-1~prod/entity-model/model-territories/territories";
    private const string OnGateway = "dbdatakit://gateway-1~prod/entity-model/model-territories/territories";
    private const string Source = "dbdatakit://gateway-1/data-source/mdm";

    private static readonly ConnectionDefinition Bound = new() { Name = "mdm", Engine = EngineNames.SqlServer, Address = new AddressSpec { Host = "sql01", Database = "Mdm" } };
    private static readonly ConnectionDefinition Reporting = new() { Name = "mdm", Engine = EngineNames.SqlServer, Address = new AddressSpec { Host = "sql02", Database = "Mdm" } };

    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-served-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication app = null!;
    private HttpClient http = null!;
    private PairableServer runner = null!;
    private PairableServer gateway = null!;

    private static DataModel.DataModel Load() => DataModelLoader.Load(Model, "territories.yaml").Model!;

    // what the Runner serves for the package: its design lineage with the slot bound to a connection, in the channel's deployment
    private static LineageGraph RunnerGraph()
    {
        var problems = new List<string>();
        var package = ModelDeployPackage.Build(Model, problems)!;
        return PackageLineage.Resolve(PackageLineage.Read(package.Lineage, PackageLineage.Path), _ => Bound, problems, LineageIdentity.ImplicitDeployment("runner-1", ReleaseChannelNames.Production));
    }

    // what the Gateway serves: the model's tables on its own data source (another server here, so both sides' tables are seen), and a table statements read
    private static LineageGraph GatewayGraph()
    {
        var served = EntityModelLineage.Design(Load(), Reporting, LineageIdentity.ImplicitDeployment("gateway-1", ReleaseChannelNames.Production), "mdm");
        var table = LineageIdentity.Dataset(Reporting, "territories", "territory").ToString();
        return new LineageGraph([.. served.Nodes, new LineageNode(Source, NodeKind.Serving, "mdm")], [.. served.Edges, new LineageEdge(table, Source, EdgeKind.Serves, Granularity.Table, Confidence.Observed)]);
    }

    public async ValueTask InitializeAsync()
    {
        runner = await PairableServer.StartAsync(product: ServerProducts.Runner, instanceId: "runner-1", map: server => server.MapGet("/api/v1/lineage", () => Results.Json(LineageJson.Write(RunnerGraph()))));
        gateway = await PairableServer.StartAsync(product: ServerProducts.Gateway, instanceId: "gateway-1", map: server => server.MapGet("/api/v1/lineage", () => Results.Json(LineageJson.Write(GatewayGraph()))));
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
        await app.StartAsync();
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
        await runner.JoinAsync(app, ServerRole.Viewer, "Runner one");
        await gateway.JoinAsync(app, ServerRole.Viewer, "Gateway one");
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        await runner.DisposeAsync();
        await gateway.DisposeAsync();
        TestFolders.Delete(directory);
    }

    [Fact]
    public async Task A_model_a_runner_runs_and_a_gateway_serves_is_one_node_with_both_sides_tables()
    {
        var session = TestPeople.Session(app.Services, "Ana", ConsoleRole.Viewer);
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/lineage");
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        var response = await http.SendAsync(request);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var graph = LineageJson.Read(JsonNode.Parse(await response.Content.ReadAsStringAsync())!);

        var node = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Serving && n.PropertyMap.GetValueOrDefault("entity_model") == "territories");
        Assert.Equal(OnRunner, node.Id);
        Assert.Null(graph.Node(OnGateway));
        var packaged = LineageIdentity.Dataset(Bound, "territories", "territory").ToString();
        var read = LineageIdentity.Dataset(Reporting, "territories", "territory").ToString();
        Assert.Equal([packaged, read], graph.Upstream(node.Id).Select(e => e.From).Order(StringComparer.Ordinal));
        Assert.All(graph.Upstream(node.Id), e => Assert.Equal(OnRunner, e.Node));
        Assert.Contains(graph.Downstream(read), e => e.To == Source);
    }
}
