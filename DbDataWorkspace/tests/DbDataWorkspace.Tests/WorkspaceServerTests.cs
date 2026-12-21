using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Web.Trust;
using DbDataWorkspace.Server;

namespace DbDataWorkspace.Tests;

/// <summary>The DbDataWorkspace server (plan 22a, GP31): a real HTTPS server in a directory of its own, paired the way a console pairs, reporting who it is and that it is well; its command line is the suite's grammar.</summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceServerTests : IAsyncLifetime
{
    private WorkspaceHarness server = null!;

    public async ValueTask InitializeAsync() => server = await WorkspaceHarness.StartAsync();

    public async ValueTask DisposeAsync() => await server.DisposeAsync();

    [Fact]
    public async Task A_console_pairs_with_the_server_and_is_told_who_it_is()
    {
        var (response, info) = await server.Send("ada", ServerRole.Viewer, HttpMethod.Get, "/api/v1/info");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("dbdatakit-workspace", (string)info!["product"]!);
        Assert.Equal(WorkspaceServer.Version, (string)info["version"]!);
        Assert.Equal(server.Paired.InstanceId, (string)info["instance_id"]!);
        Assert.StartsWith("workspace-", server.Paired.InstanceId);
    }

    [Fact]
    public void The_instance_id_is_the_same_after_a_restart_because_it_is_kept_in_the_state_database()
    {
        var first = WorkspaceServer.InstanceId(server.Directory);
        Assert.Equal(first, WorkspaceServer.InstanceId(server.Directory));
        Assert.Equal(server.Paired.InstanceId, first);
        Assert.False(File.Exists(Path.Combine(server.Directory, WorkspaceState.FileName)));   // a server engine keeps nothing in the directory
    }

    [Fact]
    public async Task Health_and_version_answer_without_a_token_and_everything_else_needs_one()
    {
        async Task<HttpStatusCode> Get(string path, string? token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (token is not null) request.Headers.TryAddWithoutValidation(ManagementAuthentication.TokenHeader, token);
            return (await server.Http.SendAsync(request)).StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await Get("/health/live", null));
        using (var version = await server.Http.GetAsync("/version")) Assert.Equal("dbdatakit-workspace", (string)JsonNode.Parse(await version.Content.ReadAsStringAsync())!["product"]!);
        Assert.Equal(HttpStatusCode.Unauthorized, await Get("/api/v1/projects", null));
        Assert.Equal(HttpStatusCode.Unauthorized, await Get("/api/v1/projects", "garbage"));
        Assert.NotEmpty(server.Log);
        // a token for another server is no use here
        var elsewhere = server.Console.Issuer().Issue(new ConsoleTokenRequest("someone-else", "ada", "Ada", ServerRole.Viewer));
        Assert.Equal(HttpStatusCode.Unauthorized, await Get("/api/v1/projects", elsewhere));
    }

    [Fact]
    public async Task The_certificate_route_describes_the_certificate_the_server_presents_and_wants_a_token()
    {
        using (var anonymous = await server.Http.GetAsync("/api/v1/certificate")) Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        var (response, certificate) = await server.Send("ada", ServerRole.Viewer, HttpMethod.Get, "/api/v1/certificate");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True((bool)certificate!["present"]!);
        Assert.Equal(WorkspaceServer.Certificate(server.Directory).Thumbprint, (string)certificate["thumbprint"]!);
        Assert.True((int)certificate["days_left"]! > 30);
        Assert.DoesNotContain("PRIVATE", certificate.ToJsonString());
    }

    [Fact]
    public async Task The_recovery_report_names_the_projects_and_the_state_for_an_administrator()
    {
        using (var anonymous = await server.Http.GetAsync("/api/v1/recovery")) Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await server.Send("vic", ServerRole.Viewer, HttpMethod.Get, "/api/v1/recovery")).Item1.StatusCode);

        var (response, report) = await server.Send("ada", ServerRole.Admin, HttpMethod.Get, "/api/v1/recovery");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("workspace", (string)report!["service"]!);
        Assert.Contains(report["configuration"]!.AsArray(), c => (string)c!["kind"]! == "projects");
        Assert.Contains(report["keys"]!.AsArray(), k => (string)k!["kind"]! == "service-certificate");
        Assert.NotNull(report["state"]);
    }

    [Fact]
    public async Task A_token_with_more_roles_than_the_pairing_allowed_is_refused()
    {
        await using var narrow = await WorkspaceHarness.StartAsync(ceiling: ServerRole.Viewer);

        var (response, _) = await narrow.Send("ada", ServerRole.Admin, HttpMethod.Get, "/api/v1/projects");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public void A_server_listens_on_https_only()
    {
        var plain = new WorkspaceSettings(server.Directory, new Uri("http://127.0.0.1:0")) { State = server.Scratch!.ResolvedSettings };
        var refused = Assert.Throws<ArgumentException>(() => WorkspaceServer.Build(plain, WorkspaceServer.Certificate(server.Directory), _ => { }));
        Assert.Contains("HTTPS", refused.Message);
    }

    private string Run(params string[] args)
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        var exit = WorkspaceCli.Router(server.Scratch!.Environment).RunAsync([.. args, "--repo", server.Directory], new CliContext(output, error, TextReader.Null)).GetAwaiter().GetResult();
        Assert.True(exit == 0, error.ToString());
        return output.ToString();
    }

    [Fact]
    public async Task The_command_line_pairs_a_client_and_lists_it_and_unpairs_it()
    {
        var made = Run("server", "pair", "--max-role", "viewer");
        var code = System.Text.RegularExpressions.Regex.Match(made, @"Pairing code: (\S+)").Groups[1].Value;
        Assert.NotEmpty(code);

        var other = new ConsoleIdentity("console-2", ConsoleSigningKey.Generate());
        await PairingClient.PairAsync(server.Http.BaseAddress!, code, other, ClientKind.Console, "from the command line");
        Assert.Contains("console-2", Run("server", "clients"));
        Run("server", "unpair", other.Id);
        Assert.DoesNotContain("console-2", Run("server", "clients"));
    }

    [Fact]
    public async Task The_removed_service_verbs_are_refused_naming_the_host_service()
    {
        var error = new StringWriter();
        var exit = await WorkspaceCli.Router().RunAsync(["service", "install"], new CliContext(new StringWriter(), error, TextReader.Null));
        Assert.Equal(CliExit.Usage, exit);
        Assert.Equal($"dbdatakit-workspace: {DbDataKit.Hosting.Cli.ContainerServiceCommands.Service.Refusal}", error.ToString().Trim());
    }

    [Fact]
    public async Task The_command_line_has_the_shared_nouns_and_the_workspace_ones()
    {
        var help = new StringWriter();
        await WorkspaceCli.Router().RunAsync(["help"], new CliContext(help, new StringWriter(), TextReader.Null));
        foreach (var noun in new[] { "server", "project", "workspace", "state", "health" }) Assert.Contains(noun, help.ToString());

        // a health check of a server that is not there is exit 1, and its JSON document is the shared one
        var document = new StringWriter();
        var exit = await WorkspaceCli.Router().RunAsync(["health", "check", "--url", "https://127.0.0.1:1/health/live", "--format", "json"], new CliContext(document, new StringWriter(), TextReader.Null));
        Assert.Equal(1, exit);
        Assert.Equal("dbdatakit-workspace.output/1", (string)JsonNode.Parse(document.ToString())!["schema"]!);
    }

    [Fact]
    public void The_command_line_makes_adds_and_lists_projects_and_lists_workspaces()
    {
        Assert.Contains("hosts no project", Run("project", "list"));
        Assert.Contains("Made the app project orders", Run("project", "create", "orders", "--title", "Orders"));
        Assert.True(File.Exists(Path.Combine(server.Directory, "projects", "orders", "app.yaml")));
        Assert.True(Directory.Exists(Path.Combine(server.Directory, "projects", "orders", ".git")));

        var existing = Path.Combine(server.Directory, "elsewhere");
        LibGit2Sharp.Repository.Init(existing);
        Assert.Contains($"Hosting {existing} as the app project billing", Run("project", "add", "billing", "--path", existing));
        var listed = Run("project", "list");
        Assert.Contains("orders", listed);
        Assert.Contains("billing", listed);

        Assert.Contains("There is no workspace", Run("workspace", "list"));
    }

    [Fact]
    public void The_command_line_refuses_a_bad_name_a_taken_name_and_a_folder_that_is_no_repository()
    {
        Run("project", "create", "orders");
        string Fails(params string[] args)
        {
            var (output, error) = (new StringWriter(), new StringWriter());
            var exit = WorkspaceCli.Router(server.Scratch!.Environment).RunAsync([.. args, "--repo", server.Directory], new CliContext(output, error, TextReader.Null)).GetAwaiter().GetResult();
            Assert.NotEqual(0, exit);
            return error.ToString();
        }

        Assert.Contains("not a project name", Fails("project", "create", "Has Spaces"));
        Assert.Contains("already hosts", Fails("project", "create", "orders"));
        Assert.Contains("not the folder of a git repository", Fails("project", "add", "plain", "--path", server.Directory));
        Assert.Contains("not a kind", Fails("project", "create", "x", "--kind", "agent"));
    }

    /// <summary>
    /// Bo is a viewer on the Workspace and an author in the project sales. His save on the Files screen and his agent's file_write_on_workspace (the console sends it as his call of the operation)
    /// both run in sales; in orders both reach the operation, which refuses them with one sentence and records each refusal.
    /// </summary>
    [Fact]
    public async Task Bos_save_on_the_files_screen_and_his_agents_file_write_run_in_sales_and_are_refused_in_orders_the_same_way()
    {
        var bo = new Dictionary<string, ServerRole> { ["sales"] = ServerRole.Author };
        foreach (var project in new[] { "sales", "orders" })
            Assert.Equal(HttpStatusCode.OK, (await server.AsAdmin(HttpMethod.Post, ServerOperations.RouteOf("project", "create"), $$"""{"project":"{{project}}","kind":"store"}""")).Response.StatusCode);
        var (made, sales) = await server.Send("bo", ServerRole.Viewer, HttpMethod.Post, "/api/v1/projects/sales/workspaces", """{"name":"bo-draft"}""", bo);
        Assert.True(made.StatusCode == HttpStatusCode.Created, sales?.ToJsonString());
        var (_, orders) = await server.AsAda(HttpMethod.Post, "/api/v1/projects/orders/workspaces", """{"name":"ada-draft"}""");
        string Draft(JsonNode? made) => (string)made!["id"]!;
        Task<(HttpResponseMessage Response, JsonNode? Body)> Save(string project, string draft) =>
            server.Send("bo", ServerRole.Viewer, HttpMethod.Put, $"/api/v1/projects/{project}/workspaces/{draft}/files/models/orders.sql", """{"content":"select 1 as id\n"}""", bo);
        Task<(HttpResponseMessage Response, JsonNode? Body)> AgentWrite(string project, string draft) =>
            server.Send("bo", ServerRole.Viewer, HttpMethod.Post, ServerOperations.RouteOf("file", "write"),
                new JsonObject { ["project"] = project, ["workspace"] = draft, ["path"] = "models/customers.sql", ["content"] = "select 2 as id\n" }.ToJsonString(), bo);

        var (saved, savedBody) = await Save("sales", Draft(sales));
        Assert.True(saved.StatusCode == HttpStatusCode.Created, savedBody?.ToJsonString());
        var (written, writtenBody) = await AgentWrite("sales", Draft(sales));
        Assert.True(written.StatusCode == HttpStatusCode.OK, writtenBody?.ToJsonString());

        const string Refusal = "'file write' needs 'author' on project 'orders', and bo holds viewer there. Nothing ran.";
        var (screen, screenBody) = await Save("orders", Draft(orders));
        var (agent, agentBody) = await AgentWrite("orders", Draft(orders));
        Assert.Equal((HttpStatusCode.Forbidden, Refusal), (screen.StatusCode, (string?)screenBody?["error"]));
        Assert.Equal((HttpStatusCode.Forbidden, Refusal), (agent.StatusCode, (string?)agentBody?["error"]));

        // each call is recorded by the operation as Bo's, with its project as the target and the file in the details; nothing was written in orders
        var writes = server.Audit().Where(a => a.Command == "file.write" && a.UserId == "bo").ToList();
        Assert.Equal(["ok", "ok", "role: " + Refusal, "role: " + Refusal], writes.Select(a => a.Outcome));
        Assert.Equal(["sales", "sales", "orders", "orders"], writes.Select(a => a.Target));
        Assert.Equal("path 'models/orders.sql'", writes[0].Detail);
        var (_, files) = await server.AsAda(HttpMethod.Get, $"/api/v1/projects/orders/workspaces/{Draft(orders)}/files");
        Assert.DoesNotContain(files!["files"]!.AsArray(), f => (string)f!["path"]! is "models/orders.sql" or "models/customers.sql");
    }
}
