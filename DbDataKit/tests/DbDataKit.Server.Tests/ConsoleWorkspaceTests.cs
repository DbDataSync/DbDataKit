using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Server;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The console and a Workspace server (plan 22a GP31), against a fake one: the product kind, and the relay's table, route by route. Only the calls a screen makes pass, each with the role it needs, which the relay checks against what the signed-in
/// person holds before it forwards (the server checks again); every other call of the server's API is refused at the relay, whoever signed in, and never reaches the server.
/// </summary>
public sealed class ConsoleWorkspaceTests : IAsyncLifetime
{
    private const string Id = "workspace-1";
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ConcurrentQueue<string> reached = new();
    private WebApplication app = null!;
    private HttpClient http = null!;
    private PairableServer server = null!;
    private string admin = null!;
    private string viewer = null!;

    public async ValueTask InitializeAsync()
    {
        server = await PairableServer.StartAsync(product: ServerProducts.Workspace, instanceId: Id, map: Map);
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
        await app.StartAsync();
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
        admin = Session(UserRole.Admin);
        viewer = Session(UserRole.Viewer);
        await app.Services.GetRequiredService<ConsoleInstances>().PairAsync(server.Url, server.NewCodeWith(ServerRole.Admin | ServerRole.Author | ServerRole.Approver), "Workspaces", default);
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        await server.DisposeAsync();
        TestFolders.Delete(directory);
    }

