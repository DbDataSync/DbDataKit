using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Authoring.Server;
using DbDataKit.Web.Trust;

namespace DbDataWorkspace.Tests;

/// <summary>
/// The Workspace's own operations, served to the console that manages it (<c>GET /api/v1/operations</c> and <c>POST /api/v1/operations/{noun}/{verb}</c>): each runs as the person the console's token
/// names, with their roles on this server, does what the screens' routes do to a draft (the state module records it the same way), and is recorded in the management audit.
/// </summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceOperationsTests
{
    private static Task<(HttpResponseMessage Response, JsonNode? Body)> Call(WorkspaceHarness server, string user, ServerRole role, string noun, string verb, JsonObject input) =>
        server.Send(user, role, HttpMethod.Post, ServerOperations.RouteOf(noun, verb), input.ToJsonString());

    [Fact]
    public async Task The_operations_are_listed_with_their_needs_and_a_workspace_input_first()
    {
        await using var server = await WorkspaceHarness.StartAsync();

        var (response, body) = await server.Send("vic", ServerRole.Viewer, HttpMethod.Get, ServerOperations.Route);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var listed = body!["operations"]!.AsArray().Select(o => $"{o!["noun"]} {o["verb"]}").ToList();
        Assert.Equal([.. new WorkspaceOperations(null!, null!, null!, null!).All.Select(o => o.Name), .. new DbDataKit.Web.FailureOperations(null!).All.Select(o => o.Name)], listed);
        var write = body["operations"]!.AsArray().Single(o => (string)o!["noun"]! == "file" && (string)o["verb"]! == "write")!;
        Assert.Equal("""[{"role":"author","kind":"project","input":"workspace"}]""", write["needs"]!.ToJsonString());
        Assert.Equal(WorkspaceOperations.WorkspaceInputName, write["input_schema"]!["properties"]!.AsObject().First().Key);
    }

    [Fact]
    public async Task An_administrator_reads_a_failure_of_the_server_by_its_id_and_an_author_is_refused()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var failed = DbDataKit.Failures.FailureDetail.From(new InvalidOperationException("the build broke"), "the build of orders");
        Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<DbDataKit.Failures.IFailureDetails>(server.Services).Keep(failed);

        var (shown, detail) = await Call(server, "root", ServerRole.Admin, "failure", "show", new JsonObject { ["failure"] = failed.Id });
        Assert.Equal(HttpStatusCode.OK, shown.StatusCode);
        Assert.Equal("the build of orders", (string)detail!["where"]!);
        var (routed, same) = await server.Send("root", ServerRole.Admin, HttpMethod.Get, $"/api/v1/failures/{failed.Id}");
        Assert.Equal(HttpStatusCode.OK, routed.StatusCode);
        Assert.Contains("the build broke", same!["exceptions"]!.ToJsonString(), StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Forbidden, (await Call(server, "ada", ServerRole.Author | ServerRole.Viewer, "failure", "show", new JsonObject { ["failure"] = failed.Id })).Response.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await server.Send("ada", ServerRole.Viewer, HttpMethod.Get, $"/api/v1/failures/{failed.Id}")).Response.StatusCode);
    }

    [Fact]
    public async Task The_workspace_writes_the_same_failure_entry_as_every_service()
    {
        await using var server = await WorkspaceHarness.StartAsync();

        var (detail, entry) = DbDataKit.Testing.Suite.SameFailure.Write(server.Services);

        Assert.Equal(DbDataKit.Testing.Suite.SameFailure.Expected, entry);
        Assert.Equal(detail.Id, Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<DbDataKit.Failures.IFailureDetails>(server.Services).Find(detail.Id)?.Id);
    }

    [Fact]
    public async Task An_author_makes_a_draft_writes_a_file_commits_and_checks_it_and_the_draft_is_recorded()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        var (made, madeBody) = await Call(server, "root", ServerRole.Admin, "project", "create", new JsonObject { ["workspace"] = "territories", ["project"] = "territories", ["kind"] = "store" });
        Assert.True(made.StatusCode == HttpStatusCode.OK, madeBody?.ToJsonString());

        var (_, draft) = await Call(server, "ada", ServerRole.Author, "draft", "create", new JsonObject { ["workspace"] = "territories", ["name"] = "regions" });
        var workspace = (string)draft!["id"]!;
        Assert.True((bool)draft["mine"]!);
        var (written, file) = await Call(server, "ada", ServerRole.Author, "file", "write", new JsonObject { ["workspace"] = "territories", ["draft"] = workspace, ["project"] = "territories", ["path"] = "notes/readme.md", ["content"] = "regions\n" });
        Assert.True(written.StatusCode == HttpStatusCode.OK, file?.ToJsonString());
        Assert.True((bool)file!["created"]!);
        var (_, committed) = await Call(server, "ada", ServerRole.Author, "draft", "commit", new JsonObject { ["workspace"] = "territories", ["draft"] = workspace, ["message"] = "Add a note" });
        Assert.True((bool)committed!["committed"]!);
        var (_, check) = await Call(server, "ada", ServerRole.Author, "draft", "check", new JsonObject { ["workspace"] = "territories", ["draft"] = workspace, ["project"] = "territories" });
        Assert.Equal(("store", true), ((string)check!["kind"]!, (bool)check["ok"]!));
        var (_, read) = await Call(server, "vic", ServerRole.Viewer, "file", "read", new JsonObject { ["workspace"] = "territories", ["draft"] = workspace, ["project"] = "territories", ["path"] = "notes/readme.md" });
        Assert.Equal("regions\n", (string)read!["content"]!);

        // the state module has the draft and what happened to it, as for the screens' calls; the commit carries the person's name
        Assert.Contains(server.Store().Workspaces("territories"), w => w.Id == workspace && w.Owner == "ada");
        Assert.Contains(server.Store().Events("territories", workspace), e => (e.Kind, e.Detail) == ("committed", "Add a note"));
        var (_, history) = await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/territories/drafts/{workspace}/history");
        Assert.Equal("ada", (string)history!["commits"]![0]!["author"]!);

        // the management audit has each change as the person's, with its project as the target and the file in the details; a person's read of definitions is not recorded
        var audited = server.Audit().Where(a => a.Command.StartsWith("draft.", StringComparison.Ordinal) || a.Command.StartsWith("file.", StringComparison.Ordinal)).ToList();
        Assert.Contains(audited, a => (a.Command, a.UserId, a.Target, a.Detail, a.Outcome) == ("file.write", "ada", "territories", "path 'notes/readme.md'", "ok"));
        Assert.Contains(audited, a => (a.Command, a.UserId, a.Outcome) == ("draft.commit", "ada", "ok"));
        Assert.DoesNotContain(audited, a => a.Command == "file.read");
    }

    [Fact]
    public async Task A_viewer_and_someone_elses_call_change_nothing()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        await Call(server, "root", ServerRole.Admin, "project", "create", new JsonObject { ["workspace"] = "territories", ["project"] = "territories", ["kind"] = "store" });
        var (_, draft) = await Call(server, "ada", ServerRole.Author, "draft", "create", new JsonObject { ["workspace"] = "territories", ["name"] = "regions" });
        var workspace = (string)draft!["id"]!;
        var input = new JsonObject { ["workspace"] = "territories", ["draft"] = workspace, ["project"] = "territories", ["path"] = "notes/readme.md", ["content"] = "x" };

        var (viewer, refused) = await Call(server, "vic", ServerRole.Viewer, "file", "write", input);
        Assert.Equal(HttpStatusCode.Forbidden, viewer.StatusCode);
        Assert.Equal("'file write' needs 'author' on project 'territories', and vic holds viewer there. Nothing ran.", (string)refused!["error"]!);

        // a draft is its owner's: another author's call is refused by the operation, and the project's administrator cannot make one
        var (other, otherBody) = await Call(server, "bo", ServerRole.Author, "file", "write", (JsonObject)input.DeepClone());
        Assert.Equal(HttpStatusCode.Forbidden, other.StatusCode);
        Assert.Equal("A draft is its owner's.", (string)otherBody!["error"]!);
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(server, "ada", ServerRole.Author, "project", "create", new JsonObject { ["workspace"] = "other", ["project"] = "other" })).Response.StatusCode);

        var (_, files) = await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/territories/drafts/{workspace}/files");
        Assert.DoesNotContain(files!["files"]!.AsArray(), f => (string)f!["path"]! == "notes/readme.md");
        Assert.Contains(server.Audit(), a => (a.Command, a.UserId, a.Outcome) == ("file.write", "vic", "role: 'file write' needs 'author' on project 'territories', and vic holds viewer there. Nothing ran."));
    }

    [Fact]
    public async Task A_build_of_a_store_draft_starts_and_its_findings_are_shown()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        await Call(server, "root", ServerRole.Admin, "project", "create", new JsonObject { ["workspace"] = "territories", ["project"] = "territories", ["kind"] = "store" });
        var (_, draft) = await Call(server, "ada", ServerRole.Author, "draft", "create", new JsonObject { ["workspace"] = "territories", ["name"] = "regions" });
        var workspace = (string)draft!["id"]!;

        var (started, build) = await Call(server, "ada", ServerRole.Author, "build", "start", new JsonObject { ["workspace"] = "territories", ["draft"] = workspace, ["project"] = "territories" });
        Assert.True(started.StatusCode == HttpStatusCode.OK, build?.ToJsonString());
        var id = (string)build!["id"]!;
        JsonNode? shown = null;
        for (var i = 0; i < 300; i++)
        {
            shown = (await Call(server, "vic", ServerRole.Viewer, "build", "show", new JsonObject { ["workspace"] = "territories", ["draft"] = workspace, ["project"] = "territories", ["build"] = id })).Body;
            if ((string)shown!["status"]! is "succeeded" or "failed") break;
            await Task.Delay(100);
        }
        Assert.Equal("succeeded", (string)shown!["status"]!);

        var (missing, refused) = await Call(server, "vic", ServerRole.Viewer, "build", "show", new JsonObject { ["workspace"] = "territories", ["draft"] = workspace, ["project"] = "territories", ["build"] = Guid.NewGuid().ToString() });
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.StartsWith($"The draft {workspace} of territories has no build", (string)refused!["error"]!);
    }
}
