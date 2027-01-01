using System.Net;
using System.Text.Json.Nodes;

namespace DbDataWorkspace.Tests;

/// <summary>
/// Compile, lowered text, the offline sample and the build of a Build draft, each run by Build's engine in the Workspace's own process on the starter
/// template. No <c>dbdatabuild</c> program is started or looked for: the harness is given no stand-in, so the server wires the engine it ships with.
/// The stand-in tests beside these (<see cref="FakeBuild"/>) cover what the Workspace refuses and copies; these cover that the engine itself answers.
/// </summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceBuildEngineTests
{
    private const string Project = "shop";

    private static async Task<string> DraftAsync(WorkspaceHarness server)
    {
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", $$"""{"id":"{{Project}}","kind":"build"}""")).Response.StatusCode);
        return (string)(await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/{Project}/drafts", """{"name":"draft"}""")).Body!["id"]!;
    }

    private static Task<(HttpResponseMessage Response, JsonNode? Body)> Post(WorkspaceHarness server, string id, string route, string json = "{}") =>
        server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/{Project}/drafts/{id}/projects/{Project}/{route}", json);

    private static async Task<List<string>> FilesAsync(WorkspaceHarness server, string id) =>
        (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/{Project}/drafts/{id}/files")).Body!["files"]!.AsArray().Select(f => (string)f!["path"]!).ToList();

    [Fact]
    public async Task The_engine_compiles_the_starter_on_a_copy_and_the_draft_is_untouched()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        var before = await FilesAsync(server, id);

        var compiled = await Post(server, id, "compile");
        Assert.True(compiled.Response.StatusCode == HttpStatusCode.OK, $"{compiled.Response.StatusCode}: {compiled.Body?.ToJsonString()}");
        Assert.True((bool)compiled.Body!["ok"]!, compiled.Body.ToJsonString());
        var files = compiled.Body["files"]!.AsArray();
        Assert.Contains(files, f => ((string)f!["path"]!).StartsWith("rendered/sqlserver/", StringComparison.Ordinal) && ((string)f["path"]!).EndsWith(".sql", StringComparison.Ordinal));

        Assert.Equal(before, await FilesAsync(server, id));
    }

    [Fact]
    public async Task The_engine_lowers_one_model_of_the_starter_read_only()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);

        var lowered = await Post(server, id, "lowered", """{"path":"models/marts/customers.sql"}""");
        Assert.True(lowered.Response.StatusCode == HttpStatusCode.OK, $"{lowered.Response.StatusCode}: {lowered.Body?.ToJsonString()}");
        Assert.True((bool)lowered.Body!["ok"]!, lowered.Body.ToJsonString());
        Assert.Contains(lowered.Body["files"]!.AsArray(), f => ((string)f!["path"]!).StartsWith("rendered/sqlserver/", StringComparison.Ordinal) && ((string)f["content"]!).Contains("number_of_orders", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_engine_samples_the_starter_on_generated_rows()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);

        var sample = await Post(server, id, "sample", """{"models":["models/marts/customers.sql"],"rows":7,"seed":3,"limit":5}""");
        Assert.True(sample.Response.StatusCode == HttpStatusCode.OK, $"{sample.Response.StatusCode}: {sample.Body?.ToJsonString()}");
        Assert.True((bool)sample.Body!["ok"]!, sample.Body.ToJsonString());
        Assert.Contains(sample.Body["data"]!["tables"]!.AsArray(), t => (string)t!["name"]! == "marts.customers");
    }

    [Fact]
    public async Task The_engine_refuses_to_package_a_starter_with_nothing_compiled_and_packages_it_once_the_compiled_files_are_in_the_draft()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);

        var refused = await BuildAsync(server, id);
        Assert.Equal("failed", (string)refused["build"]!["status"]!);
        Assert.True(((string)refused["build"]!["message"]!).Contains("DDB-446", StringComparison.Ordinal), refused.ToJsonString());

        var compiled = (await Post(server, id, "compile")).Body!;
        foreach (var file in compiled["files"]!.AsArray().Where(f => f!["content"] is not null))
            Assert.True((await server.AsAda(HttpMethod.Put, $"/api/v1/workspaces/{Project}/drafts/{id}/files/{(string)file!["path"]!}", new JsonObject { ["content"] = (string)file["content"]! }.ToJsonString())).Response.IsSuccessStatusCode);
        var built = await BuildAsync(server, id);
        Assert.True((string)built["build"]!["status"]! == "succeeded", built.ToJsonString());
    }

    private static async Task<JsonNode> BuildAsync(WorkspaceHarness server, string id)
    {
        var made = await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/{Project}/drafts/{id}/projects/{Project}/builds");
        Assert.Equal(HttpStatusCode.Accepted, made.Response.StatusCode);
        var build = (string)made.Body!["id"]!;
        for (var i = 0; i < 600; i++)
        {
            var detail = (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/{Project}/drafts/{id}/projects/{Project}/builds/{build}")).Body!;
            var status = (string)detail["build"]!["status"]!;
            if (status is "succeeded" or "failed") return detail;
            await Task.Delay(100);
        }
        throw new TimeoutException("the build did not finish");
    }
}
