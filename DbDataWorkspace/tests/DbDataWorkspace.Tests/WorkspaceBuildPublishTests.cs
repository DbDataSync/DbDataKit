using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Deploy;

namespace DbDataWorkspace.Tests;

/// <summary>
/// A build of a Build draft holds two packages for a Runner, made by Build's engine in the Workspace's own process: the refresh package of its plans and, beside it in <c>artifact/operations/</c>, the package of its person-driven
/// writes (apply a plan, acknowledge, sample data, seeds, ...), named after the refresh package with <c>-ops</c>. The console deploys both to the same channel.
/// </summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceBuildPublishTests
{
    private const string Project = "shop";

    [Fact]
    public async Task A_build_holds_the_refresh_package_and_the_operations_package_beside_it()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", $$"""{"id":"{{Project}}","kind":"build"}""")).Response.StatusCode);
        var id = (string)(await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/{Project}/drafts", """{"name":"draft"}""")).Body!["id"]!;
        var draft = $"/api/v1/workspaces/{Project}/drafts/{id}/projects/{Project}";

        // the starter's plans are compiled and saved into the draft, as the Builds tab asks
        var compiled = (await server.AsAda(HttpMethod.Post, $"{draft}/compile", "{}")).Body!;
        foreach (var file in compiled["files"]!.AsArray().Where(f => f!["content"] is not null))
            Assert.True((await server.AsAda(HttpMethod.Put, $"{draft}/files/{(string)file!["path"]!}", new JsonObject { ["content"] = (string)file["content"]! }.ToJsonString())).Response.IsSuccessStatusCode);

        var made = await server.AsAda(HttpMethod.Post, $"{draft}/builds");
        Assert.Equal(HttpStatusCode.Accepted, made.Response.StatusCode);
        var build = (string)made.Body!["id"]!;
        JsonNode detail = null!;
        for (var i = 0; i < 600; i++)
        {
            detail = (await server.AsAda(HttpMethod.Get, $"{draft}/builds/{build}")).Body!;
            if ((string)detail["build"]!["status"]! is "succeeded" or "failed") break;
            await Task.Delay(100);
        }
        Assert.True((string)detail["build"]!["status"]! == "succeeded", detail.ToJsonString());
        Assert.Contains("The operations package shop-ops", (string)detail["build"]!["message"]!);

        var contents = (await server.AsAda(HttpMethod.Get, $"{draft}/builds/{build}/contents")).Body!;
        var items = contents["items"]!.AsArray().OfType<JsonObject>().Select(BuildItem.FromJson).ToList();
        var refresh = Assert.Single(items, i => i.What == "package");
        var operations = Assert.Single(items, i => i.What == BuildContents.OperationsPackage);
        Assert.Equal(("runner", "artifact/operations"), (operations.Product, operations.Root));
        Assert.Contains(operations.Files, f => f.Path == "artifact/operations/package.yaml");
        // neither package carries the other's files
        Assert.DoesNotContain(refresh.Files, f => f.Path.StartsWith("artifact/operations/", StringComparison.Ordinal));
    }
}
