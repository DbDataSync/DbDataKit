using System.Net;
using System.Text.Json.Nodes;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataWorkspace.Tests;

/// <summary>
/// The seeds of a build or store draft: the route runs them in the Workspace server's own process as a deploy runs them, and answers the tables a seed can fill, each seed's rows and its delete
/// guard, or the message of a seed that a deploy would refuse. Nothing is written into the draft and no target is opened. The load into a target is <c>SeedTargetTests</c>
/// (<c>DbDataKit.SampleData.Tests</c>), Build's <c>SeedsOnRunnerConformanceTests</c> and the Store's <c>StoreSeedsDeployTests</c>.
/// </summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceSeedsTests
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

    private static async Task<string> DraftAsync(WorkspaceHarness server, string project, string kind)
    {
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", new JsonObject { ["id"] = project, ["kind"] = kind }.ToJsonString())).Response.StatusCode);
        return (string)(await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/{project}/drafts", """{"name":"draft"}""")).Body!["id"]!;
    }

    private static async Task WriteAsync(WorkspaceHarness server, string project, string id, string path, string content)
    {
        var body = new JsonObject { ["content"] = content.ReplaceLineEndings("\n") + "\n" }.ToJsonString();
        var written = await server.AsAda(HttpMethod.Put, $"/api/v1/workspaces/{project}/drafts/{id}/files/{path}", body);
        Assert.True(written.Response.IsSuccessStatusCode, written.Body?.ToJsonString());
    }

    private static Task<(HttpResponseMessage Response, JsonNode? Body)> Seeds(WorkspaceHarness server, string project, string id, string json = "{}") =>
        server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/{project}/drafts/{id}/projects/{project}/seeds", json);

    private static JsonNode Named(JsonNode body, string list, string table) => body[list]!.AsArray().Single(e => (string)e!["table"]! == table)!;

    [Fact]
    public async Task A_store_drafts_seeds_run_against_the_models_entities_with_their_guards_and_the_draft_is_untouched()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server, "mdm", "store");
        await WriteAsync(server, "mdm", id, "models/mdm.yaml", Model);
        await WriteAsync(server, "mdm", id, "seeds/mdm/territory.yaml", "columns: [code, name]\nrows:\n  - [NA, North America]\n  - [EU, Europe]");
        await WriteAsync(server, "mdm", id, "seeds/delete-guards.yaml", "mdm.territory: {mode: ratio, maxRatio: 0.2}");
        var before = (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/mdm/drafts/{id}/files")).Body!.ToJsonString();

        var answer = await Seeds(server, "mdm", id, """{"limit":1}""");

        Assert.Equal(HttpStatusCode.OK, answer.Response.StatusCode);
        Assert.True((bool)answer.Body!["ok"]!, answer.Body.ToJsonString());
        Assert.Equal("store", (string)answer.Body["kind"]!);
        // every entity can take a seed; the one that has one names its file
        Assert.Equal(["mdm.customer", "mdm.territory"], answer.Body["tables"]!.AsArray().Select(t => (string)t!["table"]!).Order());
        Assert.Equal("seeds/mdm/territory.yaml", (string)Named(answer.Body, "tables", "mdm.territory")["seed"]!);
        Assert.Null(Named(answer.Body, "tables", "mdm.customer")["seed"]);
        Assert.Equal(["id", "name"], Named(answer.Body, "tables", "mdm.customer")["columns"]!.AsArray().Select(c => (string)c!["name"]!));
        var territory = Named(answer.Body, "seeds", "mdm.territory");
        Assert.Equal("seeds/mdm/territory.yaml", (string)territory["file"]!);
        Assert.Equal(2, (long)territory["count"]!);
        Assert.Equal(["code"], territory["key"]!.AsArray().Select(k => (string)k!));
        // the rows in the order a load reads them (by every column), the first `limit` of them
        Assert.Equal("[[\"EU\",\"Europe\"]]", territory["rows"]!.ToJsonString());
        Assert.Equal((true, "ratio", 0.2), ((bool)territory["guard"]!["set"]!, (string)territory["guard"]!["mode"]!, (double)territory["guard"]!["max_ratio"]!));

        Assert.Equal(before, (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/mdm/drafts/{id}/files")).Body!.ToJsonString());
    }

    [Fact]
    public async Task A_seed_a_deploy_would_refuse_is_its_message_and_the_models_other_seeds_are_not_shown_as_loaded()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server, "mdm", "store");
        await WriteAsync(server, "mdm", id, "models/mdm.yaml", Model);
        await WriteAsync(server, "mdm", id, "seeds/mdm/territory.yaml", "columns: [code, name]\nrows:\n  - [EU, Europe]\n  - [EU, Again]");
        await WriteAsync(server, "mdm", id, "seeds/crm/region.sql", "SELECT 1 AS id");

        var answer = await Seeds(server, "mdm", id);

        Assert.False((bool)answer.Body!["ok"]!);
        var errors = answer.Body["errors"]!.AsArray().Select(e => (string)e!).ToList();
        Assert.Contains(errors, e => e.StartsWith("seeds/mdm/territory.yaml, lines 3 and 4", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("seeds/crm/region.sql", StringComparison.Ordinal) && e.Contains("no model `crm`", StringComparison.Ordinal));
        Assert.Empty(answer.Body["seeds"]!.AsArray());
        Assert.Equal("seeds/mdm/territory.yaml", (string)Named(answer.Body, "tables", "mdm.territory")["seed"]!);
    }

    [Fact]
    public async Task A_build_drafts_seed_fills_a_mapped_model_and_names_the_connections_it_is_loaded_on()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server, "shop", "build");
        await WriteAsync(server, "shop", id, "seeds/raw/customers.yaml", "columns: [id, first_name, last_name, email]\nrows:\n  - [1, Ann, Lee, ~]\n  - [2, Bo, Ng, bo@example.com]");

        var answer = await Seeds(server, "shop", id);

        Assert.True((bool)answer.Body!["ok"]!, answer.Body.ToJsonString());
        Assert.Equal("build", (string)answer.Body["kind"]!);
        var customers = Named(answer.Body, "seeds", "raw.customers");
        Assert.Equal(2, (long)customers["count"]!);
        Assert.Equal([EngineNames.SqlServer], customers["connections"]!.AsArray().Select(c => (string)c!));
        Assert.Equal((false, "ratio", 0.5), ((bool)customers["guard"]!["set"]!, (string)customers["guard"]!["mode"]!, (double)customers["guard"]!["max_ratio"]!));
        Assert.Equal("[[\"1\",\"Ann\",\"Lee\",null],[\"2\",\"Bo\",\"Ng\",\"bo@example.com\"]]", customers["rows"]!.ToJsonString());
        Assert.Equal("seeds/raw/customers.yaml", (string)Named(answer.Body, "tables", "raw.customers")["seed"]!);
    }

    [Fact]
    public async Task Seeds_are_for_a_build_or_store_project_and_a_limit_out_of_range_is_refused()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var app = await DraftAsync(server, "site", "app");
        var refused = await Seeds(server, "site", app);
        Assert.Equal(HttpStatusCode.Conflict, refused.Response.StatusCode);
        Assert.Equal("Seeds are for a build or store project.", (string)refused.Body!["error"]!);

        var id = await DraftAsync(server, "mdm", "store");
        Assert.Equal(HttpStatusCode.BadRequest, (await Seeds(server, "mdm", id, """{"limit":0}""")).Response.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Seeds(server, "mdm", id, """{"limit":501}""")).Response.StatusCode);
    }
}
