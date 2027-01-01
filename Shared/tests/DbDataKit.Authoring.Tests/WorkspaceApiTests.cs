using DbDataKit.Testing.State;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Authoring;
using DbDataKit.Authoring.Server;
using DbDataKit.Config.Git;
using DbDataKit.Operations;
using DbDataKit.Outbound;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using LibGit2Sharp;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Authoring.Tests;

/// <summary>
/// The workspace calls of a server, the same for every kind of project, on an app project a bare host serves from its folder: the calls the server's operations answer (<see cref="WorkspaceScreenRoutes"/>:
/// a draft made, listed and abandoned by its owner, its files and its commit, each refused by the operation's needs) and the ones <see cref="WorkspaceApi"/> answers beside them (changes, history, a
/// file's earlier texts, a move, a merge by an approver, a conflict, a push to a remote).
/// </summary>
public sealed partial class WorkspaceApiTests : IAsyncLifetime
{
    private readonly TestStateDatabases states = new();
    private const string InstanceId = "app-server-1";
    private readonly string root = Directory.CreateTempSubdirectory("authoring-").FullName;
    private readonly ConsoleSigningKey key = ConsoleSigningKey.Generate();
    private readonly Dictionary<string, string> remotes = [];
    private readonly List<string> ending = [];
    private readonly List<WorkspaceChange> changes = [];
    private readonly RecordingAudit outboundAudit = new();
    private WorkspaceStore store = null!;
    private WebApplication app = null!;
    private HttpClient http = null!;
    private string app1 = null!;

    private string ServerDir => Path.Combine(root, "server");

    /// <summary>The server's projects, each with the git remote a test gave it: a project of the Workspace's own folder has none.</summary>
    private sealed class WithRemotes(WorkspaceProjects hosted, Dictionary<string, string> remotes) : IAuthoringProjects
    {
        public AuthoringProject? Find(string workspace, string project) => hosted.Find(workspace, project) is { } found ? found with { RemoteUrl = remotes.GetValueOrDefault(workspace) } : null;
        public AuthoringProject? FindWorkspace(string workspace) => hosted.FindWorkspace(workspace) is { } found ? found with { RemoteUrl = remotes.GetValueOrDefault(workspace) } : null;
        public GitCredential? CredentialFor(AuthoringProject project) => null;
    }

    /// <summary>Hosts the folder as an app project, following <paramref name="remote"/> when one is given.</summary>
    private void Serve(string id, string folder, string? remote = null)
    {
        store.AddProject(id, "app", null, folder, "ada");
        if (remote is not null) remotes[id] = remote;
        // the workspace file the server reads its projects from, kept out of git here so the project's history is the test's own
        File.WriteAllText(Path.Combine(folder, WorkspaceLayout.FileName), $"schema: {WorkspaceLayout.Format}\nprojects:\n  {id}: {{kind: app, path: .}}\n");
        if (Directory.Exists(Path.Combine(folder, ".git"))) { Directory.CreateDirectory(Path.Combine(folder, ".git", "info")); File.AppendAllText(Path.Combine(folder, ".git", "info", "exclude"), $"\n/{WorkspaceLayout.FileName}\n"); }
    }

    private sealed class RecordingAudit : IOutboundAudit
    {
        public List<OutboundRefusal> Refusals { get; } = [];
        public void Refused(OutboundRefusal refusal) => Refusals.Add(refusal);
    }

    private static readonly Signature Who = new("Ada", "ada@example.com", DateTimeOffset.UtcNow);

    private static void Commit(string folder, string message)
    {
        using var repo = new Repository(folder);
        Commands.Stage(repo, "*");
        repo.Commit(message, Who, Who);
    }

    /// <summary>An app project: a manifest, a view spec and a page, committed.</summary>
    private static string MakeAppProject(string folder)
    {
        Directory.CreateDirectory(Path.Combine(folder, "views"));
        File.WriteAllText(Path.Combine(folder, "app.yaml"), "schemaVersion: 1\nname: orders\n");
        File.WriteAllText(Path.Combine(folder, "views", "orders.yaml"), "schemaVersion: 1\nkind: grid\n");
        Repository.Init(folder);
        Commit(folder, "first");
        return folder;
    }

