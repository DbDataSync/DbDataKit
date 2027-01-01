using System.Net;
using System.Text.Json.Nodes;

namespace DbDataWorkspace.Tests;

/// <summary>
/// A Sync draft's libraries, drivers and lineage, done in the server's process by Sync's own code: a library and a driver are installed into the draft
/// with no Sync program on the machine, and the lineage is read from the draft's configuration. The installs restore packages from nuget.org.
/// </summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceSyncRepositoryTests
{
    private const string Project = "/api/v1/workspaces/orders-set/drafts/";

    private static async Task<string> DraftAsync(WorkspaceHarness server)
    {
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"orders-set","kind":"sync"}""")).Response.StatusCode);
        return (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/orders-set/drafts", """{"name":"draft"}""")).Body!["id"]!;
    }

    private static async Task<JsonNode> OkAsync(WorkspaceHarness server, HttpMethod method, string path, string? json = null)
    {
        var (response, body) = await server.AsAda(method, path, json);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((bool)body!["ok"]!, body.ToJsonString());
        return body["data"]!;
    }

    [Fact]
    public async Task A_library_and_a_driver_are_installed_listed_and_removed_in_the_draft()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);

        Assert.Empty((JsonArray)(await OkAsync(server, HttpMethod.Get, Project + id + "/projects/orders-set/sync/libraries"))["libraries"]!);

        var installed = await OkAsync(server, HttpMethod.Post, Project + id + "/projects/orders-set/sync/libraries/install", """{"packages":["mysql-connector"],"version":"2.4.0"}""");
        Assert.Equal("MySqlConnector", (string)installed["library"]!);
        Assert.Equal("MySqlConnector.MySqlConnectorFactory, MySqlConnector", (string)installed["factory_type"]!);

        var libraries = (JsonArray)(await OkAsync(server, HttpMethod.Get, Project + id + "/projects/orders-set/sync/libraries"))["libraries"]!;
        var library = Assert.Single(libraries)!;
        Assert.Equal("MySqlConnector", (string)library["id"]!);
        Assert.True((bool)library["restored"]!);
        Assert.Contains("#r \"nuget: MySqlConnector, 2.4.0\"", (string)(await server.AsAda(HttpMethod.Get, Project + id + "/projects/orders-set/files/libraries/MySqlConnector/library.csx")).Body!["content"]!);

        // the ready-made driver names the same library, which is reused rather than restored again
        var driver = await OkAsync(server, HttpMethod.Post, Project + id + "/projects/orders-set/sync/drivers/install", """{"id":"orders-mysql","template":"mysql.generic","version":"2.4.0"}""");
        Assert.Equal("drivers/orders-mysql/driver.yaml", (string)driver["file"]!);
        Assert.True((bool)driver["library_reused"]!);
        var drivers = await OkAsync(server, HttpMethod.Get, Project + id + "/projects/orders-set/sync/drivers");
        var listed = Assert.Single((JsonArray)drivers["drivers"]!)!;
        Assert.Equal(("orders-mysql", "descriptor", "MySqlConnector"), ((string)listed["id"]!, (string)listed["kind"]!, (string)listed["library"]!));
        Assert.Contains(((JsonArray)drivers["templates"]!), t => (string)t!["id"]! == "mysql.generic");

        await OkAsync(server, HttpMethod.Post, Project + id + "/projects/orders-set/sync/drivers/uninstall", """{"id":"orders-mysql"}""");
        Assert.Empty((JsonArray)(await OkAsync(server, HttpMethod.Get, Project + id + "/projects/orders-set/sync/drivers"))["drivers"]!);
        await OkAsync(server, HttpMethod.Post, Project + id + "/projects/orders-set/sync/libraries/uninstall", """{"id":"MySqlConnector"}""");
        Assert.Empty((JsonArray)(await OkAsync(server, HttpMethod.Get, Project + id + "/projects/orders-set/sync/libraries"))["libraries"]!);
    }

    [Theory]
    [InlineData("/sync/libraries/uninstall", """{"id":".."}""")]
    [InlineData("/sync/libraries/uninstall", """{"id":"../config"}""")]
    [InlineData("/sync/drivers/uninstall", """{"id":"a/../../config"}""")]
    [InlineData("/sync/drivers/install", """{"id":"..","library":"x","version":"1.0.0"}""")]
    public async Task An_id_that_could_leave_its_folder_is_refused_and_nothing_is_removed(string path, string body)
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);

        var (response, answer) = await server.AsAda(HttpMethod.Post, Project + id + "/projects/orders-set" + path, body);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False((bool)answer!["ok"]!);
        Assert.Equal(HttpStatusCode.OK, (await server.AsAda(HttpMethod.Get, Project + id + "/projects/orders-set/files/config/replications/orders/task.yaml")).Response.StatusCode);
    }

    [Fact]
    public async Task A_library_install_names_its_version()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);

        Assert.Equal(HttpStatusCode.BadRequest, (await server.AsAda(HttpMethod.Post, Project + id + "/projects/orders-set/sync/libraries/install", """{"packages":["mysql-connector"]}""")).Response.StatusCode);
    }

    [Fact]
    public async Task The_lineage_of_the_draft_is_its_graph_and_a_node_s_impact()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);

        var graph = await OkAsync(server, HttpMethod.Post, Project + id + "/projects/orders-set/sync/lineage", """{"verb":"graph"}""");
        var nodes = (JsonArray)graph["nodes"]!;
        Assert.NotEmpty(nodes);
        Assert.False(string.IsNullOrEmpty((string?)graph["fingerprint"]));

        var start = (string)nodes.First(n => (string)n!["kind"]! == "dataset")!["id"]!;
        var impact = await OkAsync(server, HttpMethod.Post, Project + id + "/projects/orders-set/sync/lineage", new JsonObject { ["verb"] = "impact", ["node"] = start }.ToJsonString());
        Assert.Equal(start, (string)impact["start"]!);

        var (response, unknown) = await server.AsAda(HttpMethod.Post, Project + id + "/projects/orders-set/sync/lineage", """{"verb":"provenance","node":"no-such-node"}""");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.False((bool)unknown!["ok"]!);
        Assert.Contains("no node 'no-such-node'", (string)unknown["diagnostics"]![0]!["message"]!);
    }

    /// <summary>The server's outbound list does not hold nuget.org: a library install is refused at the restore by the server's gate, before anything connects, and nothing is installed.</summary>
    [Fact]
    public async Task A_library_install_from_a_source_not_on_the_outbound_list_is_refused_and_installs_nothing()
    {
        await using var server = await WorkspaceHarness.StartAsync(outbound: ["ssh://github.com"]);
        var id = await DraftAsync(server);
        var (response, body) = await server.AsAda(HttpMethod.Post, Project + id + "/projects/orders-set/sync/libraries/install", """{"packages":["mysql-connector"],"version":"2.4.0"}""");
        Assert.False(response.IsSuccessStatusCode && (bool)body!["ok"]!, body?.ToJsonString());
        Assert.Contains(DbDataKit.Outbound.OutboundReasons.NuGetRestoreOperation, body!.ToJsonString());
        Assert.Empty((JsonArray)(await OkAsync(server, HttpMethod.Get, Project + id + "/projects/orders-set/sync/libraries"))["libraries"]!);
        Assert.Contains(server.Audit(), e => e.Command == DbDataWorkspace.Server.WorkspaceOutbound.AuditCommand && e.Outcome == "refused: " + DbDataKit.Outbound.OutboundReasons.NuGetRestoreOperation);
    }
}
