using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Authoring.Server;
using DbDataKit.State;

namespace DbDataWorkspace.Tests;

/// <summary>
/// The Build project kind (plan 33 SC20c): a new project starts as Build's own starter template and a draft is checked by Build's engine, offline, in the Workspace's process: no <c>dbdatabuild</c> program is needed.
/// </summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceBuildKindTests
{
    private static async Task<string> DraftAsync(WorkspaceHarness server, string project = "shop")
    {
        var made = await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", new JsonObject { ["id"] = project, ["kind"] = "build", ["title"] = "Shop models" }.ToJsonString());
        Assert.Equal(HttpStatusCode.Created, made.Response.StatusCode);
        return (string)(await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/{project}/drafts", """{"name":"draft"}""")).Body!["id"]!;
    }

    [Fact]
    public async Task A_build_project_starts_as_the_starter_template_titled_for_it_and_its_draft_checks_sound()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);

        var files = (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/shop/drafts/{id}/files")).Body!["files"]!.AsArray().Select(f => (string)f!["path"]!).ToList();
        Assert.Contains("dbdatabuild.yml", files);
        Assert.Contains("models/marts/orders.sql", files);
        Assert.Contains("README.md", files);
        var config = (string)(await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/shop/drafts/{id}/files/dbdatabuild.yml")).Body!["content"]!;
        Assert.Contains("Shop models", config);

        var check = await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/shop/drafts/{id}/projects/shop/check");
        Assert.Equal("build", (string)check.Body!["kind"]!);
        Assert.True((bool)check.Body!["ok"]!, check.Body!.ToJsonString());
    }

    [Fact]
    public async Task A_build_projects_tests_run_in_the_workspace_and_a_failing_one_answers_its_violating_rows()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);

        var sound = await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/shop/drafts/{id}/projects/shop/tests");
        Assert.True((bool)sound.Body!["ok"]!, sound.Body!.ToJsonString());
        Assert.Equal("workspace", (string)sound.Body!["isolation"]!);
        Assert.NotEmpty(sound.Body!["tests"]!.AsArray());

        // the expected total of the orders test is wrong, so the row the model makes and the row the test expects differ
        var path = $"/api/v1/workspaces/shop/drafts/{id}/files/tests/models/marts/orders.yml";
        var text = (string)(await server.AsAda(HttpMethod.Get, path)).Body!["content"]!;
        Assert.Contains("34.50, 0, 5.50, 0, 40.00", text, StringComparison.Ordinal);
        await server.AsAda(HttpMethod.Put, path, new JsonObject { ["content"] = text.Replace("34.50, 0, 5.50, 0, 40.00", "34.50, 0, 5.50, 0, 41.00", StringComparison.Ordinal) }.ToJsonString());

        var failing = await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/shop/drafts/{id}/projects/shop/tests");
        Assert.False((bool)failing.Body!["ok"]!, failing.Body!.ToJsonString());
        var test = failing.Body!["tests"]!.AsArray().Single(t => !(bool)t!["passed"]!)!;
        Assert.Equal("fail", (string)test["status"]!);
        Assert.Equal("tests/models/marts/orders.yml", (string)test["file"]!);
        Assert.True((int)test["violations"]! > 0);
        var amount = test["columns"]!.AsArray().Select(c => (string)c!).ToList().IndexOf("amount");
        Assert.True(amount >= 0, test.ToJsonString());
        Assert.Contains(test["rows"]!.AsArray(), r => ((string?)r![amount])?.StartsWith("40", StringComparison.Ordinal) == true);
    }

    [Fact]
    public async Task A_build_projects_support_matrix_is_for_the_engines_of_its_connections()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        var matrix = await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/shop/drafts/{id}/projects/shop/matrix");
        Assert.True(matrix.Response.StatusCode == HttpStatusCode.OK, matrix.Body?.ToJsonString());
        var targets = matrix.Body!["targets"]!.AsArray().Select(t => (string)t!).ToList();
        Assert.NotEmpty(targets);
        var row = matrix.Body!["constructs"]!.AsArray().First()!;
        Assert.Equal(targets.Count, row["cells"]!.AsArray().Count);
    }

    [Fact]
    public async Task A_queries_columns_get_the_logical_types_a_model_declares_and_one_with_none_says_why()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        var connection = (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/shop/drafts/{id}/projects/shop/matrix")).Body!["targets"]!.AsArray().Select(t => (string)t!).First();
        var listed = (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/shop/drafts/{id}/files")).Body!["files"]!.AsArray()
            .Select(f => (string)f!["path"]!).First(p => p.StartsWith("connections/", StringComparison.Ordinal));
        var name = Path.GetFileNameWithoutExtension(listed);
        var columns = new JsonArray(
            new JsonObject { ["name"] = "n", ["type"] = "int", ["nullable"] = false },
            new JsonObject { ["name"] = "s", ["type"] = "no_such_type", ["nullable"] = true });
        var answer = await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/shop/drafts/{id}/projects/shop/model-columns", new JsonObject { ["connection"] = name, ["columns"] = columns }.ToJsonString());
        Assert.True(answer.Response.StatusCode == HttpStatusCode.OK, $"{connection}: {answer.Body?.ToJsonString()}");
        var typed = answer.Body!["columns"]!.AsArray();
        Assert.Equal("INTEGER", (string)typed[0]!["type"]!);
        Assert.False((bool)typed[0]!["nullable"]!);
        Assert.Null((string?)typed[1]!["type"]);
        Assert.NotEmpty((string)typed[1]!["reason"]!);
        var missing = await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/shop/drafts/{id}/projects/shop/model-columns", new JsonObject { ["connection"] = "nowhere", ["columns"] = new JsonArray() }.ToJsonString());
        Assert.Equal(HttpStatusCode.NotFound, missing.Response.StatusCode);
    }

    [Fact]
    public async Task A_damaged_model_file_is_reported_with_its_code_file_and_line_by_the_tool_itself()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        var original = (string)(await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/shop/drafts/{id}/files/models/marts/orders.yml")).Body!["content"]!;
        var write = await server.AsAda(HttpMethod.Put, $"/api/v1/workspaces/shop/drafts/{id}/files/models/marts/orders.yml", new JsonObject { ["content"] = original + "\ngarbage: [\n" }.ToJsonString());
        Assert.Equal(HttpStatusCode.OK, write.Response.StatusCode);

        var check = await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/shop/drafts/{id}/projects/shop/check");
        Assert.False((bool)check.Body!["ok"]!);
        var finding = check.Body!["diagnostics"]!.AsArray().First(d => (string)d!["severity"]! == "error")!;
        Assert.Equal("DDB-101", (string)finding["code"]!);
        Assert.Equal("models/marts/orders.yml", (string)finding["file"]!);
        Assert.True((int)finding["line"]! > 0);
    }

    [Fact]
    public async Task The_check_runs_in_the_draft_and_writes_nothing_there()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var id = await DraftAsync(server);
        await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/shop/drafts/{id}/projects/shop/check");
        var changes = await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/shop/drafts/{id}/changes");
        Assert.Equal(HttpStatusCode.OK, changes.Response.StatusCode);
        Assert.Empty(changes.Body!["changes"]!.AsArray());
    }

    [Fact]
    public async Task Without_the_program_a_project_cannot_be_made_and_a_check_says_why()
    {
        await using var server = await WorkspaceHarness.StartAsync(buildExecutable: Path.Combine(Path.GetTempPath(), "no-such-dbdatabuild"));
        var made = await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"shop","kind":"build"}""");
        Assert.Equal(HttpStatusCode.Conflict, made.Response.StatusCode);
        Assert.Contains(BuildProjectKind.Missing, (string)made.Body!["error"]!);
        Assert.False(Directory.Exists(Path.Combine(server.Directory, "projects", "shop")));
        Assert.Null(server.Store().FindProject("shop"));
    }

    [Fact]
    public async Task A_build_project_added_in_place_is_checked_the_same_and_says_so_when_the_tool_is_gone()
    {
        // an app project exists beside it, so the kinds are told apart by the project's row, not by its files
        await using var server = await WorkspaceHarness.StartAsync(buildExecutable: Path.Combine(Path.GetTempPath(), "no-such-dbdatabuild"));
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"orders"}""")).Response.StatusCode);
        var store = server.Store();
        var folder = Directory.CreateTempSubdirectory("ddw-inplace-").FullName;
        LibGit2Sharp.Repository.Init(folder);
        File.WriteAllText(Path.Combine(folder, "dbdatabuild.yml"), "schema: dbdatabuild.project/2\n");
        File.WriteAllText(Path.Combine(folder, "workspace.yaml"), "schema: workspace/1\nprojects:\n  shop: {kind: build, path: .}\n");
        DbDataKit.Config.Git.GitWorkspaceOperations.Commit(folder, "first", new DbDataKit.Config.Git.GitAuthor("t", "t@x"));
        Assert.True(store.AddProject("shop", "build", null, folder, "root"));
        var id = (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/shop/drafts", """{"name":"draft"}""")).Body!["id"]!;
        var check = await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/shop/drafts/{id}/projects/shop/check");
        Assert.False((bool)check.Body!["ok"]!);
        Assert.Equal("DBD-WS-BUILD-MISSING", (string)check.Body!["diagnostics"]![0]!["code"]!);
    }
}