    /// <summary>The calls of a Workspace server, each recording that it was reached, with the server's own role rules; and the calls a console must not reach.</summary>
    private void Map(WebApplication workspace, PairingCodes codes, PairedClientsFile clients)
    {
        IResult Needs(HttpContext context, ServerRole role, Func<IResult> then)
        {
            reached.Enqueue($"{context.Request.Method} {context.Request.Path} by {context.ManagementToken().SubjectName}");
            return ManagementAuthorization.Authorize(context.ManagementToken(), role).Allowed ? then() : Results.Json(new { error = $"This needs the {role.ToString().ToLowerInvariant()} role." }, statusCode: 403);
        }

        workspace.MapGet("/api/v1/projects", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { projects = new[] { new { id = "orders", kind = "app", title = "Orders", workspaces = 1 } } })));
        workspace.MapPost("/api/v1/projects", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { id = "made" }, statusCode: 201)));
        workspace.MapGet("/api/v1/projects/{project}/workspaces", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { workspaces = Array.Empty<object>() })));
        workspace.MapPost("/api/v1/projects/{project}/workspaces", (HttpContext c) => Needs(c, ServerRole.Author, () => Results.Json(new { id = "ada-draft" }, statusCode: 201)));
        workspace.MapDelete("/api/v1/projects/{project}/workspaces/{id}", (HttpContext c) => Needs(c, ServerRole.Author, () => Results.NoContent()));
        workspace.MapGet("/api/v1/projects/{project}/workspaces/{id}/events", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { events = Array.Empty<object>() })));
        // the files of a draft and the git steps (plan 22a GP35a), each with the server's own role rule and each recording the path it was called with
        workspace.MapGet("/api/v1/projects/{project}/workspaces/{id}/files", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { files = Array.Empty<object>() })));
        workspace.MapGet("/api/v1/projects/{project}/workspaces/{id}/files/{**path}", (string path, HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { path })));
        workspace.MapPut("/api/v1/projects/{project}/workspaces/{id}/files/{**path}", (string path, HttpContext c) => Needs(c, ServerRole.Author, () => Results.Json(new { path })));
        workspace.MapDelete("/api/v1/projects/{project}/workspaces/{id}/files/{**path}", (HttpContext c) => Needs(c, ServerRole.Author, () => Results.NoContent()));
        workspace.MapPost("/api/v1/projects/{project}/workspaces/{id}/move", (HttpContext c) => Needs(c, ServerRole.Author, () => Results.Ok()));
        workspace.MapGet("/api/v1/projects/{project}/workspaces/{id}/changes", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Ok()));
        workspace.MapGet("/api/v1/projects/{project}/workspaces/{id}/history", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Ok()));
        workspace.MapPost("/api/v1/projects/{project}/workspaces/{id}/commit", (HttpContext c) => Needs(c, ServerRole.Author, () => Results.Ok()));
        workspace.MapPost("/api/v1/projects/{project}/workspaces/{id}/push", (HttpContext c) => Needs(c, ServerRole.Author, () => Results.Ok()));
        workspace.MapPost("/api/v1/projects/{project}/workspaces/{id}/merge", (HttpContext c) => Needs(c, ServerRole.Approver, () => Results.Ok()));
        // builds and previews (plan 22a GP35b), each with the server's own role rule
        workspace.MapGet("/api/v1/app-build", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { ready = true })));
        workspace.MapPost("/api/v1/projects/{project}/workspaces/{id}/builds", (HttpContext c) => Needs(c, ServerRole.Author, () => Results.Json(new { id = Build }, statusCode: 202)));
        workspace.MapGet("/api/v1/projects/{project}/workspaces/{id}/builds", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { builds = Array.Empty<object>() })));
        workspace.MapGet("/api/v1/projects/{project}/workspaces/{id}/builds/{build}", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { build = new { id = Build } })));
        workspace.MapGet("/api/v1/projects/{project}/workspaces/{id}/builds/{build}/preview", (HttpContext c) => Needs(c, ServerRole.Viewer, () => PreviewPage()));
        workspace.MapGet("/api/v1/projects/{project}/workspaces/{id}/builds/{build}/preview/{**path}", (HttpContext c) => Needs(c, ServerRole.Viewer, () => PreviewPage()));
        // a store draft's sample rows (the Sample tab) and the outbound list of the server's group (the Workspaces page)
        workspace.MapPost("/api/v1/projects/{project}/workspaces/{id}/store-sample", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { ok = true, seed = 1, scale = 100, entities = Array.Empty<object>() })));
        workspace.MapPost("/api/v1/projects/{project}/workspaces/{id}/sync-sample", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { ok = true, seed = 1, scale = 100, replication = "orders", tables = Array.Empty<object>() })));
        workspace.MapGet("/api/v1/outbound", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { restricted = false, entries = (string[]?)null })));
        workspace.MapPost("/api/v1/outbound/check", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { cut_off = Array.Empty<object>() })));
        workspace.MapPut("/api/v1/outbound", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { restricted = false, entries = (string[]?)null })));
    }

    private const string Build = "0f8fad5b-d9cb-469f-a165-70867728950e";

    /// <summary>What a preview answers: a page and the policy that keeps it from the network, which the relay must pass on to the browser.</summary>
    private static IResult PreviewPage() => new PreviewResult();

    private sealed class PreviewResult : IResult
    {
        public async Task ExecuteAsync(HttpContext context)
        {
            context.Response.ContentType = "text/html; charset=utf-8";
            context.Response.Headers["Content-Security-Policy"] = "default-src 'none'; connect-src 'none'; sandbox allow-scripts";
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            await context.Response.WriteAsync("<p>preview</p>");
        }
    }

    private string Session(UserRole role) =>
        app.Services.GetRequiredService<ISessionStore>().Create(app.Services.GetRequiredService<IUserAccounts>().CreateUser(role + " person", null, role).Id).Id;

    private Task<HttpResponseMessage> Send(HttpMethod method, string path, string session, string? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return http.SendAsync(request);
    }

    private static string Relay(string path) => $"/relay/{Id}/{path}";

    [Fact]
    public async Task A_workspace_server_is_listed_with_its_product_and_may_announce_itself()
    {
        var row = Assert.Single(JsonNode.Parse(await (await Send(HttpMethod.Get, "/api/instances", admin)).Content.ReadAsStringAsync())!.AsArray())!;
        Assert.Equal("dbdatakit-workspace", (string)row["product"]!);
        Assert.True((bool)row["reachable"]!);

        var pending = app.Services.GetRequiredService<PendingInstances>();
        var announcement = new Announcement(ServerProducts.Workspace, "workspace-2", "Second", 1, null, "https://127.0.0.1:1", "CODE", DateTimeOffset.UtcNow.AddMinutes(5));
        Assert.Null(pending.Announce(announcement, IPAddress.Loopback));
        Assert.Equal(ServerProducts.Workspace, Assert.Single(pending.All()).Product);
    }

    [Fact]
    public async Task The_screens_calls_are_relayed_for_the_roles_they_need_and_an_administrator_is_named_there()
    {
        Assert.Equal("orders", (string)JsonNode.Parse(await (await Send(HttpMethod.Get, Relay("api/v1/projects"), viewer)).Content.ReadAsStringAsync())!["projects"]![0]!["id"]!);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, Relay("api/v1/projects/orders/workspaces"), viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, Relay("api/v1/projects/orders/workspaces/ada-draft/events"), viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Send(HttpMethod.Post, Relay("api/v1/projects"), admin, """{"id":"made"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Send(HttpMethod.Post, Relay("api/v1/projects/orders/workspaces"), admin, """{"name":"draft"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, Relay("api/v1/projects/orders/workspaces/ada-draft"), admin)).StatusCode);

        Assert.Contains("POST /api/v1/projects/orders/workspaces by Admin person", reached);
    }

    [Fact]
    public async Task A_viewer_is_refused_at_the_relay_for_what_needs_more_and_the_server_is_not_asked()
    {
        var project = await Send(HttpMethod.Post, Relay("api/v1/projects"), viewer, """{"id":"x"}""");
        Assert.Equal(HttpStatusCode.Forbidden, project.StatusCode);
        Assert.Contains("admin role", await project.Content.ReadAsStringAsync());

        Assert.Empty(reached);
    }

    [Fact]
    public async Task A_call_the_server_answers_through_its_operations_reaches_it_and_the_server_refuses_it()
    {
        // the relay passes the call on unjudged: the server's operation decides, and refuses with its own sentence
        var made = await Send(HttpMethod.Post, Relay("api/v1/projects/orders/workspaces"), viewer, """{"name":"draft"}""");
        Assert.Equal(HttpStatusCode.Forbidden, made.StatusCode);
        Assert.Equal("This needs the author role.", (string)JsonNode.Parse(await made.Content.ReadAsStringAsync())!["error"]!);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Delete, Relay("api/v1/projects/orders/workspaces/ada-draft"), viewer)).StatusCode);

        Assert.Equal(["POST /api/v1/projects/orders/workspaces by Viewer person", "DELETE /api/v1/projects/orders/workspaces/ada-draft by Viewer person"], reached);
        Assert.True(ServerProducts.ServerDecides("dbdatakit-workspace", "PUT", "api/v1/projects/orders/workspaces/ada-draft/files/views/orders.yaml"));
        Assert.False(ServerProducts.ServerDecides("dbdatakit-workspace", "POST", "api/v1/projects/orders/workspaces/ada-draft/merge"));
        Assert.False(ServerProducts.ServerDecides("dbdatakit-runner", "GET", "api/v1/projects/orders/workspaces"));
        Assert.All(ServerProducts.WorkspaceOperationRoutes, r => Assert.Contains((r.Method, r.Route), ServerProducts.WorkspaceRoutes.Select(w => (w.Method, w.Route))));
    }

    [Fact]
    public async Task What_the_server_lets_the_console_grant_limits_an_administrator_there()
    {
        await app.Services.GetRequiredService<ConsoleInstances>().PairAsync(server.Url, server.NewCodeWith(ServerRole.Viewer), "Workspaces", default);

        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Post, Relay("api/v1/projects"), admin, """{"id":"made"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, Relay("api/v1/projects"), admin)).StatusCode);
        Assert.DoesNotContain(reached, r => r.StartsWith("POST", StringComparison.Ordinal));
    }

    /// <summary>Every route of the table, each with the role it needs; the person's own role is the second item (what an administrator and a viewer hold here).</summary>
    public static TheoryData<string, string, string, int> Routes => new()
    {
        { "GET", "api/v1/projects/orders/workspaces/ada-draft/files", "viewer", 200 },
        { "GET", "api/v1/projects/orders/workspaces/ada-draft/files/views/orders.yaml", "viewer", 200 },
        { "PUT", "api/v1/projects/orders/workspaces/ada-draft/files/views/orders.yaml", "author", 200 },
        { "DELETE", "api/v1/projects/orders/workspaces/ada-draft/files/views/orders.yaml", "author", 204 },
        { "POST", "api/v1/projects/orders/workspaces/ada-draft/move", "author", 200 },
        { "GET", "api/v1/projects/orders/workspaces/ada-draft/changes", "viewer", 200 },
        { "GET", "api/v1/projects/orders/workspaces/ada-draft/history", "viewer", 200 },
        { "POST", "api/v1/projects/orders/workspaces/ada-draft/commit", "author", 200 },
        { "POST", "api/v1/projects/orders/workspaces/ada-draft/push", "author", 200 },
        { "POST", "api/v1/projects/orders/workspaces/ada-draft/merge", "approver", 200 },
        { "GET", "api/v1/app-build", "viewer", 200 },
        { "POST", "api/v1/projects/orders/workspaces/ada-draft/builds", "author", 202 },
        { "GET", "api/v1/projects/orders/workspaces/ada-draft/builds", "viewer", 200 },
        { "GET", "api/v1/projects/orders/workspaces/ada-draft/builds/" + Build, "viewer", 200 },
        { "GET", "api/v1/projects/orders/workspaces/ada-draft/builds/" + Build + "/preview", "viewer", 200 },
        { "GET", "api/v1/projects/orders/workspaces/ada-draft/builds/" + Build + "/preview/main.js", "viewer", 200 },
        { "POST", "api/v1/projects/orders/workspaces/ada-draft/store-sample", "viewer", 200 },
        { "POST", "api/v1/projects/orders/workspaces/ada-draft/sync-sample", "viewer", 200 },
        { "GET", "api/v1/outbound", "viewer", 200 },
        { "POST", "api/v1/outbound/check", "admin", 200 },
        { "PUT", "api/v1/outbound", "admin", 200 },
    };

    [Theory]
    [MemberData(nameof(Routes))]
    public async Task Each_route_of_a_draft_passes_for_the_role_it_needs_and_a_viewer_is_refused_at_the_relay_or_by_the_operation_on_the_server(string method, string path, string needed, int ok)
    {
        var body = method is "PUT" or "POST" ? "{}" : null;

        var allowed = await Send(new HttpMethod(method), Relay(path), admin, body);
        Assert.Equal(ok, (int)allowed.StatusCode);
        Assert.Contains(reached, r => r.StartsWith(method + " /" + path, StringComparison.Ordinal) && r.EndsWith("by Admin person", StringComparison.Ordinal));

        var calls = reached.Count;
        var viewed = await Send(new HttpMethod(method), Relay(path), viewer, body);
        if (needed == "viewer") Assert.Equal(ok, (int)viewed.StatusCode);
        else
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewed.StatusCode);
            Assert.Equal($"This needs the {needed} role.", (string)JsonNode.Parse(await viewed.Content.ReadAsStringAsync())!["error"]!);
            // refused at the relay, the server not asked; a call the server answers through its operations reaches it, and the server refuses it
            Assert.Equal(calls + (ServerProducts.ServerDecides("dbdatakit-workspace", method, path) ? 1 : 0), reached.Count);
        }
    }

    [Fact]
    public async Task A_preview_reaches_the_browser_with_the_policy_the_server_gave_it()
    {
        var response = await Send(HttpMethod.Get, Relay("api/v1/projects/orders/workspaces/ada-draft/builds/" + Build + "/preview/"), viewer);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("connect-src 'none'", string.Join(' ', response.Headers.GetValues("Content-Security-Policy")));
        Assert.Contains("sandbox allow-scripts", string.Join(' ', response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task A_file_name_with_characters_of_a_web_address_reaches_the_server_as_it_is()
    {
        var name = "views/a b#c?d%e.yaml";
        var response = await Send(HttpMethod.Get, Relay("api/v1/projects/orders/workspaces/ada-draft/files/" + string.Join('/', name.Split('/').Select(Uri.EscapeDataString))), viewer);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(name, (string)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["path"]!);
    }

    [Theory]
    [InlineData("GET", "api/v1/projects/orders/workspaces/ada-draft/files/../../publisher-keys")]
    [InlineData("GET", "api/v1/projects/orders/workspaces/ada-draft/files/%2e%2e/%2e%2e/%2e%2e/publisher-keys")]
    public async Task A_file_path_cannot_climb_out_of_the_route_at_the_relay(string method, string path)
    {
        var response = await Send(new HttpMethod(method), Relay(path), admin, method == "PUT" ? "{}" : null);

        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.NotFound, response.StatusCode.ToString());
        Assert.Empty(reached);
    }

    [Theory]
    [InlineData("DELETE", "api/v1/projects/orders")]
    [InlineData("PUT", "api/v1/projects/orders/workspaces/ada-draft/builds/" + Build + "/preview/main.js")]      // a preview is read only
    [InlineData("POST", "api/v1/projects/orders/workspaces/ada-draft/builds/" + Build + "/preview")]
    [InlineData("DELETE", "api/v1/projects/orders/workspaces/ada-draft/builds/" + Build)]
    [InlineData("PUT", "api/v1/projects/orders/workspaces/ada-draft/builds/" + Build)]
    [InlineData("GET", "api/v1/projects/orders/workspaces/ada-draft/builds/not-a-build")]
    [InlineData("GET", "api/v1/projects/orders/workspaces/ada-draft/builds/" + Build + "/publish")]
    [InlineData("GET", "api/v1/projects/orders/workspaces/ada-draft/builds/" + Build + "/result")]
    // the routes the Workspace server no longer has (it answers 410 naming the console's call): the relay does not pass them
    [InlineData("POST", "api/v1/projects/orders/workspaces/ada-draft/builds/" + Build + "/publish")]
    [InlineData("POST", "api/v1/projects/orders/workspaces/ada-draft/builds/" + Build + "/run")]
    [InlineData("POST", "api/v1/projects/orders/workspaces/ada-draft/builds/" + Build + "/contract")]
    [InlineData("POST", "api/v1/projects/orders/workspaces/ada-draft/catalog/refresh")]
    [InlineData("GET", "api/v1/publish-targets")]
    [InlineData("GET", "api/v1/publisher-keys")]
    [InlineData("POST", "api/v1/publisher-keys/edge/pair")]
    [InlineData("PUT", "api/v1/projects/orders/workspaces")]
    [InlineData("POST", "api/v1/projects/orders/workspaces/ada-draft/files/x.yaml")]
    [InlineData("PATCH", "api/v1/projects/orders/workspaces/ada-draft/commit")]
    [InlineData("DELETE", "api/v1/projects/orders/workspaces/ada-draft/merge")]
    [InlineData("GET", "api/v1/projects/orders/workspaces/ada-draft/move")]
    [InlineData("POST", "api/v1/projects/orders/workspaces/ada-draft/build")]
    [InlineData("GET", "hubs/echo")]
    public async Task Only_the_calls_in_the_table_are_relayed_even_for_an_administrator(string method, string path)
    {
        var response = await Send(new HttpMethod(method), Relay(path), admin, method is "PUT" or "POST" ? "{}" : null);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Empty(reached);   // the server was never asked
    }

    [Fact]
    public async Task A_call_the_workspace_server_no_longer_has_is_refused_at_the_relay_naming_the_consoles_own_calls()
    {
        var response = await Send(HttpMethod.Post, Relay("api/v1/projects/orders/workspaces/ada-draft/builds/" + Build + "/publish"), admin, "{}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("POST /api/deploys", (string)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["error"]!);
        Assert.Empty(reached);
    }

    [Fact]
    public void The_table_names_each_route_with_its_method_and_role_and_the_project_it_is_in()
    {
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "GET", "api/v1/projects"));
        Assert.Equal(ServerRole.Admin, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/projects/"));
        Assert.Equal(ServerRole.Author, ServerProducts.RoleNeeded("dbdatakit-workspace", "post", "api/v1/projects/orders/workspaces?x=1"));
        Assert.Equal(ServerRole.Author, ServerProducts.RoleNeeded("dbdatakit-workspace", "DELETE", "api/v1/projects/orders/workspaces/ada-draft"));
        Assert.Equal("orders", ServerProducts.ProjectOf("dbdatakit-workspace", "GET", "api/v1/projects/orders/workspaces/ada-draft/events"));
        Assert.Null(ServerProducts.ProjectOf("dbdatakit-workspace", "GET", "api/v1/projects"));
        Assert.Equal(ServerRole.Approver, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/projects/orders/workspaces/ada-draft/merge"));
        Assert.Equal(ServerRole.Author, ServerProducts.RoleNeeded("dbdatakit-workspace", "PUT", "api/v1/projects/orders/workspaces/ada-draft/files/views/orders.yaml"));
        Assert.Equal("orders", ServerProducts.ProjectOf("dbdatakit-workspace", "GET", "api/v1/projects/orders/workspaces/ada-draft/builds/" + Build + "/preview/x.js"));
        Assert.Null(ServerProducts.RoleNeeded("dbdatakit-workspace", "GET", "api/v1/projects/orders/workspaces/a/b/events"));
        Assert.Null(ServerProducts.RoleNeeded("dbdatakit-runner", "GET", "api/v1/projects"));      // another product's table is its own
        Assert.True(ServerProducts.Relayable("dbdatabuild", "DELETE", "api/v1/projects/x"));   // a product with no table is not limited
        // every route of the table is a call a screen makes: the list is the whole of what passes
        Assert.Equal(59, ServerProducts.WorkspaceRoutes.Count);
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/projects/orders/workspaces/ada-draft/seeds"));
        // the sync Designer's questions: reading them is the viewer's, Create mappings the author's
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "GET", "api/v1/projects/orders/workspaces/ada-draft/sync/script-slots"));
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/projects/orders/workspaces/ada-draft/sync/capabilities"));
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/projects/orders/workspaces/ada-draft/sync/inferred-columns"));
        Assert.Equal(ServerRole.Author, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/projects/orders/workspaces/ada-draft/sync/bulk-create"));
        Assert.Null(ServerProducts.RoleNeeded("dbdatakit-workspace", "GET", "api/v1/projects/orders/workspaces/ada-draft/sync/connections"));   // no metadata route: the browser reads catalog-cache.yaml
        // a Sync draft's libraries, drivers and lineage: reading them is the viewer's, installing and removing the author's
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "GET", "api/v1/projects/orders/workspaces/ada-draft/sync/libraries"));
        Assert.Equal(ServerRole.Author, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/projects/orders/workspaces/ada-draft/sync/libraries/install"));
        Assert.Equal(ServerRole.Author, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/projects/orders/workspaces/ada-draft/sync/drivers/uninstall"));
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/projects/orders/workspaces/ada-draft/sync/lineage"));
        // what a build holds to send and each file by hash: read by the console's deploy, as the person, with the viewer role
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "GET", "api/v1/projects/orders/workspaces/ada-draft/builds/" + Build + "/contents"));
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "GET", "api/v1/projects/orders/workspaces/ada-draft/builds/" + Build + "/files/" + new string('a', 64)));
        // the Workspace server's own publish, run, contract and catalog calls are gone: the console makes them itself (/api/deploys, /api/workspace-catalog)
        foreach (var gone in new[] { "/publish", "/run", "/binding-test", "/contract", "/preview-data" })
            Assert.Null(ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/projects/orders/workspaces/ada-draft/builds/" + Build + gone));
        Assert.Null(ServerProducts.RoleNeeded("dbdatakit-workspace", "GET", "api/v1/publisher-keys"));
        Assert.All(ServerProducts.WorkspaceRoutes, r => Assert.True(ServerProducts.Relayable("dbdatakit-workspace", r.Method, r.Route.Replace("{p}", "orders").Replace("{id}", "ada-draft").Replace("{b}", Build).Replace("{sha}", "abc1234").Replace("{name}", "edge").Replace("{path}", "views/orders.yaml"))));
    }
}
