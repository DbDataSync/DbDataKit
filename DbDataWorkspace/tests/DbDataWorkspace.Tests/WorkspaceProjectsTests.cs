using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Apps.Bundling;
using LibGit2Sharp;

namespace DbDataWorkspace.Tests;

/// <summary>
/// A workspace with several projects (Design: DbDataWorkspace/README.md#workspaces-and-projects): one git repository, the projects its <c>workspace.yaml</c> lists, one draft
/// branch for all of them, and the calls of a kind done project by project on the project's folder.
/// </summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceProjectsTests
{
    // a project in a workspace (made when the server does not host it yet), or, with no workspace, a new workspace holding the project at its root
    private static async Task<JsonNode> MadeAsync(WorkspaceHarness server, string body, HttpStatusCode expected = HttpStatusCode.Created)
    {
        var workspace = (string?)JsonNode.Parse(body)!["workspace"];
        var made = await server.AsAdmin(HttpMethod.Post, workspace is null ? "/api/v1/workspaces" : $"/api/v1/workspaces/{workspace}/projects", body);
        Assert.True(expected == made.Response.StatusCode, made.Body?.ToJsonString());
        return made.Body!;
    }

    private static async Task<JsonNode> BuiltAsync(WorkspaceHarness server, string workspace, string project, string draft)
    {
        var asked = await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/{workspace}/drafts/{draft}/projects/{project}/builds");
        Assert.True(HttpStatusCode.Accepted == asked.Response.StatusCode, asked.Body?.ToJsonString());
        for (var i = 0; i < 600; i++)
        {
            var detail = (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/{workspace}/drafts/{draft}/projects/{project}/builds/{(string)asked.Body!["id"]!}")).Body!;
            if ((string)detail["build"]!["status"]! is "succeeded" or "failed") return detail;
            await Task.Delay(100);
        }
        throw new TimeoutException("the build did not finish");
    }

    [Fact]
    public async Task One_repository_holds_a_build_project_and_an_app_project_edited_on_one_draft_checked_built_and_merged()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var models = await MadeAsync(server, """{"id":"models","kind":"build","workspace":"sales"}""");
        Assert.Equal(("sales", "models"), ((string)models["workspace"]!, (string)models["path"]!));
        var portal = await MadeAsync(server, """{"id":"portal","kind":"app","workspace":"sales","path":"apps/portal"}""");
        Assert.Equal(("sales", "apps/portal"), ((string)portal["workspace"]!, (string)portal["path"]!));

        // one repository, whose workspace file lists both
        var checkout = Path.Combine(server.Directory, "projects", "sales");
        Assert.Contains("models: {kind: build, path: models}", File.ReadAllText(Path.Combine(checkout, "workspace.yaml")));
        Assert.Contains("portal: {kind: app, path: apps/portal}", File.ReadAllText(Path.Combine(checkout, "workspace.yaml")));
        Assert.True(File.Exists(Path.Combine(checkout, "models", "dbdatabuild.yml")));
        Assert.True(File.Exists(Path.Combine(checkout, "apps", "portal", "app.yaml")));
        var listed = (await server.AsAda(HttpMethod.Get, "/api/v1/workspaces")).Body!;
        Assert.Equal(["models", "portal"], listed["workspaces"]!.AsArray().Single(w => (string)w!["id"]! == "sales")!["projects"]!.AsArray().Select(p => (string)p!));

        // one draft of the workspace, holding both projects
        var draft = (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/sales/drafts", """{"name":"both"}""")).Body!["id"]!;
        Assert.Contains(draft, (await server.AsAda(HttpMethod.Get, "/api/v1/workspaces/sales/drafts")).Body!.ToJsonString());

        // each project's files are its folder's
        var buildFiles = (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/sales/drafts/{draft}/projects/models/files")).Body!["files"]!.AsArray().Select(f => (string)f!["path"]!).ToList();
        Assert.Contains("dbdatabuild.yml", buildFiles);
        Assert.DoesNotContain("app.yaml", buildFiles);
        var appFiles = (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/sales/drafts/{draft}/projects/portal/files")).Body!["files"]!.AsArray().Select(f => (string)f!["path"]!).ToList();
        Assert.Contains("app.yaml", appFiles);
        Assert.DoesNotContain("dbdatabuild.yml", appFiles);

        // each edited on the one draft
        var readme = $"/api/v1/workspaces/sales/drafts/{draft}/projects/models/files/README.md";
        Assert.Equal(HttpStatusCode.OK, (await server.AsAda(HttpMethod.Put, readme, new JsonObject { ["content"] = "# Sales models\n" }.ToJsonString())).Response.StatusCode);
        var manifest = $"/api/v1/workspaces/sales/drafts/{draft}/projects/portal/files/app.yaml";
        var text = (string)(await server.AsAda(HttpMethod.Get, manifest)).Body!["content"]!;
        Assert.Equal(HttpStatusCode.OK, (await server.AsAda(HttpMethod.Put, manifest, new JsonObject { ["content"] = text + "# edited\n" }.ToJsonString())).Response.StatusCode);
        var changes = (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/sales/drafts/{draft}/changes")).Body!["changes"]!.AsArray().Select(c => (string)c!["path"]!).ToList();
        Assert.Equal(["apps/portal/app.yaml", "models/README.md"], changes.Order(StringComparer.Ordinal));

        // each checked by its own kind, on its own folder
        var buildCheck = (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/sales/drafts/{draft}/projects/models/check")).Body!;
        Assert.Equal("build", (string)buildCheck["kind"]!);
        Assert.True((bool)buildCheck["ok"]!, buildCheck.ToJsonString());
        var appCheck = (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/sales/drafts/{draft}/projects/portal/check")).Body!;
        Assert.Equal("app", (string)appCheck["kind"]!);
        Assert.True((bool)appCheck["ok"]!, appCheck.ToJsonString());

        // the build project is compiled on a copy of its folder, the author keeps what the compile made, and it is built from its folder; the build is the project's
        var compiled = (await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/sales/drafts/{draft}/projects/models/compile", "{}")).Body!;
        Assert.True((bool)compiled["ok"]!, compiled.ToJsonString());
        foreach (var file in compiled["files"]!.AsArray())
        {
            var at = $"/api/v1/workspaces/sales/drafts/{draft}/projects/models/files/{(string)file!["path"]!}";
            if ((string)file["status"]! is "added" or "changed") await server.AsAda(HttpMethod.Put, at, new JsonObject { ["content"] = (string)file["content"]! }.ToJsonString());
            else if ((string)file["status"]! == "removed") await server.AsAda(HttpMethod.Delete, at);
        }
        var built = await BuiltAsync(server, "sales", "models", draft);
        Assert.True((string)built["build"]!["status"]! == "succeeded", built.ToJsonString());
        Assert.Empty((await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/sales/drafts/{draft}/projects/portal/builds")).Body!["builds"]!.AsArray());

        // one commit and one merge take both projects' edits
        Assert.Equal(HttpStatusCode.OK, (await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/sales/drafts/{draft}/commit", """{"message":"Both"}""")).Response.StatusCode);
        var merged = await server.Send("ann", DbDataKit.Web.Trust.ServerRole.Approver, HttpMethod.Post, $"/api/v1/workspaces/sales/drafts/{draft}/merge");
        Assert.True(HttpStatusCode.OK == merged.Response.StatusCode, merged.Body?.ToJsonString());
        Assert.Equal("# Sales models\n", File.ReadAllText(Path.Combine(checkout, "models", "README.md")));
        Assert.EndsWith("# edited\n", File.ReadAllText(Path.Combine(checkout, "apps", "portal", "app.yaml")));
        Assert.Empty((await server.AsAda(HttpMethod.Get, "/api/v1/workspaces/sales/drafts")).Body!["drafts"]!.AsArray());
    }

    [Fact]
    public async Task An_app_project_in_a_folder_is_built_from_that_folder()
    {
        await using var server = await WorkspaceHarness.StartAsync(apps: WorkspaceBuildTests.Real(NetworkIsolator.IsAvailable ? NetworkIsolation.Required : NetworkIsolation.IfAvailable));
        await MadeAsync(server, """{"id":"models","kind":"build","workspace":"sales"}""");
        await MadeAsync(server, """{"id":"portal","kind":"app","workspace":"sales","path":"apps/portal"}""");
        var draft = (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/sales/drafts", """{"name":"app"}""")).Body!["id"]!;
        var built = await BuiltAsync(server, "sales", "portal", draft);
        Assert.True((string)built["build"]!["status"]! == "succeeded", built.ToJsonString());
    }

    [Fact]
    public async Task Two_workspaces_each_hold_a_project_called_models_and_each_is_reached_by_its_workspace()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        await MadeAsync(server, """{"id":"models","kind":"build","workspace":"sales"}""");
        await MadeAsync(server, """{"id":"models","kind":"build","workspace":"finance"}""");
        var listed = (await server.AsAda(HttpMethod.Get, "/api/v1/workspaces")).Body!;
        Assert.Equal(["finance", "sales"], listed["projects"]!.AsArray().Where(p => (string)p!["id"]! == "models").Select(p => (string)p!["workspace"]!).Order(StringComparer.Ordinal));

        // a draft of each, and a file written in one is not in the other
        var sales = (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/sales/drafts", """{"name":"north"}""")).Body!["id"]!;
        var finance = (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/finance/drafts", """{"name":"north"}""")).Body!["id"]!;
        Assert.Equal(HttpStatusCode.Created, (await server.AsAda(HttpMethod.Put, $"/api/v1/workspaces/sales/drafts/{sales}/projects/models/files/NOTES.md", """{"content":"# Sales\n"}""")).Response.StatusCode);
        Assert.Equal("# Sales\n", (string)(await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/sales/drafts/{sales}/files/models/NOTES.md")).Body!["content"]!);
        Assert.Equal(HttpStatusCode.NotFound, (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/finance/drafts/{finance}/projects/models/files/NOTES.md")).Response.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await server.AsAda(HttpMethod.Get, "/api/v1/workspaces/billing/projects/models")).Response.StatusCode);
    }

    [Fact]
    public async Task A_workspace_refuses_a_name_it_holds_a_folder_inside_another_and_a_repository_without_its_file()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        await MadeAsync(server, """{"id":"models","kind":"build","workspace":"sales"}""");
        Assert.Contains("'models'", (string)(await MadeAsync(server, """{"id":"models","kind":"app","workspace":"sales","path":"other"}""", HttpStatusCode.Conflict))["error"]!);
        Assert.Contains("inside the folder of 'models'", (string)(await MadeAsync(server, """{"id":"inner","kind":"app","workspace":"sales","path":"models/inner"}""", HttpStatusCode.Conflict))["error"]!);
        // a workspace with its project at the root holds no other
        await MadeAsync(server, """{"id":"orders"}""");
        Assert.Contains("inside the folder of 'orders'", (string)(await MadeAsync(server, """{"id":"more","kind":"app","workspace":"orders"}""", HttpStatusCode.Conflict))["error"]!);

        // a hosted workspace whose file stops reading serves no projects, and the list says why
        var checkout = Path.Combine(server.Directory, "projects", "sales");
        File.Delete(Path.Combine(checkout, "workspace.yaml"));
        var listed = (await server.AsAda(HttpMethod.Get, "/api/v1/workspaces")).Body!;
        Assert.DoesNotContain(listed["projects"]!.AsArray(), p => (string)p!["id"]! == "models");
        Assert.Contains("workspace.yaml", (string)listed["workspaces"]!.AsArray().Single(w => (string)w!["id"]! == "sales")!["problem"]!);
        Assert.Equal(HttpStatusCode.NotFound, (await server.AsAda(HttpMethod.Get, "/api/v1/workspaces/sales/projects/models")).Response.StatusCode);
    }

    [Fact]
    public async Task An_administrator_removes_a_project_from_a_workspace_in_one_commit_and_the_root_project_is_kept()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        await MadeAsync(server, """{"id":"models","kind":"build","workspace":"sales"}""");
        await MadeAsync(server, """{"id":"portal","kind":"app","workspace":"sales","path":"apps/portal"}""");
        var checkout = Path.Combine(server.Directory, "projects", "sales");
        int Commits() { using var repo = new Repository(checkout); return repo.Commits.Count(); }
        var before = Commits();

        // an author may not; an administrator may, and the line and the folder leave together in one commit
        Assert.Equal(HttpStatusCode.Forbidden, (await server.AsAda(HttpMethod.Delete, "/api/v1/workspaces/sales/projects/portal")).Response.StatusCode);
        var removed = await server.AsAdmin(HttpMethod.Delete, "/api/v1/workspaces/sales/projects/portal");
        Assert.True(HttpStatusCode.NoContent == removed.Response.StatusCode, removed.Body?.ToJsonString());
        Assert.DoesNotContain("portal", File.ReadAllText(Path.Combine(checkout, "workspace.yaml")));
        Assert.False(Directory.Exists(Path.Combine(checkout, "apps", "portal")));
        Assert.Equal(before + 1, Commits());
        using (var repo = new Repository(checkout)) Assert.True(repo.RetrieveStatus().IsDirty is false);
        var listed = (await server.AsAda(HttpMethod.Get, "/api/v1/workspaces")).Body!;
        Assert.Equal(["models"], listed["workspaces"]!.AsArray().Single(w => (string)w!["id"]! == "sales")!["projects"]!.AsArray().Select(p => (string)p!));

        // a project the workspace does not list, and the project at a workspace's root, are refused and nothing changes
        Assert.Equal(HttpStatusCode.NotFound, (await server.AsAdmin(HttpMethod.Delete, "/api/v1/workspaces/sales/projects/portal")).Response.StatusCode);
        await MadeAsync(server, """{"id":"orders"}""");
        var root = await server.AsAdmin(HttpMethod.Delete, "/api/v1/workspaces/orders/projects/orders");
        Assert.Equal(HttpStatusCode.Conflict, root.Response.StatusCode);
        Assert.Contains("root", (string)root.Body!["error"]!);
        Assert.Contains("orders: {kind: app, path: .}", File.ReadAllText(Path.Combine(server.Directory, "projects", "orders", "workspace.yaml")));
    }
}
