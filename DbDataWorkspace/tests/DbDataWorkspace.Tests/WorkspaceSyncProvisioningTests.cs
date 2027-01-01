using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Authoring.Server;
using DbDataKit.State;
using DbDataKit.Web.Trust;

namespace DbDataWorkspace.Tests;

/// <summary>
/// The provisioning plan of a Sync draft from its catalog cache (plan 33 SC22j), made in the server's process by Sync's own planners with the unsaved edits a question carries, offline, read only.
/// </summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceSyncProvisioningTests
{
    private static async Task<string> DraftAsync(WorkspaceHarness server)
    {
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"orders-set","kind":"sync"}""")).Response.StatusCode);
        return (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/orders-set/drafts", """{"name":"draft"}""")).Body!["id"]!;
    }

    private static Task<(HttpResponseMessage Response, JsonNode? Body)> Put(WorkspaceHarness server, string id, string path, string text) =>
        server.AsAda(HttpMethod.Put, $"/api/v1/workspaces/orders-set/drafts/{id}/files/{path}", new JsonObject { ["content"] = text }.ToJsonString());

    private static Task<(HttpResponseMessage Response, JsonNode? Body)> Plan(WorkspaceHarness server, string id, string json) =>
        server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders-set/drafts/{id}/projects/orders-set/provisioning-plan", json);

    private const string Cache = "schema: catalog-cache/2\ngenerated_at: 2026-11-12T10:00:00Z\nconnections:\n  target-db:\n    engine: postgres\n    read: {server: prod-gateway, product: gateway, at: 2026-11-12T10:00:00Z}\n    databases: []\n    tables:\n      - schema: public\n        name: other\n        kind: table\n        columns:\n          - {name: x, type: integer, nullable: false}\n";

    [Fact]
    public async Task A_draft_with_no_cache_is_answered_with_a_finding_that_says_so()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);

        var planned = await Plan(server, id, """{"replication":"orders"}""");
        Assert.Equal(HttpStatusCode.OK, planned.Response.StatusCode);
        Assert.False((bool)planned.Body!["ok"]!);
        Assert.Contains("catalog-cache.yaml is not in", (string)planned.Body["diagnostics"]![0]!["message"]!);
        Assert.DoesNotContain("ddw-sync-", planned.Body.ToJsonString());
    }

    [Fact]
    public async Task The_plan_reads_the_unsaved_edits_the_question_carries_and_the_draft_keeps_its_files()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);

        var body = new JsonObject { ["replication"] = "orders", ["unsaved"] = new JsonObject { ["catalog-cache.yaml"] = Cache } }.ToJsonString();
        var planned = await Plan(server, id, body);
        Assert.Equal(HttpStatusCode.OK, planned.Response.StatusCode);
        Assert.True((bool)planned.Body!["ok"]!, planned.Body.ToJsonString());
        Assert.Equal(HttpStatusCode.NotFound, (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders-set/drafts/{id}/files/catalog-cache.yaml")).Response.StatusCode);
    }

    [Theory]
    [InlineData("""{"replication":"orders","unsaved":{"../outside.yaml":"x"}}""")]
    [InlineData("""{"replication":"orders","unsaved":{"scripts/a.cs":"x"}}""")]
    [InlineData("""{"replication":"orders","unsaved":["catalog-cache.yaml"]}""")]
    [InlineData("""{"replication":"orders","unsaved":{"catalog-cache.yaml":1}}""")]
    public async Task Unsaved_edits_are_only_of_the_files_the_plan_reads(string body)
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);

        Assert.Equal(HttpStatusCode.BadRequest, (await Plan(server, id, body)).Response.StatusCode);
    }

    [Theory]
    [InlineData("""{"replication":"../x"}""")]
    [InlineData("""{"replication":"-x"}""")]
    [InlineData("""{}""")]
    public async Task The_replication_name_is_checked_before_anything_runs(string body)
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);

        Assert.Equal(HttpStatusCode.BadRequest, (await Plan(server, id, body)).Response.StatusCode);
    }

    [Fact]
    public async Task A_viewer_may_ask_for_the_plan_because_it_reads_and_runs_nothing_of_the_drafts()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        Assert.True((await Put(server, id, "catalog-cache.yaml", Cache)).Response.IsSuccessStatusCode);

        var viewer = await server.Send("vic", ServerRole.Viewer, HttpMethod.Post, $"/api/v1/workspaces/orders-set/drafts/{id}/projects/orders-set/provisioning-plan", """{"replication":"orders"}""");
        Assert.Equal(HttpStatusCode.OK, viewer.Response.StatusCode);
    }

    [Fact]
    public async Task A_create_is_planned_for_a_table_the_cache_does_not_have_and_what_cannot_be_known_of_the_source_is_said()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        var path = "config/replications/orders/table-mappings/orders.yaml";
        var mapping = (string)(await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders-set/drafts/{id}/files/{path}")).Body!["content"]!;
        Assert.True((await Put(server, id, path, mapping.Replace("columnMappings: []", "columnMappings:\n- sourceColumn: id\n  targetColumn: id"))).Response.IsSuccessStatusCode);
        Assert.True((await Put(server, id, "catalog-cache.yaml", Cache)).Response.IsSuccessStatusCode);

        var planned = await Plan(server, id, """{"replication":"orders"}""");
        Assert.True((bool)planned.Body!["ok"]!, planned.Body.ToJsonString());
        var found = planned.Body["data"]!["mappings"]![0]!;
        Assert.Equal("missing", (string)found["target_plan"]!["state"]!);
        Assert.Contains("CREATE TABLE", (string)found["target_plan"]!["steps"]![0]!["command_text"]!);
        Assert.Equal("unknown", (string)found["source_plan"]!["state"]!);
    }

    [Fact]
    public async Task The_settings_read_of_the_source_settle_what_they_can_and_the_rest_stays_unknown()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        var path = "config/replications/orders/table-mappings/orders.yaml";
        var mapping = (string)(await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders-set/drafts/{id}/files/{path}")).Body!["content"]!;
        Assert.True((await Put(server, id, path, mapping.Replace("columnMappings: []", "columnMappings:\n- sourceColumn: id\n  targetColumn: id"))).Response.IsSuccessStatusCode);
        var first = await Plan(server, id, new JsonObject { ["replication"] = "orders", ["unsaved"] = new JsonObject { ["catalog-cache.yaml"] = Cache } }.ToJsonString());
        var source = first.Body!["data"]!["mappings"]![0]!;
        Assert.Equal("unknown", (string)source["source_plan"]!["state"]!);
        var connection = (string)source["source"]!["connection"]!;

        async Task<JsonNode> SourceWith(JsonObject settings, string database = "App")
        {
            var body = new JsonObject
            {
                ["replication"] = "orders", ["unsaved"] = new JsonObject { ["catalog-cache.yaml"] = Cache },
                ["facts"] = new JsonObject { [connection] = new JsonObject { ["database"] = database, ["settings"] = settings } },
            };
            var planned = await Plan(server, id, body.ToJsonString());
            Assert.True((bool)planned.Body!["ok"]!, planned.Body.ToJsonString());
            return planned.Body["data"]!["mappings"]![0]!["source_plan"]!;
        }

        var off = await SourceWith(new JsonObject { ["change_tracking"] = "off" });
        Assert.Equal("missing", (string)off["state"]!);
        Assert.Contains("Change tracking is off", (string)off["warnings"]![0]!);
        Assert.Equal("unknown", (string)(await SourceWith(new JsonObject { ["change_tracking"] = "off" }, "Other"))["state"]!);   // settings of another database say nothing of this table's
        var on = await SourceWith(new JsonObject { ["change_tracking"] = "on" });
        Assert.Equal("unknown", (string)on["state"]!);
        Assert.Contains("has change tracking on", (string)on["warnings"]![0]!);
    }

    [Fact]
    public async Task A_mapping_and_a_cache_that_are_only_unsaved_edits_are_planned()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        var path = "config/replications/orders/table-mappings/orders.yaml";
        var mapping = (string)(await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders-set/drafts/{id}/files/{path}")).Body!["content"]!;

        var body = new JsonObject
        {
            ["replication"] = "orders",
            ["unsaved"] = new JsonObject { [path] = mapping.Replace("columnMappings: []", "columnMappings:\n- sourceColumn: id\n  targetColumn: id"), ["catalog-cache.yaml"] = Cache },
        }.ToJsonString();
        var planned = await Plan(server, id, body);
        Assert.True((bool)planned.Body!["ok"]!, planned.Body.ToJsonString());
        var found = planned.Body["data"]!["mappings"]![0]!;
        Assert.Equal("missing", (string)found["target_plan"]!["state"]!);
        Assert.Contains("CREATE TABLE", (string)found["target_plan"]!["steps"]![0]!["command_text"]!);
        Assert.Equal(mapping, (string)(await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders-set/drafts/{id}/files/{path}")).Body!["content"]!);
    }
}