    /// <summary>The console as the policy names it: its key, and the ceiling of this server.</summary>
    private sealed class Consoles(TrustedTokenIssuer console) : ITrustedTokenIssuers
    {
        public TrustedTokenIssuer? Find(string clientId) => clientId == console.Id ? console : null;
    }

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(ServerDir);
        app1 = MakeAppProject(Path.Combine(root, "orders-app"));
        store = new WorkspaceStore(states.Open("state.db", [WorkspaceModule.Module]));
        Serve("orders", app1);
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        app = builder.Build();
        var console = new TrustedTokenIssuer("console-1", "Console", key.PublicKey, ServerRoles.Close(ServerRole.Approver | ServerRole.Author));
        app.UseManagementAuthentication(new ConsoleTokenValidator(InstanceId, new Consoles(console), new MemoryReplayCache()));
        var workspaces = new Workspaces(ServerDir, TimeProvider.System);
        var projects = new WorkspaceProjects(ServerDir, store);
        // the routes mapped here start no build
        WorkspaceScreenRoutes.Map(app, new WorkspaceOperations(store, projects, workspaces, builds: null!, changed: changes.Add, ending: ending.Add), new OperationPipeline());
        WorkspaceApi.Map(app, new WithRemotes(projects, remotes), workspaces, new WorkspaceApiOptions("dbdatakit-workspace.local", ending.Add, changes.Add,
            new OutboundGate(OutboundList.Parse(["https://git.example.com"], "server.yaml"), "workspace", outboundAudit)));
        await app.StartAsync();
        http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        states.Dispose();
        try
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(root, true);
        }
        catch (IOException) { }
    }

    private async Task<HttpResponseMessage> Send(string who, ServerRole role, HttpMethod method, string path, string? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation(ManagementAuthentication.TokenHeader, new ConsoleTokenIssuer("console-1", key).Issue(new ConsoleTokenRequest(InstanceId, who, who, role)));
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return await http.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private Task<HttpResponseMessage> AsAda(HttpMethod method, string path, string? body = null) => Send("ada", ServerRole.Author, method, path, body);

    private static async Task<JsonNode> Json(HttpResponseMessage response) => JsonNode.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken))!;

    private async Task<string> Draft(string name = "draft", string project = "orders") =>
        (string)(await Json(await AsAda(HttpMethod.Post, $"/api/v1/workspaces/{project}/drafts", $$"""{"name":"{{name}}"}""")))["id"]!;

    private string FolderOf(string id, string project = "orders") => Path.Combine(ServerDir, "workspaces", project, id);

    [Fact]
    public async Task A_workspace_is_made_listed_and_abandoned_by_its_owner()
    {
        var made = await AsAda(HttpMethod.Post, "/api/v1/workspaces/orders/drafts", """{"name":"new-orders"}""");
        Assert.Equal(HttpStatusCode.Created, made.StatusCode);
        var id = (string)(await Json(made))["id"]!;
        Assert.Equal("ada-new-orders", id);
        Assert.True(File.Exists(Path.Combine(FolderOf(id), "app.yaml")));
        Assert.Equal("ws/ada-new-orders", (string)(await Json(made))["branch"]!);

        var listed = (await Json(await AsAda(HttpMethod.Get, "/api/v1/workspaces/orders/drafts")))["workspaces"]!.AsArray();
        Assert.Equal([id], listed.Select(w => (string)w!["id"]!));
        Assert.True((bool)listed[0]!["mine"]!);

        Assert.Equal(HttpStatusCode.NoContent, (await AsAda(HttpMethod.Delete, $"/api/v1/workspaces/orders/drafts/{id}")).StatusCode);
        Assert.False(Directory.Exists(FolderOf(id)));
        Assert.Equal([FolderOf(id)], ending);           // the host was told before the folder went
        Assert.Empty((await Json(await AsAda(HttpMethod.Get, "/api/v1/workspaces/orders/drafts")))["workspaces"]!.AsArray());
        using var repo = new Repository(app1);
        Assert.Null(repo.Branches["ws/ada-new-orders"]);
    }

    [Fact]
    public async Task A_name_that_is_not_valid_or_is_taken_is_refused_and_so_is_a_viewer()
    {
        // a name the operation refuses is a failure it does not classify (422), with its sentence; a body without one does not fit the input (400)
        var invalid = await AsAda(HttpMethod.Post, "/api/v1/workspaces/orders/drafts", """{"name":"Has Spaces"}""");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalid.StatusCode);
        Assert.Contains("is not a workspace name", (string)(await Json(invalid))["error"]!);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAda(HttpMethod.Post, "/api/v1/workspaces/orders/drafts", "{}")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await AsAda(HttpMethod.Post, "/api/v1/workspaces/orders/drafts", """{"name":"draft"}""")).StatusCode);
        var taken = await AsAda(HttpMethod.Post, "/api/v1/workspaces/orders/drafts", """{"name":"draft"}""");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, taken.StatusCode);
        Assert.Contains("already have a workspace called 'draft'", (string)(await Json(taken))["error"]!);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send("vic", ServerRole.Viewer, HttpMethod.Post, "/api/v1/workspaces/orders/drafts", """{"name":"mine"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Send("vic", ServerRole.Viewer, HttpMethod.Get, "/api/v1/workspaces/orders/drafts")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AsAda(HttpMethod.Get, "/api/v1/workspaces/nope/drafts")).StatusCode);
    }

    [Fact]
    public async Task Only_the_owner_abandons_commits_or_pushes_a_workspace()
    {
        var id = await Draft();

        Assert.Equal(HttpStatusCode.Forbidden, (await Send("bob", ServerRole.Author, HttpMethod.Delete, $"/api/v1/workspaces/orders/drafts/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send("bob", ServerRole.Author, HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/commit", """{"message":"x"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AsAda(HttpMethod.Delete, "/api/v1/workspaces/orders/drafts/nope")).StatusCode);
        Assert.True(Directory.Exists(FolderOf(id)));
    }

    [Fact]
    public async Task A_draft_does_not_change_what_the_projects_own_checkout_holds()
    {
        var id = await Draft();
        var original = File.ReadAllText(Path.Combine(app1, "views", "orders.yaml"));

        File.AppendAllText(Path.Combine(FolderOf(id), "views", "orders.yaml"), "title: Orders\n");
        Commit(FolderOf(id), "a draft");

        Assert.Equal(original, File.ReadAllText(Path.Combine(app1, "views", "orders.yaml")));
        using var main = new Repository(app1);
        Assert.Equal("first", main.Head.Tip.Message.Trim());
        Assert.Equal("a draft", main.Branches["ws/ada-draft"].Tip.Message.Trim());
    }

    [Fact]
    public async Task A_project_that_is_not_a_repository_has_no_workspaces()
    {
        var plain = Path.Combine(root, "plain");
        Directory.CreateDirectory(plain);
        File.WriteAllText(Path.Combine(plain, "app.yaml"), "schemaVersion: 1\n");
        Serve("plain", plain);

        var refused = await AsAda(HttpMethod.Post, "/api/v1/workspaces/plain/drafts", """{"name":"draft"}""");

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("not a git repository", (string)(await Json(refused))["error"]!);
    }

    [Fact]
    public async Task Changes_are_shown_committed_in_the_callers_name_and_listed_in_the_history()
    {
        var id = await Draft();
        File.AppendAllText(Path.Combine(FolderOf(id), "views", "orders.yaml"), "title: Orders\n");

        var shown = await Json(await Send("vic", ServerRole.Viewer, HttpMethod.Get, $"/api/v1/workspaces/orders/drafts/{id}/changes"));
        var changes = shown["changes"]!.AsArray();
        Assert.True((bool)shown["uncommitted"]!);
        Assert.Single(changes);
        Assert.Contains("+title: Orders", (string)changes[0]!["patch"]!);
        Assert.True((bool)changes[0]!["sides"]!);
        Assert.Contains("title: Orders", (string)changes[0]!["after"]!);
        Assert.DoesNotContain("title: Orders", (string)changes[0]!["before"]!);

        Assert.Equal(HttpStatusCode.Forbidden, (await Send("vic", ServerRole.Viewer, HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/commit", """{"message":"x"}""")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/commit", "{}")).StatusCode);
        var committed = await Json(await AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/commit", """{"message":"Title the grid"}"""));
        Assert.True((bool)committed["committed"]!);
        Assert.False((bool)(await Json(await AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/commit", """{"message":"again"}""")))["committed"]!);
        var after = await Json(await Send("vic", ServerRole.Viewer, HttpMethod.Get, $"/api/v1/workspaces/orders/drafts/{id}/changes"));
        Assert.False((bool)after["uncommitted"]!);
        Assert.Single(after["changes"]!.AsArray());

        var commits = (await Json(await AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders/drafts/{id}/history")))["commits"]!.AsArray();
        Assert.Equal(("Title the grid", "ada"), ((string)commits.Single()!["message"]!, (string)commits[0]!["author"]!));
        using var repo = new Repository(FolderOf(id));
        Assert.Equal("ada@dbdatakit-workspace.local", repo.Head.Tip.Author.Email);
    }

    [Fact]
    public async Task The_earlier_texts_of_a_file_are_listed_by_the_commits_that_changed_it_and_read_as_each_committed_it()
    {
        var id = await Draft();
        var file = Path.Combine(FolderOf(id), "views", "orders.yaml");
        File.AppendAllText(file, "title: Orders\n");
        await AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/commit", """{"message":"Title the grid"}""");
        File.AppendAllText(Path.Combine(FolderOf(id), "views", "other.yaml"), "x: 1\n");
        await AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/commit", """{"message":"Another file"}""");

        var listed = await Json(await Send("vic", ServerRole.Viewer, HttpMethod.Get, $"/api/v1/workspaces/orders/drafts/{id}/file-history/views/orders.yaml"));
        var commits = listed["commits"]!.AsArray();
        Assert.Equal(2, commits.Count);                                   // the first commit of the project (the file was added) and the title; the commit of another file is not in it
        Assert.Equal("Title the grid", (string)commits[0]!["message"]!);

        var before = await Json(await Send("vic", ServerRole.Viewer, HttpMethod.Get, $"/api/v1/workspaces/orders/drafts/{id}/file-at/{(string)commits[1]!["sha"]!}/views/orders.yaml"));
        Assert.Equal("schemaVersion: 1\nkind: grid\n", (string)before["content"]!);
        var titled = await Json(await Send("vic", ServerRole.Viewer, HttpMethod.Get, $"/api/v1/workspaces/orders/drafts/{id}/file-at/{(string)commits[0]!["sha"]!}/views/orders.yaml"));
        Assert.Contains("title: Orders", (string)titled["content"]!);

        Assert.Empty((await Json(await AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders/drafts/{id}/file-history/views/none.yaml")))["commits"]!.AsArray());
        Assert.Equal(HttpStatusCode.NotFound, (await AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders/drafts/{id}/file-at/{(string)commits[1]!["sha"]!}/views/other.yaml")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders/drafts/{id}/file-at/not-a-sha/views/orders.yaml")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders/drafts/{id}/file-at/0000000000000000000000000000000000000000/views/orders.yaml")).StatusCode);
    }

    [Fact]
    public async Task Merging_inside_the_server_needs_an_approver_updates_the_checkout_and_ends_the_workspace()
    {
        var id = await Draft();
        File.AppendAllText(Path.Combine(FolderOf(id), "views", "orders.yaml"), "title: Merged\n");
        await AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/commit", """{"message":"Merge me"}""");

        Assert.Equal(HttpStatusCode.Forbidden, (await AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/merge")).StatusCode);
        var merged = await Json(await Send("ann", ServerRole.Approver, HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/merge"));

        Assert.True((bool)merged["merged"]!);
        Assert.Contains("title: Merged", File.ReadAllText(Path.Combine(app1, "views", "orders.yaml")));
        Assert.False(Directory.Exists(FolderOf(id)));
        Assert.Equal([FolderOf(id)], ending);
        using var repo = new Repository(app1);
        Assert.Null(repo.Branches["ws/" + id]);
        Assert.Equal("Merge me", repo.Head.Tip.Message.Trim());
    }

    [Fact]
    public async Task A_conflicting_merge_is_refused_with_the_files_and_the_workspace_stays()
    {
        var id = await Draft();
        File.WriteAllText(Path.Combine(FolderOf(id), "views", "orders.yaml"), "kind: form\n");
        await AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/commit", """{"message":"Draft"}""");
        File.WriteAllText(Path.Combine(app1, "views", "orders.yaml"), "kind: detail\n");
        Commit(app1, "Main");

        var refused = await Send("ann", ServerRole.Approver, HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/merge");

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal(["views/orders.yaml"], (await Json(refused))["conflicts"]!.AsArray().Select(c => (string)c!));
        Assert.Equal("kind: detail\n", File.ReadAllText(Path.Combine(app1, "views", "orders.yaml")).ReplaceLineEndings("\n"));
        Assert.True(Directory.Exists(FolderOf(id)));
    }

    [Fact]
    public async Task A_project_with_a_remote_is_pushed_to_and_its_merge_pushes_the_branch_instead_of_merging_inside_the_server()
    {
        var bare = Path.Combine(root, "remote.git");
        Repository.Clone(app1, bare, new CloneOptions { IsBare = true });
        var far = Path.Combine(root, "far-app");
        Repository.Clone(bare, far);
        Serve("far", far, bare);
        var id = await Draft("draft", "far");
        File.AppendAllText(Path.Combine(FolderOf(id, "far"), "views", "orders.yaml"), "title: Pushed\n");
        await AsAda(HttpMethod.Post, $"/api/v1/workspaces/far/drafts/{id}/commit", """{"message":"Push me"}""");

        Assert.True((bool)(await Json(await AsAda(HttpMethod.Post, $"/api/v1/workspaces/far/drafts/{id}/push")))["pushed"]!);
        using (var remote = new Repository(bare)) Assert.Equal("Push me", remote.Branches["ws/" + id].Tip.Message.Trim());

        // the approver's merge is the push: the project's own branch is left alone, and the draft stays for the pull request
        string before;
        using (var checkout = new Repository(far)) before = checkout.Head.Tip.Sha;
        File.AppendAllText(Path.Combine(FolderOf(id, "far"), "views", "orders.yaml"), "title: Merged\n");
        await AsAda(HttpMethod.Post, $"/api/v1/workspaces/far/drafts/{id}/commit", """{"message":"Merge me"}""");
        var merged = await Json(await Send("ann", ServerRole.Approver, HttpMethod.Post, $"/api/v1/workspaces/far/drafts/{id}/merge"));
        Assert.Equal((false, true, "ws/" + id), ((bool)merged["merged"]!, (bool)merged["pushed"]!, (string)merged["branch"]!));
        using (var remote = new Repository(bare)) Assert.Equal("Merge me", remote.Branches["ws/" + id].Tip.Message.Trim());
        using (var checkout = new Repository(far)) Assert.Equal(before, checkout.Head.Tip.Sha);
        Assert.True(Directory.Exists(FolderOf(id, "far")));
    }

    [Fact]
    public async Task A_draft_is_updated_from_its_project_and_a_conflict_waits_for_a_commit_that_resolves_it()
    {
        var id = await Draft("draft");
        var file = Path.Combine(FolderOf(id), "views", "orders.yaml");
        File.WriteAllText(file, "title: Draft\n");
        await AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/commit", """{"message":"Draft title"}""");
        // the project moves on the same line
        File.WriteAllText(Path.Combine(app1, "views", "orders.yaml"), "title: Project\n");
        using (var repo = new Repository(app1))
        {
            Commands.Stage(repo, "*");
            var who = new Signature("Root", "root@example.com", DateTimeOffset.Now);
            repo.Commit("project title", who, who);
        }

        var pulled = await Json(await AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/pull"));
        Assert.Equal("conflicts", (string)pulled["status"]!);
        Assert.Equal(["views/orders.yaml"], pulled["conflicts"]!.AsArray().Select(n => (string)n!).ToList());
        var waiting = await Json(await AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders/drafts/{id}/changes"));
        Assert.Equal(["views/orders.yaml"], waiting["unresolved"]!.AsArray().Select(n => (string)n!).ToList());
        Assert.Equal(HttpStatusCode.Conflict, (await AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/commit", """{"message":"too soon"}""")).StatusCode);

        File.WriteAllText(file, "title: Both\n");
        Assert.Equal(HttpStatusCode.OK, (await AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/commit", """{"message":"Resolve"}""")).StatusCode);
        var after = await Json(await AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders/drafts/{id}/changes"));
        Assert.Null(after["updating"]);
        // the changes are counted from the commit the update took in: only the draft's own line differs
        Assert.Equal(["views/orders.yaml"], after["changes"]!.AsArray().Select(n => (string)n!["path"]!).ToList());
        Assert.Contains(changes, c => c.Kind == "updated");
        Assert.Equal("up-to-date", (string)(await Json(await AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/pull")))["status"]!);
    }

    [Fact]
    public async Task A_push_to_a_remote_that_is_not_on_the_outbound_list_is_refused_before_it_connects_and_audited()
    {
        var far = Path.Combine(root, "runner-app");
        Repository.Clone(app1, far);
        using (var repo = new Repository(far)) repo.Network.Remotes.Update("origin", r => r.Url = "https://runner.internal:7840/packages/orders.git");
        Serve("far", far, "https://runner.internal:7840/packages/orders.git");
        var id = await Draft("draft", "far");
        File.AppendAllText(Path.Combine(FolderOf(id, "far"), "views", "orders.yaml"), "title: Pushed\n");
        await AsAda(HttpMethod.Post, $"/api/v1/workspaces/far/drafts/{id}/commit", """{"message":"Push me"}""");

        var refused = await AsAda(HttpMethod.Post, $"/api/v1/workspaces/far/drafts/{id}/push");

        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Contains("runner.internal:7840", (string)(await Json(refused))["error"]!);
        var refusal = Assert.Single(outboundAudit.Refusals);
        Assert.Equal(("workspace", "git.push", "runner.internal", 7840), (refusal.Service, refusal.Operation, refusal.Host, refusal.Port));
        Assert.DoesNotContain(changes, c => c.Kind == "pushed");
    }

    [Fact]
    public async Task A_project_without_a_remote_has_nothing_to_push_to()
    {
        var id = await Draft();

        Assert.Equal(HttpStatusCode.Conflict, (await AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/push")).StatusCode);
    }

    [Fact]
    public async Task A_token_scoped_to_another_project_is_refused()
    {
        Serve("other", MakeAppProject(Path.Combine(root, "other-app")));
        var id = await Draft();
        Assert.Equal(HttpStatusCode.OK, (await AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders/drafts/{id}/history")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AsAda(HttpMethod.Get, $"/api/v1/workspaces/other/drafts/{id}/history")).StatusCode);   // a workspace belongs to its project
    }

    [Fact]
    public async Task A_host_that_keeps_a_history_is_told_what_happened_and_by_whom()
    {
        var id = await Draft();
        File.AppendAllText(Path.Combine(FolderOf(id), "views", "orders.yaml"), "title: Told\n");
        await AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/commit", """{"message":"Say it"}""");
        await AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/commit", """{"message":"nothing to commit"}""");     // takes nothing: no event
        await Send("ann", ServerRole.Approver, HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{id}/merge");
        var second = await Draft("again");
        await AsAda(HttpMethod.Delete, $"/api/v1/workspaces/orders/drafts/{second}");

        Assert.Equal([("created", "ada", id, "ws/" + id), ("committed", "ada", id, "Say it"), ("merged", "ann", id, null), ("created", "ada", second, "ws/" + second), ("abandoned", "ada", second, "ws/" + second)],
            changes.Select(c => (c.Kind, c.ActorId, c.Workspace.Id, c.Kind == "merged" ? null : c.Detail)));
        Assert.NotNull(changes[2].Detail);      // the commit a merge made
    }
}
