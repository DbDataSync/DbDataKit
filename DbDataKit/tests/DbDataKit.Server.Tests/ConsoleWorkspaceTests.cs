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
        admin = Session(ConsoleRole.Admin);
        await server.JoinAsync(app, ServerRole.Admin | ServerRole.Author | ServerRole.Approver, "Workspaces");
        viewer = Session(ConsoleRole.Viewer);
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
    private void Map(WebApplication workspace)
    {
        IResult Needs(HttpContext context, ServerRole role, Func<IResult> then)
        {
            reached.Enqueue($"{context.Request.Method} {context.Request.Path} by {context.ManagementToken().SubjectName}");
            return ManagementAuthorization.Authorize(context.ManagementToken(), role).Allowed ? then() : Results.Json(new { error = $"This needs the {role.ToString().ToLowerInvariant()} role." }, statusCode: 403);
        }

        workspace.MapGet("/api/v1/workspaces", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { projects = new[] { new { id = "orders", kind = "app", title = "Orders", workspaces = 1 } } })));
        workspace.MapPost("/api/v1/workspaces", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { id = "made" }, statusCode: 201)));
        workspace.MapGet("/api/v1/workspaces/{project}/drafts", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { workspaces = Array.Empty<object>() })));
        workspace.MapPost("/api/v1/workspaces/{project}/drafts", (HttpContext c) => Needs(c, ServerRole.Author, () => Results.Json(new { id = "ada-draft" }, statusCode: 201)));
        workspace.MapDelete("/api/v1/workspaces/{project}/drafts/{id}", (HttpContext c) => Needs(c, ServerRole.Author, () => Results.NoContent()));
        workspace.MapGet("/api/v1/workspaces/{project}/drafts/{id}/events", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { events = Array.Empty<object>() })));
        // the files of a draft and the git steps (plan 22a GP35a), each with the server's own role rule and each recording the path it was called with
        workspace.MapGet("/api/v1/workspaces/{project}/drafts/{id}/files", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { files = Array.Empty<object>() })));
        workspace.MapGet("/api/v1/workspaces/{project}/drafts/{id}/files/{**path}", (string path, HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { path })));
        workspace.MapPut("/api/v1/workspaces/{project}/drafts/{id}/files/{**path}", (string path, HttpContext c) => Needs(c, ServerRole.Author, () => Results.Json(new { path })));
        workspace.MapDelete("/api/v1/workspaces/{project}/drafts/{id}/files/{**path}", (HttpContext c) => Needs(c, ServerRole.Author, () => Results.NoContent()));
        workspace.MapPost("/api/v1/workspaces/{project}/drafts/{id}/move", (HttpContext c) => Needs(c, ServerRole.Author, () => Results.Ok()));
        workspace.MapPost("/api/v1/workspaces/{project}/drafts/{id}/projects/{name}/recordings", (HttpContext c) => Needs(c, ServerRole.Author, () => Results.Ok()));
        workspace.MapGet("/api/v1/workspaces/{project}/drafts/{id}/changes", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Ok()));
        workspace.MapGet("/api/v1/workspaces/{project}/drafts/{id}/history", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Ok()));
        workspace.MapPost("/api/v1/workspaces/{project}/drafts/{id}/commit", (HttpContext c) => Needs(c, ServerRole.Author, () => Results.Ok()));
        workspace.MapPost("/api/v1/workspaces/{project}/drafts/{id}/push", (HttpContext c) => Needs(c, ServerRole.Author, () => Results.Ok()));
        workspace.MapPost("/api/v1/workspaces/{project}/drafts/{id}/merge", (HttpContext c) => Needs(c, ServerRole.Approver, () => Results.Ok()));
        // builds and previews (plan 22a GP35b), each with the server's own role rule
        workspace.MapGet("/api/v1/app-build", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { ready = true })));
        workspace.MapPost("/api/v1/workspaces/{project}/drafts/{id}/projects/{name}/builds", (HttpContext c) => Needs(c, ServerRole.Author, () => Results.Json(new { id = Build }, statusCode: 202)));
        workspace.MapGet("/api/v1/workspaces/{project}/drafts/{id}/projects/{name}/builds", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { builds = Array.Empty<object>() })));
        workspace.MapGet("/api/v1/workspaces/{project}/drafts/{id}/projects/{name}/builds/{build}", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { build = new { id = Build } })));
        workspace.MapGet("/api/v1/workspaces/{project}/drafts/{id}/projects/{name}/builds/{build}/preview", (HttpContext c) => Needs(c, ServerRole.Viewer, () => PreviewPage()));
        workspace.MapGet("/api/v1/workspaces/{project}/drafts/{id}/projects/{name}/builds/{build}/preview/{**path}", (HttpContext c) => Needs(c, ServerRole.Viewer, () => PreviewPage()));
        // a store draft's sample rows (the Sample tab) and the outbound list of the server's group (the Workspaces page)
        workspace.MapPost("/api/v1/workspaces/{project}/drafts/{id}/projects/{name}/store-sample", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { ok = true, seed = 1, scale = 100, entities = Array.Empty<object>() })));
        workspace.MapPost("/api/v1/workspaces/{project}/drafts/{id}/projects/{name}/sync-sample", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { ok = true, seed = 1, scale = 100, replication = "orders", tables = Array.Empty<object>() })));
        workspace.MapGet("/api/v1/outbound", (HttpContext c) => Needs(c, ServerRole.Viewer, () => Results.Json(new { restricted = false, entries = (string[]?)null })));
        workspace.MapPost("/api/v1/outbound/check", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { cut_off = Array.Empty<object>() })));
        workspace.MapPut("/api/v1/outbound", (HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { restricted = false, entries = (string[]?)null })));
        // the detail of one of its failures by id (an administrator's)
        workspace.MapGet("/api/v1/failures/{id}", (string id, HttpContext c) => Needs(c, ServerRole.Admin, () => Results.Json(new { id, words = "The service could not complete the request.", engine_message = "column \"regoin\" does not exist" })));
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

    private string Session(ConsoleRole role) =>
        TestPeople.Session(app.Services, role + " person", role);

    private Task<HttpResponseMessage> Send(HttpMethod method, string path, string session, string? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return http.SendAsync(request);
    }

    private static string Relay(string path) => $"/relay/{Id}/{path}";

    [Fact]
    public async Task A_workspace_server_is_listed_with_its_product()
    {
        var row = Assert.Single(JsonNode.Parse(await (await Send(HttpMethod.Get, "/api/instances", admin)).Content.ReadAsStringAsync())!.AsArray())!;
        Assert.Equal("dbdatakit-workspace", (string)row["product"]!);
        Assert.True((bool)row["reachable"]!);
    }

    [Fact]
    public async Task The_screens_calls_are_relayed_for_the_roles_they_need_and_an_administrator_is_named_there()
    {
        Assert.Equal("orders", (string)JsonNode.Parse(await (await Send(HttpMethod.Get, Relay("api/v1/workspaces"), viewer)).Content.ReadAsStringAsync())!["projects"]![0]!["id"]!);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, Relay("api/v1/workspaces/orders/drafts"), viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, Relay("api/v1/workspaces/orders/drafts/ada-draft/events"), viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Send(HttpMethod.Post, Relay("api/v1/workspaces"), admin, """{"id":"made"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Send(HttpMethod.Post, Relay("api/v1/workspaces/orders/drafts"), admin, """{"name":"draft"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Send(HttpMethod.Delete, Relay("api/v1/workspaces/orders/drafts/ada-draft"), admin)).StatusCode);

        Assert.Contains("POST /api/v1/workspaces/orders/drafts by Admin person", reached);
    }

    [Fact]
    public async Task An_administrator_reads_a_failure_of_the_server_by_its_id_through_the_relay_and_a_viewer_is_refused_there()
    {
        var detail = JsonNode.Parse(await (await Send(HttpMethod.Get, Relay("api/v1/failures/3f9c2a7d41e0b865"), admin)).Content.ReadAsStringAsync())!;
        Assert.Equal("3f9c2a7d41e0b865", (string)detail["id"]!);
        Assert.Contains("regoin", (string)detail["engine_message"]!, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Get, Relay("api/v1/failures/3f9c2a7d41e0b865"), viewer)).StatusCode);
        Assert.Equal(["GET /api/v1/failures/3f9c2a7d41e0b865 by Admin person"], reached);
    }

    [Fact]
    public async Task A_viewer_is_refused_at_the_relay_for_what_needs_more_and_the_server_is_not_asked()
    {
        var project = await Send(HttpMethod.Post, Relay("api/v1/workspaces"), viewer, """{"id":"x"}""");
        Assert.Equal(HttpStatusCode.Forbidden, project.StatusCode);
        Assert.Contains("admin role", await project.Content.ReadAsStringAsync());

        Assert.Empty(reached);
    }

    [Fact]
    public async Task A_call_the_server_answers_through_its_operations_reaches_it_and_the_server_refuses_it()
    {
        // the relay passes the call on unjudged: the server's operation decides, and refuses with its own sentence
        var made = await Send(HttpMethod.Post, Relay("api/v1/workspaces/orders/drafts"), viewer, """{"name":"draft"}""");
        Assert.Equal(HttpStatusCode.Forbidden, made.StatusCode);
        Assert.Equal("This needs the author role.", (string)JsonNode.Parse(await made.Content.ReadAsStringAsync())!["error"]!);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Delete, Relay("api/v1/workspaces/orders/drafts/ada-draft"), viewer)).StatusCode);

        Assert.Equal(["POST /api/v1/workspaces/orders/drafts by Viewer person", "DELETE /api/v1/workspaces/orders/drafts/ada-draft by Viewer person"], reached);
        Assert.True(ServerProducts.ServerDecides("dbdatakit-workspace", "PUT", "api/v1/workspaces/orders/drafts/ada-draft/files/views/orders.yaml"));
        Assert.False(ServerProducts.ServerDecides("dbdatakit-workspace", "POST", "api/v1/workspaces/orders/drafts/ada-draft/merge"));
        Assert.False(ServerProducts.ServerDecides("dbdatakit-runner", "GET", "api/v1/workspaces/orders/drafts"));
        Assert.All(ServerProducts.WorkspaceOperationRoutes, r => Assert.Contains((r.Method, r.Route), ServerProducts.WorkspaceRoutes.Select(w => (w.Method, w.Route))));
    }

    [Fact]
    public async Task What_the_server_lets_the_console_grant_limits_an_administrator_there()
    {
        await server.JoinAsync(app, ServerRole.Viewer, "Workspaces");

        Assert.Equal(HttpStatusCode.Forbidden, (await Send(HttpMethod.Post, Relay("api/v1/workspaces"), admin, """{"id":"made"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send(HttpMethod.Get, Relay("api/v1/workspaces"), admin)).StatusCode);
        Assert.DoesNotContain(reached, r => r.StartsWith("POST", StringComparison.Ordinal));
    }

    /// <summary>Every route of the table, each with the role it needs; the person's own role is the second item (what an administrator and a viewer hold here).</summary>
    public static TheoryData<string, string, string, int> Routes => new()
    {
        { "GET", "api/v1/workspaces/orders/drafts/ada-draft/files", "viewer", 200 },
        { "GET", "api/v1/workspaces/orders/drafts/ada-draft/files/views/orders.yaml", "viewer", 200 },
        { "PUT", "api/v1/workspaces/orders/drafts/ada-draft/files/views/orders.yaml", "author", 200 },
        { "DELETE", "api/v1/workspaces/orders/drafts/ada-draft/files/views/orders.yaml", "author", 204 },
        { "POST", "api/v1/workspaces/orders/drafts/ada-draft/move", "author", 200 },
        { "GET", "api/v1/workspaces/orders/drafts/ada-draft/changes", "viewer", 200 },
        { "GET", "api/v1/workspaces/orders/drafts/ada-draft/history", "viewer", 200 },
        { "POST", "api/v1/workspaces/orders/drafts/ada-draft/commit", "author", 200 },
        { "POST", "api/v1/workspaces/orders/drafts/ada-draft/push", "author", 200 },
        { "POST", "api/v1/workspaces/orders/drafts/ada-draft/merge", "approver", 200 },
        { "GET", "api/v1/app-build", "viewer", 200 },
        { "POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds", "author", 202 },
        { "GET", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds", "viewer", 200 },
        { "GET", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds/" + Build, "viewer", 200 },
        { "GET", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds/" + Build + "/preview", "viewer", 200 },
        { "GET", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds/" + Build + "/preview/main.js", "viewer", 200 },
        { "POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/store-sample", "viewer", 200 },
        { "POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/sync-sample", "viewer", 200 },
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
        var response = await Send(HttpMethod.Get, Relay("api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds/" + Build + "/preview/"), viewer);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("connect-src 'none'", string.Join(' ', response.Headers.GetValues("Content-Security-Policy")));
        Assert.Contains("sandbox allow-scripts", string.Join(' ', response.Headers.GetValues("Content-Security-Policy")));
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
    }

    [Fact]
    public async Task A_file_name_with_characters_of_a_web_address_reaches_the_server_as_it_is()
    {
        var name = "views/a b#c?d%e.yaml";
        var response = await Send(HttpMethod.Get, Relay("api/v1/workspaces/orders/drafts/ada-draft/files/" + string.Join('/', name.Split('/').Select(Uri.EscapeDataString))), viewer);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(name, (string)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["path"]!);
    }

    [Theory]
    [InlineData("GET", "api/v1/workspaces/orders/drafts/ada-draft/files/../../publisher-keys")]
    [InlineData("GET", "api/v1/workspaces/orders/drafts/ada-draft/files/%2e%2e/%2e%2e/%2e%2e/publisher-keys")]
    public async Task A_file_path_cannot_climb_out_of_the_route_at_the_relay(string method, string path)
    {
        var response = await Send(new HttpMethod(method), Relay(path), admin, method == "PUT" ? "{}" : null);

        Assert.True(response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Forbidden or HttpStatusCode.NotFound, response.StatusCode.ToString());
        Assert.Empty(reached);
    }

    [Theory]
    [InlineData("DELETE", "api/v1/workspaces/orders/projects/orders")]
    [InlineData("PUT", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds/" + Build + "/preview/main.js")]      // a preview is read only
    [InlineData("POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds/" + Build + "/preview")]
    [InlineData("DELETE", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds/" + Build)]
    [InlineData("PUT", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds/" + Build)]
    [InlineData("GET", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds/not-a-build")]
    [InlineData("GET", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds/" + Build + "/publish")]
    [InlineData("GET", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds/" + Build + "/result")]
    // routes the Workspace server does not have: the relay does not pass them
    [InlineData("POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds/" + Build + "/publish")]
    [InlineData("POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds/" + Build + "/run")]
    [InlineData("POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds/" + Build + "/contract")]
    [InlineData("POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/catalog/refresh")]
    [InlineData("GET", "api/v1/publish-targets")]
    [InlineData("GET", "api/v1/publisher-keys")]
    [InlineData("POST", "api/v1/publisher-keys/edge/pair")]
    [InlineData("PUT", "api/v1/workspaces/orders/drafts")]
    [InlineData("POST", "api/v1/workspaces/orders/drafts/ada-draft/files/x.yaml")]
    [InlineData("PATCH", "api/v1/workspaces/orders/drafts/ada-draft/commit")]
    [InlineData("DELETE", "api/v1/workspaces/orders/drafts/ada-draft/merge")]
    [InlineData("GET", "api/v1/workspaces/orders/drafts/ada-draft/move")]
    [InlineData("POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/build")]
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
        var response = await Send(HttpMethod.Post, Relay("api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds/" + Build + "/publish"), admin, "{}");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Contains("POST /api/deploys", (string)JsonNode.Parse(await response.Content.ReadAsStringAsync())!["error"]!);
        Assert.Empty(reached);
    }

    [Fact]
    public void The_table_names_each_route_with_its_method_and_role_and_the_workspace_it_is_in()
    {
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "GET", "api/v1/workspaces"));
        Assert.Equal(ServerRole.Admin, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/workspaces/"));
        Assert.Equal(ServerRole.Author, ServerProducts.RoleNeeded("dbdatakit-workspace", "post", "api/v1/workspaces/orders/drafts?x=1"));
        Assert.Equal(ServerRole.Author, ServerProducts.RoleNeeded("dbdatakit-workspace", "DELETE", "api/v1/workspaces/orders/drafts/ada-draft"));
        Assert.Equal("orders", ServerProducts.WorkspaceOf("dbdatakit-workspace", "GET", "api/v1/workspaces/orders/drafts/ada-draft/events"));
        Assert.Null(ServerProducts.WorkspaceOf("dbdatakit-workspace", "GET", "api/v1/workspaces"));
        Assert.Equal(ServerRole.Approver, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/workspaces/orders/drafts/ada-draft/merge"));
        Assert.Equal(ServerRole.Author, ServerProducts.RoleNeeded("dbdatakit-workspace", "PUT", "api/v1/workspaces/orders/drafts/ada-draft/files/views/orders.yaml"));
        Assert.Equal("orders", ServerProducts.WorkspaceOf("dbdatakit-workspace", "GET", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds/" + Build + "/preview/x.js"));
        Assert.Null(ServerProducts.RoleNeeded("dbdatakit-workspace", "GET", "api/v1/workspaces/orders/drafts/a/projects/orders/b/events"));
        Assert.Null(ServerProducts.RoleNeeded("dbdatakit-runner", "GET", "api/v1/workspaces"));      // another product's table is its own
        Assert.True(ServerProducts.Relayable("dbdatabuild", "DELETE", "api/v1/workspaces/x/projects/x"));   // a product with no table is not limited
        // every route of the table is a call a screen makes: the list is the whole of what passes
        Assert.Equal(80, ServerProducts.WorkspaceRoutes.Count);
        Assert.Equal(ServerRole.Admin, ServerProducts.RoleNeeded("dbdatakit-workspace", "DELETE", "api/v1/workspaces/sales/projects/portal"));
        // a project's git remote: given by an administrator, fetched by anyone who reads the project; a draft updated from it by its author
        Assert.Equal(ServerRole.Admin, ServerProducts.RoleNeeded("dbdatakit-workspace", "PUT", "api/v1/workspaces/orders/remote"));
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/workspaces/orders/fetch"));
        Assert.Equal(ServerRole.Author, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/workspaces/orders/drafts/ada-draft/pull"));
        Assert.Equal(ServerRole.Author, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/workspaces/orders/drafts/ada-draft/pull/abort"));
        // a Build draft's support matrix and a model's query columns are read only
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "GET", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/matrix"));
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/model-columns"));
        // an agent draft's scripted conversations and knowledge preview change nothing, so they are a viewer's
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/conversations/test"));
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/knowledge/preview"));
        // a Runner's recording of a run added to a draft's tests is the author's, as a file write is
        Assert.Equal(ServerRole.Author, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/recordings"));
        Assert.Equal(ServerRole.Admin, ServerProducts.RoleNeeded("dbdatakit-workspace", "GET", "api/v1/failures/3f9c2a7d41e0b865"));
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/seeds"));
        // the sync Designer's questions: reading them is the viewer's, Create mappings the author's
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "GET", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/sync/script-slots"));
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/sync/capabilities"));
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/sync/inferred-columns"));
        Assert.Equal(ServerRole.Author, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/sync/bulk-create"));
        Assert.Null(ServerProducts.RoleNeeded("dbdatakit-workspace", "GET", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/sync/connections"));   // no metadata route: the browser reads catalog-cache.yaml
        // a Sync draft's libraries, drivers and lineage: reading them is the viewer's, installing and removing the author's
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "GET", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/sync/libraries"));
        Assert.Equal(ServerRole.Author, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/sync/libraries/install"));
        Assert.Equal(ServerRole.Author, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/sync/drivers/uninstall"));
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/sync/lineage"));
        // what a build holds to send and each file by hash: read by the console's deploy, as the person, with the viewer role
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "GET", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds/" + Build + "/contents"));
        Assert.Equal(ServerRole.Viewer, ServerProducts.RoleNeeded("dbdatakit-workspace", "GET", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds/" + Build + "/files/" + new string('a', 64)));
        // the Workspace server's own publish, run, contract and catalog calls are gone: the console makes them itself (/api/deploys, /api/workspace-catalog)
        foreach (var gone in new[] { "/publish", "/run", "/binding-test", "/contract", "/preview-data" })
            Assert.Null(ServerProducts.RoleNeeded("dbdatakit-workspace", "POST", "api/v1/workspaces/orders/drafts/ada-draft/projects/orders/builds/" + Build + gone));
        Assert.Null(ServerProducts.RoleNeeded("dbdatakit-workspace", "GET", "api/v1/publisher-keys"));
        Assert.All(ServerProducts.WorkspaceRoutes, r => Assert.True(ServerProducts.Relayable("dbdatakit-workspace", r.Method, r.Route.Replace("{w}", "orders").Replace("{p}", "orders").Replace("{d}", "ada-draft").Replace("{id}", "ada-draft").Replace("{b}", Build).Replace("{sha}", "abc1234").Replace("{name}", "edge").Replace("{path}", "views/orders.yaml"))));
    }
}
