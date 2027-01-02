using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Server;
using DbDataKit.Lineage;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>The suite's lineage in the console (plan 18, G09): two runners each send their graph (one replicates a table, the other derives a model from it), and the table one writes and the other reads is one node.</summary>
public sealed class ConsoleLineageTests : IAsyncLifetime
{
    private const string Crm = "sqlserver://sql01/crm.dbo.customers";
    private const string Warehouse = "postgres://pg01/dwh.public.customers";
    private const string Model = "postgres://pg01/dwh.marts.dim_customer";

    private static readonly DependencyNode Copy = new("dbdatakit://main~prod/sync-mapping/erp-copy/crm-to-dwh/customers", new PackageNode(new PackageNodeKey("erp-copy", NodeKinds.SyncMapping, "crm-to-dwh/customers"),
        [new TableRead(Crm, ["id"])], [new TableWrite(Warehouse, [new WrittenColumn("id", "bigint")], ["id"])], new NodeReports("crm-to-dwh")));

    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-lineage-" + Guid.NewGuid().ToString("N")[..8]);
    private int syncCalls;
    private bool syncFails;
    private WebApplication app = null!;
    private HttpClient http = null!;
    private PairableServer sync = null!;
    private PairableServer build = null!;
    private PairableServer gateway = null!;

    private static LineageGraph SyncGraph() => new(
        [new LineageNode(Crm, NodeKind.Dataset, "dbo.customers", UnknownUpstream: true), new LineageNode(Warehouse, NodeKind.Dataset, "public.customers")],
        [new LineageEdge(Crm, Warehouse, EdgeKind.Replicates, Granularity.Table, Confidence.Declared, "crm-to-dwh/customers")]);

    private static LineageGraph BuildGraph() => new(
        [new LineageNode(Warehouse, NodeKind.Dataset, "public.customers", UnknownUpstream: true), new LineageNode(Model, NodeKind.Dataset, "marts.dim_customer")],
        [new LineageEdge(Warehouse, Model, EdgeKind.Derives, Granularity.Table, Confidence.Derived)]);

    public async ValueTask InitializeAsync()
    {
        sync = await PairableServer.StartAsync(product: "dbdatakit-runner", instanceId: "sync-1", map: server =>
        {
            server.MapGet("/api/v1/lineage", () =>
            {
                Interlocked.Increment(ref syncCalls);
                if (syncFails) return Results.Json(new { error = "the configuration cannot be read" }, statusCode: 500);
                var document = LineageJson.Write(SyncGraph());
                document["problems"] = new JsonArray("Replication 'old' is left out: its configuration could not be read (ConfigFileException).");
                // the newest run of the replication's edge (plan 18, G10b); one of an edge the graph does not have is dropped by the join
                document["runs"] = LineageJson.WriteRuns(
                [
                    new EdgeRun(Crm, Warehouse, EdgeKind.Replicates, new DateTimeOffset(2026, 11, 10, 8, 0, 0, TimeSpan.Zero), RunOutcome.Failed, 12),
                    new EdgeRun(Crm, Model, EdgeKind.Replicates, new DateTimeOffset(2026, 11, 10, 8, 0, 0, TimeSpan.Zero), RunOutcome.Succeeded),
                ]);
                document["definitions"] = LineageJson.WriteDefinitions([Copy]);
                return Results.Json(document);
            });
        });
        build = await PairableServer.StartAsync(product: "dbdatakit-runner", instanceId: "build-1", map: server =>
            server.MapGet("/api/v1/lineage", () => { var document = LineageJson.Write(BuildGraph()); document["problems"] = new JsonArray(); return Results.Json(document); }));
        gateway = await PairableServer.StartAsync(product: "dbdatakit-gateway", instanceId: "gateway-1", map: server =>
            server.MapGet("/api/v1/lineage", () => Results.Json(LineageJson.Write(LineageGraph.Empty))));
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
        await app.StartAsync();
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
        var instances = app.Services.GetRequiredService<ConsoleInstances>();
        await sync.JoinAsync(app, ServerRole.Viewer, "Runner sync");
        await build.JoinAsync(app, ServerRole.Viewer, "Runner build");
        await gateway.JoinAsync(app, ServerRole.Viewer, "Gateway one");
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        foreach (var s in new[] { sync, build, gateway }) await s.DisposeAsync();
        TestFolders.Delete(directory);
    }

