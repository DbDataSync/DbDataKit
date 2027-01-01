using System.Net;
using System.Text.Json.Nodes;

namespace DbDataWorkspace.Tests;

/// <summary>
/// The sample rows of a store draft per entity: the route runs the draft's samples in the Workspace server's own process with the seed, scale and limit asked for, and answers each entity's rows, or the
/// message of a file that does not load. What the runs make of a folder of models in detail is <c>DbDataKit.SampleData.Tests</c>' <c>ModelSamplesTests</c>.
/// </summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceStoreSampleTests
{
    private const string Model = """
        schemaVersion: 2
        name: mdm
        storage: {connection: mdm}
        approval: {changes: none}
        entities:
          territory:
            key: [code]
            attributes:
              code: {type: VARCHAR(10), required: true}
              name: {type: VARCHAR(100), required: true}
          customer:
            key: [id]
            attributes:
              id: {type: INT, required: true}
              name: {type: VARCHAR(100)}
        """;

    private static async Task<string> DraftAsync(WorkspaceHarness server, string project = """{"id":"mdm","kind":"store"}""")
    {
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", project)).Response.StatusCode);
        return (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/mdm/drafts", """{"name":"draft"}""")).Body!["id"]!;
    }

    private static async Task WriteAsync(WorkspaceHarness server, string id, string path, string content)
    {
        var body = new JsonObject { ["content"] = content.ReplaceLineEndings("\n") + "\n" }.ToJsonString();
        var written = await server.AsAda(HttpMethod.Put, $"/api/v1/workspaces/mdm/drafts/{id}/files/{path}", body);
        Assert.True(written.Response.IsSuccessStatusCode, written.Body?.ToJsonString());
    }

    private static Task<(HttpResponseMessage Response, JsonNode? Body)> Sample(WorkspaceHarness server, string id, string json) =>
        server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/mdm/drafts/{id}/projects/mdm/store-sample", json);

    private static JsonNode Entity(JsonNode body, string table) => body["entities"]!.AsArray().Single(e => (string)e!["table"]! == table)!;

    [Fact]
    public async Task Each_entity_is_sampled_from_its_table_file_or_generated_and_one_seed_gives_the_same_rows()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        await WriteAsync(server, id, "models/mdm.yaml", Model);
        await WriteAsync(server, id, "samples/mdm/territory.yaml", "columns: [code, name]\nrows:\n  - [EU, Europe]\n  - [NA, North America]");

        var first = await Sample(server, id, """{"seed":7,"scale":20}""");
        var again = await Sample(server, id, """{"seed":7,"scale":20}""");
        var other = await Sample(server, id, """{"seed":8,"scale":20}""");

        Assert.Equal(HttpStatusCode.OK, first.Response.StatusCode);
        Assert.True((bool)first.Body!["ok"]!, first.Body.ToJsonString());
        Assert.Equal(7, (int)first.Body["seed"]!);
        Assert.Equal(20, (int)first.Body["scale"]!);
        var territory = Entity(first.Body, "mdm.territory");
        Assert.Equal("samples/mdm/territory.yaml", (string)territory["file"]!);
        Assert.Equal(2, (long)territory["count"]!);
        Assert.Equal(["EU", "NA"], territory["rows"]!.AsArray().Select(r => (string)r![0]!));
        var customer = Entity(first.Body, "mdm.customer");
        Assert.Null(customer["file"]);
        Assert.Equal(20, (long)customer["count"]!);
        Assert.Equal(["id", "name"], customer["columns"]!.AsArray().Select(c => (string)c!["name"]!));
        Assert.Equal(customer["rows"]!.ToJsonString(), Entity(again.Body!, "mdm.customer")["rows"]!.ToJsonString());
        Assert.NotEqual(customer["rows"]!.ToJsonString(), Entity(other.Body!, "mdm.customer")["rows"]!.ToJsonString());
    }

    [Fact]
    public async Task A_table_file_that_does_not_load_is_its_message_and_no_rows()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        await WriteAsync(server, id, "models/mdm.yaml", Model);
        await WriteAsync(server, id, "samples/mdm/territory.yaml", "columns: [code, name]\nrows:\n  - [EU]");

        var sampled = await Sample(server, id, "{}");

        Assert.Equal(HttpStatusCode.OK, sampled.Response.StatusCode);
        Assert.False((bool)sampled.Body!["ok"]!);
        Assert.Contains("samples/mdm/territory.yaml", (string)sampled.Body["error"]!);
        Assert.Empty(sampled.Body["entities"]!.AsArray());
    }

    [Fact]
    public async Task A_scale_out_of_range_is_refused()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);

        Assert.Equal(HttpStatusCode.BadRequest, (await Sample(server, id, """{"scale":0}""")).Response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Sample(server, id, """{"limit":501}""")).Response.StatusCode);
    }

    [Fact]
    public async Task Sample_rows_per_entity_are_for_a_store_project()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server, project: """{"id":"mdm"}""");   // an app project

        var refused = await Sample(server, id, "{}");

        Assert.Equal(HttpStatusCode.Conflict, refused.Response.StatusCode);
        Assert.Equal("Sample rows per entity are for a store project.", (string)refused.Body!["error"]!);
    }
}
