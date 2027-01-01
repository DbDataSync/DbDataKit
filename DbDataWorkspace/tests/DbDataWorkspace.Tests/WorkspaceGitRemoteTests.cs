using DbDataKit.Secrets;
using DbDataKit.Testing.Git;
using DbDataKit.Testing.State;
using LibGit2Sharp;
using System.Net;

namespace DbDataWorkspace.Tests;

/// <summary>
/// A project that follows a git remote: made from a remote that asks for a login, with the login a vault reference the server reads when it connects; a commit made on the remote shows on
/// the project and in a draft, which is updated from it; a merge pushes the draft's branch and answers the pull request's link; a remote off the outbound list is refused, naming it.
/// Design: DbDataWorkspace/README.md#a-project-that-follows-a-git-remote
/// </summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceGitRemoteTests
{
    private const string Token = "ghp_WorkspaceRemote0123456789";
    private const string Reference = "vault:git/acme#token";

    /// <summary>The server's vaults, as a test gives them: the one reference to the remote's login, and a count of reads.</summary>
    private sealed class Vault : ISecretResolver
    {
        public int Reads { get; private set; }
        public ValueTask<SecretValue> ResolveAsync(SecretRef reference, CancellationToken ct = default)
        {
            Reads++;
            return reference is { Kind: SecretRefKind.Vault, Target: "git/acme#token" }
                ? ValueTask.FromResult(SecretValue.From("ada:" + Token))
                : throw new SecretNotFoundException("vault:" + reference.Target, "the vault has no such secret.");
        }
    }

    private static readonly Signature Bob = new("Bob", "bob@example.com", DateTimeOffset.Now);
    private static FetchOptions Login() => new() { CredentialsProvider = (_, _, _) => new UsernamePasswordCredentials { Username = "ada", Password = Token } };

    /// <summary>Puts a first commit on the remote's <c>main</c>, as a person who works on it elsewhere does.</summary>
    private static string Seed(AuthenticatedGitServer remote, string url, string folder)
    {
        Repository.Init(folder);
        using var repo = new Repository(folder);
        File.WriteAllText(Path.Combine(folder, "app.yaml"), "app: orders\ntitle: Orders\n");
        File.WriteAllText(Path.Combine(folder, "workspace.yaml"), "schema: workspace/1\nprojects:\n  orders: {kind: app, path: .}\n");
        Directory.CreateDirectory(Path.Combine(folder, "views"));
        File.WriteAllText(Path.Combine(folder, "views", "orders.yaml"), "title: Orders\n");
        Commands.Stage(repo, "*");
        repo.Commit("first", Bob, Bob);
        repo.Network.Remotes.Add("origin", url);
        repo.Network.Push(repo.Network.Remotes["origin"], "HEAD:refs/heads/main", new PushOptions { CredentialsProvider = Login().CredentialsProvider });
        return repo.Head.Tip.Sha;
    }

    private static string CommitOnRemote(string folder, string file, string text, string message)
    {
        using var repo = new Repository(folder);
        File.WriteAllText(Path.Combine(folder, file), text);
        Commands.Stage(repo, file);
        var sha = repo.Commit(message, Bob, Bob).Sha;
        repo.Network.Push(repo.Network.Remotes["origin"], "HEAD:refs/heads/main", new PushOptions { CredentialsProvider = Login().CredentialsProvider });
        return sha;
    }

    [Theory]
    [MemberData(nameof(TestEngines.Servers), MemberType = typeof(TestEngines))]
    public async Task A_project_made_from_a_remote_shows_its_new_commits_updates_a_draft_from_them_and_merges_by_pushing_the_branch(string engine)
    {
        using var remote = new AuthenticatedGitServer("ada", Token);
        var url = remote.CreateBare("orders");
        var elsewhere = Path.Combine(remote.Root, "elsewhere");
        Seed(remote, url, elsewhere);
        var vault = new Vault();
        await using var server = await WorkspaceHarness.StartAsync(engine, outbound: [remote.BaseAddress.TrimEnd('/')], gitSecrets: vault);

        // made from the remote: cloned as the remote's login, which is read from its reference and kept nowhere
        var made = await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", $$$"""{"id":"orders","remote":{"url":"{{{url}}}","branch":"main","credential":"{{{Reference}}}"}}""");
        Assert.Equal(HttpStatusCode.Created, made.Response.StatusCode);
        Assert.Equal((url, "main", Reference), ((string)made.Body!["remote"]!["url"]!, (string)made.Body["remote"]!["branch"]!, (string)made.Body["remote"]!["credential"]!));
        Assert.True(vault.Reads > 0);
        var checkout = Path.Combine(server.Directory, "projects", "orders");
        Assert.True(File.Exists(Path.Combine(checkout, "app.yaml")));
        Assert.DoesNotContain(Token, File.ReadAllText(Path.Combine(checkout, ".git", "config")));
        var stored = server.Store().FindProject("orders")!.Remote!;
        Assert.Equal((url, "main", Reference), (stored.Url, stored.Branch, stored.Credential));

        var draft = (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/orders/drafts", """{"name":"titles"}""")).Body!["id"]!;
        var folder = Path.Combine(server.Directory, "workspaces", "orders", draft);
        File.WriteAllText(Path.Combine(folder, "views", "orders.yaml"), "title: Orders by day\n");
        Assert.Equal(HttpStatusCode.OK, (await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{draft}/commit", """{"message":"Title by day"}""")).Response.StatusCode);

        // a commit made on the remote shows on the project after a fetch, and in the draft as a commit it does not have
        var theirs = CommitOnRemote(elsewhere, "app.yaml", "app: orders\ntitle: Orders and returns\n", "Rename the app");
        var fetched = await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/orders/fetch");
        Assert.Equal(HttpStatusCode.OK, fetched.Response.StatusCode);
        Assert.Equal((theirs, true), ((string)fetched.Body!["remote"]!["head"]!, (bool)fetched.Body["remote"]!["moved"]!));
        Assert.Equal(1, (int)(await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders/drafts/{draft}/changes")).Body!["behind"]!);

        // the draft is updated from it: the remote's change and the draft's own both stand
        var pulled = await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{draft}/pull");
        Assert.Equal("merged", (string)pulled.Body!["status"]!);
        Assert.Contains("Orders and returns", File.ReadAllText(Path.Combine(folder, "app.yaml")));
        Assert.Contains("by day", File.ReadAllText(Path.Combine(folder, "views", "orders.yaml")));
        var changes = (await server.AsAda(HttpMethod.Get, $"/api/v1/workspaces/orders/drafts/{draft}/changes")).Body!;
        Assert.Equal(0, (int)changes["behind"]!);
        Assert.Equal(["views/orders.yaml"], changes["changes"]!.AsArray().Select(c => (string)c!["path"]!));

        // a merge is the push: the branch reaches the remote, and the answer is where its pull request is opened
        var merged = await server.Send("ann", DbDataKit.Web.Trust.ServerRole.Approver, HttpMethod.Post, $"/api/v1/workspaces/orders/drafts/{draft}/merge");
        Assert.Equal(HttpStatusCode.OK, merged.Response.StatusCode);
        Assert.Equal((false, true, "ws/" + draft), ((bool)merged.Body!["merged"]!, (bool)merged.Body["pushed"]!, (string)merged.Body["branch"]!));
        Assert.True(merged.Body.AsObject().ContainsKey("pull_request_url"));   // null for a host that is none of GitHub, Azure DevOps and GitLab
        using (var bare = new Repository(remote.PathOf("orders")))
            Assert.Contains(bare.Commits.QueryBy(new CommitFilter { IncludeReachableFrom = bare.Branches["ws/" + draft] }), c => c.MessageShort == "Title by day");
        Assert.True(Directory.Exists(folder));
        Assert.Contains(server.Store().Events("orders", draft), e => e.Kind == "updated");
    }

    [Fact]
    public async Task A_remote_off_the_outbound_list_and_a_login_that_is_not_a_vault_reference_are_refused_and_nothing_is_made()
    {
        using var remote = new AuthenticatedGitServer("ada", Token);
        var url = remote.CreateBare("orders");
        await using var server = await WorkspaceHarness.StartAsync(outbound: ["https://git.example.com"], gitSecrets: new Vault());

        var refused = await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", $$$"""{"id":"orders","remote":{"url":"{{{url}}}","credential":"{{{Reference}}}"}}""");
        Assert.Equal(HttpStatusCode.Conflict, refused.Response.StatusCode);
        Assert.Contains(new Uri(url).Authority, (string)refused.Body!["error"]!);
        Assert.Empty(remote.Requests);   // nothing connected
        Assert.Null(server.Store().FindProject("orders"));
        Assert.False(Directory.Exists(Path.Combine(server.Directory, "projects", "orders")));

        var secret = await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"orders","remote":{"url":"https://git.example.com/orders.git","credential":"secret:git-token"}}""");
        Assert.Equal(HttpStatusCode.BadRequest, secret.Response.StatusCode);
        Assert.Contains("not a vault reference", (string)secret.Body!["error"]!);
        var login = await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", $$$"""{"id":"orders","remote":{"url":"https://ada:{{{Token}}}@git.example.com/orders.git"}}""");
        Assert.Equal(HttpStatusCode.BadRequest, login.Response.StatusCode);
        Assert.DoesNotContain(Token, (string)login.Body!["error"]!);
    }

    [Fact]
    public async Task A_project_given_an_empty_remote_pushes_its_commits_there_and_follows_it()
    {
        using var remote = new AuthenticatedGitServer("ada", Token);
        var url = remote.CreateBare("orders");
        await using var server = await WorkspaceHarness.StartAsync(outbound: [remote.BaseAddress.TrimEnd('/')], gitSecrets: new Vault());
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"orders"}""")).Response.StatusCode);

        Assert.Equal(HttpStatusCode.Forbidden, (await server.AsAda(HttpMethod.Put, "/api/v1/workspaces/orders/remote", $$$"""{"remote":{"url":"{{{url}}}"}}""")).Response.StatusCode);
        var given = await server.AsAdmin(HttpMethod.Put, "/api/v1/workspaces/orders/remote", $$$"""{"remote":{"url":"{{{url}}}","branch":"main","credential":"{{{Reference}}}"}}""");
        Assert.Equal(HttpStatusCode.OK, given.Response.StatusCode);
        Assert.Equal("pushed", (string)given.Body!["outcome"]!);
        using (var bare = new Repository(remote.PathOf("orders"))) Assert.NotNull(bare.Branches["main"]);
        Assert.Contains(server.Audit(), e => e.Command == "workspace.remote" && e.Outcome == "ok");

        // taken away: the project lives only in the server again, and its drafts are merged there
        var taken = await server.AsAdmin(HttpMethod.Put, "/api/v1/workspaces/orders/remote", """{"remote":null}""");
        Assert.Equal(HttpStatusCode.OK, taken.Response.StatusCode);
        Assert.Null(server.Store().FindProject("orders")!.Remote);
    }
}