    private async Task<(HttpStatusCode Status, JsonNode Body)> Get(string path, ConsoleRole role = ConsoleRole.Viewer)
    {
        var session = TestPeople.Session(app.Services, "Ana-" + Guid.NewGuid().ToString("N")[..6], role);
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        var response = await http.SendAsync(request);
        return (response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync())!);
    }

    [Fact]
    public async Task A_table_one_server_writes_and_another_reads_is_one_node_and_the_flow_runs_through_it()
    {
        var (status, body) = await Get("/api/lineage");

        Assert.Equal(HttpStatusCode.OK, status);
        var graph = LineageJson.Read(body);
        Assert.Equal(3, graph.Nodes.Count);                                                  // the warehouse table is one node
        Assert.False(graph.Node(Warehouse)!.UnknownUpstream);                                // the build runner did not know its upstream; the sync runner does
        Assert.Equal(2, graph.Edges.Count);
        var servers = body["servers"]!.AsArray();
        Assert.Equal(["Gateway one", "Runner build", "Runner sync"], servers.Select(s => (string)s!["server"]!));   // the Gateway has none to add here, and is asked
        Assert.Contains(servers[2]!["problems"]!.AsArray(), p => ((string)p!).Contains("Replication 'old' is left out"));
    }

    [Fact]
    public async Task The_nodes_a_server_sends_come_with_the_graph_with_what_each_reads_and_writes()
    {
        var (_, body) = await Get("/api/lineage");

        var node = Assert.Single(LineageJson.ReadDefinitions(body));
        Assert.Equal((Copy.Id, Crm, Warehouse), (node.Id, Assert.Single(node.Node.Reads).Table, Assert.Single(node.Node.Writes).Table));
        Assert.Equal("bigint", Assert.Single(node.Node.Writes[0].Columns).Type);
    }

    [Fact]
    public async Task The_newest_run_of_each_edge_comes_with_the_graph_and_a_run_of_an_edge_it_does_not_have_is_left_out()
    {
        var (_, body) = await Get("/api/lineage");

        var run = Assert.Single(LineageJson.ReadRuns(body));
        Assert.Equal((Crm, Warehouse, EdgeKind.Replicates, RunOutcome.Failed, 12L), (run.From, run.To, run.Kind, run.Outcome, run.Rows));
        Assert.Equal(new DateTimeOffset(2026, 11, 10, 8, 0, 0, TimeSpan.Zero), run.At);
    }

    [Fact]
    public async Task The_impact_of_a_source_table_reaches_the_model_across_both_servers_and_the_provenance_of_the_model_reaches_the_source()
    {
        var (_, impact) = await Get($"/api/lineage?node={Uri.EscapeDataString(Crm)}&direction=downstream");
        var (_, provenance) = await Get($"/api/lineage?node={Uri.EscapeDataString(Model)}&direction=upstream");

        Assert.Equal([Warehouse, Model], impact["reached"]!.AsArray().Select(r => (string)r!["id"]!));
        Assert.Contains(Crm, provenance["reached"]!.AsArray().Select(r => (string)r!["id"]!));
        Assert.Equal((HttpStatusCode.NotFound, true), ((await Get("/api/lineage?node=nowhere")).Status, true));
    }

    [Fact]
    public async Task A_server_that_fails_is_named_and_left_out_and_the_others_still_show_and_an_answer_is_kept_until_a_refresh_is_asked_for()
    {
        await Get("/api/lineage");
        await Get("/api/lineage");
        Assert.Equal(1, syncCalls);                                                          // the second answer came from what was kept

        syncFails = true;
        await Get("/api/lineage?refresh=true");
        Assert.Equal(2, syncCalls);
        var (_, body) = await Get("/api/lineage");
        var failed = body["servers"]!.AsArray().Single(s => (string)s!["server"]! == "Runner sync");
        Assert.Contains("the configuration cannot be read", (string)failed!["error"]!);
        Assert.Equal(2, LineageJson.Read(body).Nodes.Count);                                 // the build runner's graph alone
    }
}
