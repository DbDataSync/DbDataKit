using DbDataGateway.Tests.Support;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Apps;
using DbDataKit.Cli;
using DbDataKit.Identity;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataGateway.Tests.Config;

/// <summary>
/// The apps of a Gateway, against a real Gateway started in this process: the command line acts on this machine's data directory only, and a Gateway
/// elsewhere is reached over its management API by the console, as the signed-in person, which is how the console's deploy and its Apps screen call it.
/// The API's checks are the ones a person meets there: the role, the approver named, the exact bytes an approval stands for.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed class AppsApiTests : IAsyncLifetime
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "dbgateway-appsremote-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication? app;
    private int managementPort;

    private string DataDirectory => Path.Combine(root, "data");

    private Uri ManagementUrl => new($"https://127.0.0.1:{managementPort}");

    private string Address => ManagementUrl.ToString();

    private static int FreePort() => TestPorts.Free();

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(GatewayConfigFile.DirectoryIn(DataDirectory));
        File.WriteAllText(GatewayConfigFile.PathIn(DataDirectory), "schemaVersion: 2\ntls: { mode: selfSigned }\n");
        for (var attempt = 1; ; attempt++)
        {
            managementPort = FreePort();
            app = TestGateway.Build([
                $"--Gateway:DataDirectory={DataDirectory}", "--Gateway:FlightSql:Listen=https://127.0.0.1:0",
                "--Gateway:Management:Enabled=true", $"--Gateway:Management:Listen=https://127.0.0.1:{managementPort}", "--Gateway:Management:LocalChannel=false",
            ]);
            try { await app.StartAsync(); break; }
            catch (IOException ex) when (attempt < 5 && ex.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase)) { await app.DisposeAsync(); }
        }
        server = await GatewayConsole.AdmitAsync(app);
    }

    private AdmittedGateway server = null!;

    /// <summary>A person of the identity home with <paramref name="roles"/> on this Gateway.</summary>
    private void Person(string name, ServerRole roles)
    {
        var users = new IdentityUserStore(State);
        var user = users.CreateUser(name, name.Replace(' ', '.').ToLowerInvariant() + "@example.invalid");
        new HomeDirectory(State).Assign(AssignmentSubject.User(user.Id), server.InstanceId, roles);
    }

    public async ValueTask DisposeAsync()
    {
        if (app is not null) { await app.StopAsync(); await app.DisposeAsync(); }
        TestFolder.Delete(root);
    }

    private StateDatabase State => app!.Services.GetRequiredService<StateDatabase>();

    private AppInstanceStore Instances => new(new DefinitionStore(State));

    private async Task<(int Exit, string Out, string Error)> RunAsync(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = await Cli.Router().RunAsync(args, new CliContext(output, error, TextReader.Null));
        return (exit, output.ToString(), error.ToString());
    }

    /// <summary>A call the console makes to this Gateway as the signed-in person <paramref name="person"/>, with <paramref name="role"/> for this call.</summary>
    private async Task<(HttpStatusCode Status, JsonNode? Body)> AsConsoleAsync(string person, ServerRole role, HttpMethod method, string path, JsonObject? body = null)
    {
        using var http = new HttpClient(await GatewayConsole.HandlerAsync(server));
        using var request = new HttpRequestMessage(method, new Uri(ManagementUrl, path));
        request.Headers.Add(ManagementAuthentication.TokenHeader, GatewayConsole.Identity("console").Issuer().Issue(new ConsoleTokenRequest(server.InstanceId, person.Replace(' ', '.').ToLowerInvariant(), person, role)));
        if (body is not null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text));
    }

    /// <summary>The body of an app version on the management API: its manifest and each file as base64.</summary>
    private static JsonObject Encode(string folder)
    {
        var package = AppPackage.FromFolder(folder, Path.Combine(folder, "app.yaml"));
        var files = new JsonObject();
        foreach (var (path, bytes) in package.Files.OrderBy(f => f.Key, StringComparer.Ordinal)) files[path] = Convert.ToBase64String(bytes);
        return new JsonObject { ["manifest"] = package.ManifestYaml, ["files"] = files };
    }

    private string MakeApp(string name, string manifestExtra = "", string version = "1.0.0")
    {
        var folder = Path.Combine(root, name + "-" + version);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "app.yaml"), $"schemaVersion: 1\nname: {name}\nversion: {version}\nentry: index.html\nroles: [viewer]\n{manifestExtra}");
        File.WriteAllText(Path.Combine(folder, "index.html"), $"<html><head></head><body>{name} {version}</body></html>");
        Directory.CreateDirectory(Path.Combine(folder, "assets"));
        File.WriteAllText(Path.Combine(folder, "assets", "app.js"), "1");
        return folder;
    }

    [Fact]
    public async Task The_apps_verbs_act_on_this_machine_only_and_name_no_gateway_elsewhere()
    {
        var folder = MakeApp("notes");
        foreach (var args in new[]
        {
            new[] { "apps", "publish", "--to", Address, "--dir", folder },
            ["apps", "instance-save", "--to", Address, "--name", "acme", "--app", "notes"],
            ["apps", "list", "--to", Address],
            ["apps", "rollback", "--on", Address, "--app", "notes"],
            ["apps", "approve", "--to", Address, "--path", folder, "--by", "Grace Hopper"],
        })
        {
            var refused = await RunAsync(args);
            Assert.True(refused.Exit == CliExit.Usage, $"{string.Join(' ', args)}: {refused.Exit} {refused.Error}");
            Assert.StartsWith($"Usage: apps {args[1]}", refused.Error.Trim());
        }
        Assert.Empty(Instances.AppVersions("notes"));
    }

    [Fact]
    public async Task A_trusted_app_is_published_over_the_api_only_after_an_approver_approves_its_exact_bytes()
    {
        // the people of the identity home: an approver on this server, and one who is not
        Person("Grace Hopper", ServerRole.Approver);
        Person("Bob Babbage", ServerRole.Viewer | ServerRole.Author);
        var folder = MakeApp("vault", "trust: trusted\n");

        // no approval yet: refused, naming the hash; nothing is published
        var refused = await AsConsoleAsync("Ada Lovelace", ServerRole.Publisher, HttpMethod.Put, "/api/v1/apps/vault", Encode(folder));
        Assert.True(refused.Status == HttpStatusCode.BadRequest, $"{refused.Status} {refused.Body?.ToJsonString()}");
        Assert.Contains("no approval", (string)refused.Body!["error"]!);
        Assert.Matches("hash [0-9a-f]{64}", (string)refused.Body!["error"]!);
        Assert.Empty(Instances.AppVersions("vault"));

        // the approver named must be a home user who holds the role
        JsonObject Approval(string by) { var body = Encode(folder); body["by"] = by; body["note"] = "reviewed"; return body; }
        var notApprover = await AsConsoleAsync("Ray Reviewer", ServerRole.Approver, HttpMethod.Post, "/api/v1/app-approvals", Approval("Bob Babbage"));
        Assert.NotEqual(HttpStatusCode.OK, notApprover.Status);
        Assert.Contains("Bob Babbage", (string)notApprover.Body!["error"]!);
        Assert.Contains("Approver", (string)notApprover.Body!["error"]!);
        var stranger = await AsConsoleAsync("Ray Reviewer", ServerRole.Approver, HttpMethod.Post, "/api/v1/app-approvals", Approval("nobody at all"));
        Assert.Contains("not a user of the identity home", (string)stranger.Body!["error"]!);

        var approved = await AsConsoleAsync("Ray Reviewer", ServerRole.Approver, HttpMethod.Post, "/api/v1/app-approvals", Approval("Grace Hopper"));
        Assert.True(approved.Status == HttpStatusCode.OK, approved.Body?.ToJsonString());
        Assert.Equal("Grace Hopper", new AppApprovalStore(new DefinitionStore(State)).All().Single().ApprovedBy);

        // the same bytes now publish, with the person the console named as the author; a changed byte needs a new approval
        var published = await AsConsoleAsync("Ada Lovelace", ServerRole.Publisher, HttpMethod.Put, "/api/v1/apps/vault", Encode(folder));
        Assert.True(published.Status == HttpStatusCode.OK, published.Body?.ToJsonString());
        Assert.Equal("Ada Lovelace", Instances.AppVersions("vault").Single().PublishedBy);
        File.AppendAllText(Path.Combine(folder, "index.html"), "<!-- changed -->");
        var changed = await AsConsoleAsync("Ada Lovelace", ServerRole.Publisher, HttpMethod.Put, "/api/v1/apps/vault", Encode(folder));
        Assert.Contains("no approval", (string)changed.Body!["error"]!);

        // approving a published version by number works the same way
        var byVersion = await AsConsoleAsync("Ray Reviewer", ServerRole.Approver, HttpMethod.Post, "/api/v1/app-approvals", new JsonObject { ["app"] = "vault", ["version"] = 1, ["by"] = "Grace Hopper" });
        Assert.True(byVersion.Status == HttpStatusCode.OK, byVersion.Body?.ToJsonString());
    }

    [Fact]
    public async Task The_local_mode_records_the_machines_user()
    {
        var folder = MakeApp("localapp");
        var output = new StringWriter();
        TestGateway.WriteState(DataDirectory);   // the command reads the state the server uses
        var exit = await Cli.Router().RunAsync(["apps", "publish", "--dir", folder, "--repo", DataDirectory], new CliContext(output, new StringWriter(), TextReader.Null));
        Assert.Equal(0, exit);
        Assert.Equal(Environment.UserName, Instances.AppVersions("localapp").Single().PublishedBy);
    }

    [Fact]
    public async Task The_management_api_refuses_app_calls_without_the_role_and_a_malformed_body()
    {
        var identity = GatewayConsole.Identity("raw-client");
        var paired = server;
        async Task<HttpResponseMessage> Call(HttpMethod method, string path, ServerRole role, string? body = null)
        {
            using var http = new HttpClient(await GatewayConsole.HandlerAsync(paired));
            using var request = new HttpRequestMessage(method, new Uri(ManagementUrl, path));
            request.Headers.Add(ManagementAuthentication.TokenHeader, identity.Issuer().Issue(new ConsoleTokenRequest(paired.InstanceId, "x", "X", role)));
            if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            return await http.SendAsync(request);
        }

        // AP24a: reading apps is for a viewer too (the console's Apps screen); changing them is not
        Assert.Equal(HttpStatusCode.OK, (await Call(HttpMethod.Get, "/api/v1/apps", ServerRole.Viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(HttpMethod.Put, "/api/v1/apps/notes", ServerRole.Viewer, "{}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(HttpMethod.Post, "/api/v1/app-approvals", ServerRole.Viewer, "{}")).StatusCode);
        Assert.Empty(Instances.AppVersions("notes"));

        var publisherIdentity = GatewayConsole.Identity("raw-publisher");
        var publisher = server;
        async Task<(HttpStatusCode Status, JsonNode? Body)> AsPublisher(HttpMethod method, string path, string? body)
        {
            using var http = new HttpClient(await GatewayConsole.HandlerAsync(publisher));
            using var request = new HttpRequestMessage(method, new Uri(ManagementUrl, path));
            request.Headers.Add(ManagementAuthentication.TokenHeader, publisherIdentity.Issuer().Issue(new ConsoleTokenRequest(publisher.InstanceId, "x", "X", ServerRole.Publisher)));
            if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await http.SendAsync(request);
            return (response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync()));
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await AsPublisher(HttpMethod.Put, "/api/v1/apps/notes", "not json")).Status);
        var wrongName = await AsPublisher(HttpMethod.Put, "/api/v1/apps/other", $"{{\"manifest\": \"schemaVersion: 1\\nname: notes\\nversion: 1.0.0\\nentry: index.html\\nroles: [viewer]\\n\", \"files\": {{\"index.html\": \"{Convert.ToBase64String("x"u8.ToArray())}\"}}}}");
        Assert.Equal(HttpStatusCode.BadRequest, wrongName.Status);
        Assert.Contains("same name", (string)wrongName.Body!["error"]!);
        var notBase64 = await AsPublisher(HttpMethod.Put, "/api/v1/apps/notes", "{\"manifest\": \"schemaVersion: 1\\nname: notes\\nversion: 1.0.0\\nentry: index.html\\nroles: [viewer]\\n\", \"files\": {\"index.html\": \"***\"}}");
        Assert.Equal(HttpStatusCode.BadRequest, notBase64.Status);
        Assert.Empty(Instances.AppVersions("notes"));
    }
}
