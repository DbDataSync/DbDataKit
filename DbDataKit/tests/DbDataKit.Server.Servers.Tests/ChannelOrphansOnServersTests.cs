using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Runner;
using DbDataKit.Scheduling;
using DbDataKit.Server.Tests;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// What a rename of a channel leaves behind, found and moved from the console: a Runner holds a package version and a slot binding under <c>test</c>, a Gateway holds an app
/// version and an app instance under it; the channels list renames <c>test</c> to <c>qa</c>, and the console's list of what is left under a channel off the list names each
/// item with its server, and moves each to <c>qa</c> through the calls each server already takes, as the signed-in person.
/// Design: docs/publishing.md#what-is-left-under-a-channel-off-the-list
/// </summary>
public sealed class ChannelOrphansOnServersTests : IAsyncLifetime
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ddk-channel-orphans-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<IAsyncDisposable> started = [];
    private WebApplication console = null!;
    private HttpClient http = null!;
    private string session = null!;

    public async ValueTask InitializeAsync()
    {
        // a Gateway and a Runner, each joined to the console only; neither names its channels, so each serves every channel of the list
        var gatewayDirectory = Path.Combine(root, "gateway");
        Directory.CreateDirectory(Path.Combine(gatewayDirectory, "config"));
        File.WriteAllText(Path.Combine(gatewayDirectory, "config", "server.yaml"), "schemaVersion: 2\ntls: { mode: selfSigned }\ndefinitionPollSeconds: 1\n");
        var runnerDirectory = Path.Combine(root, "runner");
        Directory.CreateDirectory(runnerDirectory);
        var consoleDirectory = Path.Combine(root, "console");
        console = TestConsole.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0")), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"), configure: TestHome.In(consoleDirectory));
        await console.StartAsync();
        await Programs.PairAsync(console, Programs.Gateway, "gateway", gatewayDirectory, ServerRole.Admin);
        await Programs.PairAsync(console, Programs.Runner, "runner", runnerDirectory, ServerRole.Admin);
        var startingGateway = RealProcess.StartGatewayAsync(gatewayDirectory);
        var startingRunner = RealProcess.StartRunnerAsync(Programs.Runner, runnerDirectory);
        try { await Task.WhenAll(startingGateway, startingRunner); }
        finally
        {
            // a server that answered is ended with the test even when the other did not
            if (startingGateway.IsCompletedSuccessfully) started.Add(startingGateway.Result.Process);
            if (startingRunner.IsCompletedSuccessfully) started.Add(startingRunner.Result.Process);
        }
        await Programs.JoinedAsync(console, startingGateway.Result.Management, startingGateway.Result.Process, "Edge gateway");
        await Programs.JoinedAsync(console, startingRunner.Result.Url, startingRunner.Result.Process, "Plant");
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(console.Urls.First()) };
        var ana = TestPeople.Create(console.Services, "Ana", ConsoleRole.Admin, "ana@example.com", emailVerified: true);
        session = console.Services.GetRequiredService<ISessionStore>().Create(ana.Id).Id;
    }

    public async ValueTask DisposeAsync()
    {
        http?.Dispose();
        if (console is not null) { await console.StopAsync(); await console.DisposeAsync(); }
        foreach (var program in started) await program.DisposeAsync();
        TestFolders.Delete(root);
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> Send(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length > 0 && text[0] is '{' or '[' ? JsonNode.Parse(text) : null);
    }

    /// <summary>A call to a server as Ana, through the console's relay.</summary>
    private async Task<(int Status, JsonNode? Body)> OnServer(string server, HttpMethod method, string path, object? body = null)
    {
        var ana = console.Services.GetRequiredService<IUserAccounts>().FindByEmail("ana@example.com")!;
        var instance = console.Services.GetRequiredService<ConsoleInstances>().Registry.All().Single(i => i.Name == server);
        return await console.Services.GetRequiredService<ConsoleRelay>().CallAsAsync(instance, ana.Id, ana.DisplayName, method, path, body, default);
    }

    private static void Ok((int Status, JsonNode? Body) answer, string what) => Assert.True(answer.Status is >= 200 and < 300, $"{what}: {answer.Status} {answer.Body?.ToJsonString()}");

    private static async Task<T> WaitAsync<T>(Func<Task<T?>> probe, string what) where T : class
    {
        var until = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < until)
        {
            if (await probe() is { } found) return found;
            await Task.Delay(500);
        }
        throw new TimeoutException($"Waited 90 s for {what}.");
    }

    private static JsonObject Item(JsonNode list, string server, string what, string name) =>
        Assert.Single(list["items"]!.AsArray(), i => (string?)i!["server_name"] == server && (string?)i["what"] == what && (string?)i["name"] == name)!.AsObject();

    [Fact]
    public async Task A_renamed_channel_leaves_a_version_a_binding_and_an_app_instance_which_the_list_names_and_moves_to_the_new_name()
    {
        // the Runner: the package's slot bound in test, and version 1 served there
        var plant = console.Services.GetRequiredService<ConsoleInstances>().Registry.All().Single(i => i.Name == "Plant");
        var ana = console.Services.GetRequiredService<IUserAccounts>().FindByEmail("ana@example.com")!;
        var relay = console.Services.GetRequiredService<ConsoleRelay>();
        var files = new JsonArray();
        foreach (var file in Directory.EnumerateFiles(Programs.TestPackageBuildOutput).Where(f => f.EndsWith(".dll", StringComparison.Ordinal) || f.EndsWith(".json", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var bytes = await File.ReadAllBytesAsync(file);
            var sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            using var uploaded = await relay.SendAsAsync(plant, ana.Id, ana.DisplayName, HttpMethod.Put, $"api/v1/artifacts/{sha}", new ByteArrayContent(bytes), default);
            Assert.True(uploaded.IsSuccessStatusCode, $"{file}: {uploaded.StatusCode} {await uploaded.Content.ReadAsStringAsync()}");
            files.Add(new JsonObject { ["path"] = Path.GetFileName(file), ["sha256"] = sha, ["size"] = bytes.LongLength });
        }
        var manifest = PackageManifestWriter.Write(new PackageManifest("sample", null, new PackageLaunch(LaunchKind.Assembly, Assembly: "DbDataKit.Runner.TestPackage.dll"),
            new BuiltAgainst("10.0", null, "dbdatakit.runner.v1"), [new PackageTask("ok", new TaskEntry("T"), new Schedule(), [], [], [], ProgressDeclaration.Empty, TaskLimits.None, [], []) with { Connections = [new ConnectionSlot("source", "postgres")] }]));
        Ok(await OnServer("Plant", HttpMethod.Put, "api/v1/bindings/test/integration/sample", new JsonObject { ["slots"] = new JsonObject { ["source"] = "erp" } }), "bind in test");
        Ok(await OnServer("Plant", HttpMethod.Put, "api/v1/definitions/integration/sample", new JsonObject { ["manifest"] = manifest, ["artifacts"] = files, ["channel"] = "test", ["mode"] = "serve" }), "publish to test");

        // the Gateway: an app's version in test, and an instance of it on test
        var app = "schemaVersion: 1\nname: notes\nversion: 1.0.0\nentry: index.html\nroles: [viewer]\n";
        Ok(await OnServer("Edge gateway", HttpMethod.Put, "api/v1/apps/notes/channels/test",
            new JsonObject { ["manifest"] = app, ["files"] = new JsonObject { ["index.html"] = Convert.ToBase64String(Encoding.UTF8.GetBytes("<html>notes</html>")) } }), "publish the app to test");
        Ok(await OnServer("Edge gateway", HttpMethod.Put, "api/v1/app-instances/notes-test", new JsonObject { ["app"] = "notes", ["channel"] = "test", ["title"] = "Notes for testers", ["create"] = true }), "save the instance on test");

        // nothing is left anywhere while the list holds test
        var (status, before) = await Send(HttpMethod.Get, "/api/channels/orphans");
        Assert.True(status == HttpStatusCode.OK, before?.ToJsonString());
        Assert.Empty(before!["items"]!.AsArray());
        Assert.Empty(before["not_read"]!.AsArray());

        // the rename: test leaves the list, qa joins it; the save waits for the confirmation, and then everything stays under test
        var renamed = new { channels = new object[] { new { name = "prod", production = true }, new { name = "qa", reads_from = "prod" }, new { name = "dev", reads_from = "prod" } }, confirm_leaving = true };
        var (saved, savedBody) = await Send(HttpMethod.Put, "/api/channels", renamed);
        Assert.True(saved == HttpStatusCode.OK, savedBody?.ToJsonString());

        var (_, left) = await Send(HttpMethod.Get, "/api/channels/orphans");
        var binding = Item(left!, "Plant", "binding", "sample");
        Assert.Equal(("test", "integration", "source", "bound to erp"), ((string?)binding["channel"], (string?)binding["kind"], (string?)binding["slot"], (string?)binding["detail"]));
        var version = Item(left!, "Plant", "version", "sample");
        Assert.Equal(("test", "integration", "version 1 served"), ((string?)version["channel"], (string?)version["kind"], (string?)version["detail"]));
        var instance = Item(left!, "Edge gateway", "app-instance", "notes-test");
        Assert.Equal("test", (string?)instance["channel"]);
        var appVersion = Item(left!, "Edge gateway", "version", "notes");
        Assert.Equal("app", (string?)appVersion["kind"]);

        // each moves to qa as the list gives it, once the servers have the new list: the binding first, so the version finds its slot bound there; the binding in
        // test stays while version 1 there declares the slot, and goes once the version has moved
        foreach (var item in new[] { binding, version, binding, appVersion, instance })
        {
            var move = item.DeepClone().AsObject();
            move.Remove("server_name");
            move.Remove("detail");
            move["to"] = "qa";
            await WaitAsync(async () =>
            {
                var (moved, said) = await Send(HttpMethod.Post, "/api/channels/orphans/move", move);
                if (moved == HttpStatusCode.OK) return said;
                var words = said?.ToJsonString() ?? "";
                Assert.True(words.Contains("not on the", StringComparison.Ordinal), words);   // only the list not yet sent to the server is waited for
                return null;
            }, $"{item["what"]} {item["name"]} to move to qa");
        }

        var (_, after) = await Send(HttpMethod.Get, "/api/channels/orphans");
        Assert.Empty(after!["items"]!.AsArray());
        var described = (await OnServer("Plant", HttpMethod.Get, "api/v1/definitions/integration/sample")).Body!;
        Assert.True(!described["channels"]!.AsArray().Any(c => (string?)c!["channel"] == "test"), described.ToJsonString());
        Assert.DoesNotContain(described["channels"]!.AsArray(), c => (string?)c!["channel"] == "test");
        Assert.Contains(described["bindings"]!.AsArray(), b => (string?)b!["channel"] == "qa" && (string?)b["slot"] == "source" && (string?)b["bound_to"] == "erp");
        var instances = (await OnServer("Edge gateway", HttpMethod.Get, "api/v1/app-instances")).Body!["instances"]!.AsArray();
        var moved = Assert.Single(instances, i => (string?)i!["name"] == "notes-test")!;
        Assert.Equal(("qa", "Notes for testers"), ((string?)moved["channel"], (string?)moved["title"]));
    }
}
