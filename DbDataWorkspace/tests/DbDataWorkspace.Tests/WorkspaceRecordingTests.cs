using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Jobs.Testing;

namespace DbDataWorkspace.Tests;

/// <summary>A Runner's recording added to a draft's tests (the run page's offer): checked as a recording before anything is written, only under tests/, only in the caller's own draft.</summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceRecordingTests
{
    private static string Recording() =>
        new HttpRecording { Endpoint = "https://api.supplier.example/v1/" }.Add("GET", "https://api.supplier.example/v1/orders?page=1", json: """{"orders":[]}""").ToJson();

    [Fact]
    public async Task A_recording_is_added_to_the_drafts_tests_and_one_holding_a_cookie_or_put_outside_tests_is_refused_with_nothing_written()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", new JsonObject { ["id"] = "pull", ["kind"] = "integration", ["title"] = "Pull" }.ToJsonString())).Response.StatusCode);
        var id = (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/pull/drafts", """{"name":"supplier"}""")).Body!["id"]!;
        var root = $"/api/v1/workspaces/pull/drafts/{id}/projects/pull";

        var added = await server.AsAda(HttpMethod.Post, root + "/recordings", new JsonObject { ["path"] = "tests/recordings/supplier.json", ["content"] = Recording() }.ToJsonString());
        Assert.Equal(HttpStatusCode.Created, added.Response.StatusCode);
        Assert.Equal("tests/recordings/supplier.json", (string)added.Body!["path"]!);
        var read = await server.AsAda(HttpMethod.Get, root + "/files/tests/recordings/supplier.json");
        Assert.Equal("https://api.supplier.example/v1/", HttpRecording.Parse((string)read.Body!["content"]!).Endpoint);
        Assert.Equal(HttpStatusCode.OK, (await server.AsAda(HttpMethod.Post, root + "/recordings", new JsonObject { ["path"] = "tests/recordings/supplier.json", ["content"] = Recording() }.ToJsonString())).Response.StatusCode);
        // the file waits in the draft, not committed, until the person commits the draft
        var changes = await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/pull/drafts/{id}" + "/changes");
        Assert.Contains("tests/recordings/supplier.json", changes.Body!["changes"]!.ToJsonString(), StringComparison.Ordinal);
        // a recording of production keeps the channel it names, so the review and the draft's readers see it
        var production = new HttpRecording { Channel = DbDataKit.Dialect.ReleaseChannelNames.Production }.Add("GET", "https://api.supplier.example/v1/orders", json: "{}").ToJson();
        Assert.Equal(HttpStatusCode.Created, (await server.AsAda(HttpMethod.Post, root + "/recordings", new JsonObject { ["path"] = "tests/recordings/prod.json", ["content"] = production }.ToJsonString())).Response.StatusCode);
        Assert.Equal(DbDataKit.Dialect.ReleaseChannelNames.Production, HttpRecording.Parse((string)(await server.AsAda(HttpMethod.Get, root + "/files/tests/recordings/prod.json")).Body!["content"]!).Channel);

        var cookie = await server.AsAda(HttpMethod.Post, root + "/recordings", new JsonObject { ["path"] = "tests/recordings/crm.json", ["content"] = """{"schema":"http-recording/1","entries":[{"request":{"url":"https://a.test/x"},"response":{"headers":{"Set-Cookie":"s=1"}}}]}""" }.ToJsonString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, cookie.Response.StatusCode);
        Assert.Contains("Set-Cookie", (string)cookie.Body!["error"]!);
        Assert.Contains("Nothing was written", (string)cookie.Body!["error"]!);
        Assert.Equal(HttpStatusCode.NotFound, (await server.AsAda(HttpMethod.Get, root + "/files/tests/recordings/crm.json")).Response.StatusCode);

        var notTests = await server.AsAda(HttpMethod.Post, root + "/recordings", new JsonObject { ["path"] = "src/supplier.json", ["content"] = Recording() }.ToJsonString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, notTests.Response.StatusCode);
        Assert.Contains("under tests/", (string)notTests.Body!["error"]!);

        var notOne = await server.AsAda(HttpMethod.Post, root + "/recordings", new JsonObject { ["path"] = "tests/x.json", ["content"] = "{\"schema\":\"something/1\"}" }.ToJsonString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, notOne.Response.StatusCode);

        // a recording larger than a file of a draft may be is refused with 413, which the run's page avoids by offering it for Download only
        var large = new HttpRecording().Add("GET", "https://api.supplier.example/v1/all", json: "{\"x\":\"" + new string('a', DbDataKit.Authoring.WorkspaceFiles.MaxFileBytes) + "\"}").ToJson();
        var tooLarge = await server.AsAda(HttpMethod.Post, root + "/recordings", new JsonObject { ["path"] = "tests/recordings/all.json", ["content"] = large }.ToJsonString());
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await server.AsAda(HttpMethod.Get, root + "/files/tests/recordings/all.json")).Response.StatusCode);

        var other = await server.AsAdmin(HttpMethod.Post, root + "/recordings", new JsonObject { ["path"] = "tests/recordings/root.json", ["content"] = Recording() }.ToJsonString());
        Assert.Equal(HttpStatusCode.Forbidden, other.Response.StatusCode);
    }

    [Fact]
    public async Task An_agents_add_of_a_recording_asks_the_person_every_time()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var (_, body) = await server.Send("vic", DbDataKit.Web.Trust.ServerRole.Viewer, HttpMethod.Get, DbDataKit.Web.Trust.ServerOperations.Route);
        var add = body!["operations"]!.AsArray().Single(o => (string)o!["noun"]! == "recording" && (string)o["verb"]! == "add")!;
        Assert.True((bool)add["asks_every_time"]!);
    }
}
