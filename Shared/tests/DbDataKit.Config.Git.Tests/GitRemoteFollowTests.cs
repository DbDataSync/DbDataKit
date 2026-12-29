using DbDataKit.Config.Git;
using DbDataKit.Hosting;
using DbDataKit.Secrets;
using DbDataKit.Testing.Git;
using LibGit2Sharp;
using Xunit;

namespace DbDataKit.Config.Git.Tests;

/// <summary>
/// A checkout that follows a git remote: given a remote without losing a commit, a draft updated from it (a conflict left for the person, or undone), the login read from a reference of the
/// kinds the service takes, and the health line of a repository's push.
/// </summary>
public sealed class GitRemoteFollowTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("dbdata-git-follow-").FullName;
    private readonly GitAuthor _ada = new("Ada", "ada@example.com");

    public void Dispose()
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(_root, true);
        }
        catch (IOException) { }
    }

    private string NewRepository(string name, params (string File, string Text)[] files)
    {
        var path = Path.Combine(_root, name);
        Repository.Init(path);
        using var repo = new Repository(path);
        foreach (var (file, text) in files) File.WriteAllText(Path.Combine(path, file), text);
        Commands.Stage(repo, "*");
        var who = new Signature("Root", "root@example.com", DateTimeOffset.Now);
        repo.Commit("first", who, who);
        return path;
    }

    private static string CommitIn(string path, string file, string text, string message)
    {
        File.WriteAllText(Path.Combine(path, file), text);
        using var repo = new Repository(path);
        Commands.Stage(repo, file);
        var who = new Signature("Root", "root@example.com", DateTimeOffset.Now);
        return repo.Commit(message, who, who).Sha;
    }

    private static string? TipOf(string path, string branch)
    {
        using var repo = new Repository(path);
        return repo.Branches[branch]?.Tip?.Sha;
    }

    private static string Read(string path) => File.ReadAllText(path).ReplaceLineEndings("\n");

    [Fact]
    public void A_project_given_an_empty_remote_pushes_its_commits_there()
    {
        var project = NewRepository("project", ("a.txt", "one\n"));
        var bare = Path.Combine(_root, "remote.git");
        Repository.Init(bare, isBare: true);
        string? connected = null;

        var done = GitRemote.Attach(project, bare, "main", beforeConnect: address => connected = address);

        Assert.Equal(GitAttachOutcome.Pushed, done.Outcome);
        Assert.Equal("main", done.Branch);
        Assert.Equal(done.Head, TipOf(bare, "main"));
        Assert.Equal(bare, connected);
    }

    [Fact]
    public void A_project_given_a_remote_that_is_ahead_moves_forward_and_one_that_differs_is_refused_unchanged()
    {
        var upstream = NewRepository("upstream", ("a.txt", "one\n"));
        var project = Path.Combine(_root, "project");
        Repository.Clone(upstream, project);
        var ahead = CommitIn(upstream, "b.txt", "two\n", "ahead");

        var moved = GitRemote.Attach(project, upstream, null);
        Assert.Equal(GitAttachOutcome.Updated, moved.Outcome);
        Assert.Equal(ahead, moved.Head);
        Assert.Equal("two\n", Read(Path.Combine(project, "b.txt")));

        CommitIn(upstream, "c.txt", "upstream\n", "theirs");
        var mine = CommitIn(project, "d.txt", "project\n", "mine");
        var refused = Assert.Throws<GitRemoteException>(() => GitRemote.Attach(project, upstream, null));
        Assert.Contains("both have commits the other does not", refused.Message);
        using var repo = new Repository(project);
        Assert.Equal(mine, repo.Head.Tip.Sha);
    }

    [Theory]
    [InlineData("https://ada:ghp_secret@github.com/acme/orders.git")]
    [InlineData("http://ada@example.com/orders.git")]
    public void An_address_with_a_login_in_it_is_refused_without_showing_the_login(string url)
    {
        var refused = Assert.Throws<GitRemoteException>(() => GitRemote.RefuseLogin(url));
        Assert.Contains("secret reference", refused.Message);
        Assert.DoesNotContain("ghp_secret", refused.Message);
        GitRemote.RefuseLogin("git@github.com:acme/orders.git");   // ssh's user is not a login
        GitRemote.RefuseLogin("https://github.com/acme/orders.git");
    }

    private (string Checkout, string Draft, string Base) WithDraft()
    {
        var checkout = NewRepository("checkout", ("a.txt", "one\ntwo\nthree\n"), ("b.txt", "keep\n"));
        var draft = Path.Combine(_root, "draft");
        GitWorktrees.Add(checkout, "ws/ada-draft", draft);
        return (checkout, draft, TipOf(checkout, "master") ?? TipOf(checkout, "main")!);
    }

    private static string Branch(string checkout) { using var repo = new Repository(checkout); return repo.Head.FriendlyName; }

    [Fact]
    public void A_draft_is_updated_from_its_project_forward_or_by_a_merge_and_says_how_far_behind_it_was()
    {
        var (checkout, draft, _) = WithDraft();
        Assert.Equal(GitPullStatus.UpToDate, GitWorkspaceOperations.Pull(draft, TipOf(checkout, Branch(checkout))!, _ada).Status);

        var theirs = CommitIn(checkout, "c.txt", "new\n", "project moved");
        Assert.Equal(1, GitWorkspaceOperations.Behind(draft, theirs));
        var forward = GitWorkspaceOperations.Pull(draft, theirs, _ada);
        Assert.Equal(GitPullStatus.FastForward, forward.Status);
        Assert.Equal(theirs, forward.Sha);
        Assert.Equal(0, GitWorkspaceOperations.Behind(draft, theirs));

        Assert.NotNull(CommitDraft(draft, "b.txt", "mine\n"));
        var more = CommitIn(checkout, "d.txt", "more\n", "project moved again");
        var merged = GitWorkspaceOperations.Pull(draft, more, _ada);
        Assert.Equal(GitPullStatus.Merged, merged.Status);
        Assert.Equal("more\n", Read(Path.Combine(draft, "d.txt")));
        Assert.Equal("mine\n", Read(Path.Combine(draft, "b.txt")));
    }

    private string? CommitDraft(string draft, string file, string text)
    {
        File.WriteAllText(Path.Combine(draft, file), text);
        return GitWorkspaceOperations.Commit(draft, "change " + file, _ada);
    }

    [Fact]
    public void A_conflicting_update_waits_for_the_person_refuses_a_commit_with_markers_left_and_is_finished_by_a_commit_or_undone()
    {
        var (checkout, draft, _) = WithDraft();
        CommitDraft(draft, "a.txt", "one\nDRAFT\nthree\n");
        var theirs = CommitIn(checkout, "a.txt", "one\nPROJECT\nthree\n", "project changed a");

        var pulled = GitWorkspaceOperations.Pull(draft, theirs, _ada);
        Assert.Equal(GitPullStatus.Conflicts, pulled.Status);
        Assert.Equal(["a.txt"], pulled.Conflicts);
        Assert.True(GitWorkspaceOperations.IsUpdating(draft));
        Assert.Equal(["a.txt"], GitWorkspaceOperations.Unresolved(draft, pulled.Conflicts));
        Assert.Throws<GitOperationException>(() => GitWorkspaceOperations.Pull(draft, theirs, _ada));   // one update at a time

        // undone: the draft is as it was
        GitWorkspaceOperations.AbortPull(draft);
        Assert.False(GitWorkspaceOperations.IsUpdating(draft));
        Assert.Equal("one\nDRAFT\nthree\n", Read(Path.Combine(draft, "a.txt")));

        // again, resolved and committed: the commit has both parents, so the draft is no longer behind
        pulled = GitWorkspaceOperations.Pull(draft, theirs, _ada);
        var markers = Assert.Throws<GitOperationException>(() => GitWorkspaceOperations.Commit(draft, "resolve", _ada, pulled.Conflicts));
        Assert.Contains("a.txt", markers.Message);
        File.WriteAllText(Path.Combine(draft, "a.txt"), "one\nBOTH\nthree\n");
        Assert.Empty(GitWorkspaceOperations.Unresolved(draft, pulled.Conflicts));
        Assert.NotNull(GitWorkspaceOperations.Commit(draft, "resolve", _ada, pulled.Conflicts));
        Assert.False(GitWorkspaceOperations.IsUpdating(draft));
        Assert.Equal(0, GitWorkspaceOperations.Behind(draft, theirs));
    }

    private sealed class Secrets(Dictionary<string, string> values) : ISecretResolver
    {
        public ValueTask<SecretValue> ResolveAsync(SecretRef reference, CancellationToken ct = default) =>
            values.TryGetValue(Text(reference), out var value) ? ValueTask.FromResult(SecretValue.From(value)) : throw new SecretNotFoundException(Text(reference), "the vault has no such secret.");

        private static string Text(SecretRef reference) => $"{reference.Kind.ToString().ToLowerInvariant()}:{reference.Target}";
    }

    [Fact]
    public async Task A_login_is_read_from_a_reference_of_the_kinds_the_service_takes_and_a_missing_one_is_named_without_a_value()
    {
        var secrets = new Secrets(new() { ["vault:git/acme#token"] = "ada:ghp_Value", ["secret:git"] = "ghp_Other" });

        var read = await GitCredential.ResolveAsync(secrets, "vault:git/acme#token", [SecretRefKind.Vault], TestContext.Current.CancellationToken);
        Assert.Equal(("ada", "ghp_Value"), (read.Username, read.Token));

        var kind = await Assert.ThrowsAsync<GitRemoteException>(() => GitCredential.ResolveAsync(secrets, "secret:git", [SecretRefKind.Vault], TestContext.Current.CancellationToken));
        Assert.Contains("vault:", kind.Message);
        Assert.DoesNotContain("ghp_Other", kind.Message);
        var missing = await Assert.ThrowsAsync<GitRemoteException>(() => GitCredential.ResolveAsync(secrets, "vault:git/other#token", [SecretRefKind.Vault], TestContext.Current.CancellationToken));
        Assert.Contains("vault:git/other#token", missing.Message);
        await Assert.ThrowsAsync<GitRemoteException>(() => GitCredential.ResolveAsync(secrets, "ghp_pasted", null, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task The_health_line_of_a_push_is_degraded_while_it_fails_and_never_unhealthy()
    {
        Assert.Equal(HealthStatus.Healthy, GitRemoteProbe.Line(null).Status);
        var failing = GitRemoteProbe.Line(new GitPushStatus("https://example.com/c.git", true, null, DateTimeOffset.UnixEpoch, "the remote refused the login.", null));
        Assert.Equal((GitRemoteProbe.LineName, HealthStatus.Degraded), (failing.Name, failing.Status));
        Assert.Contains("the remote refused the login.", failing.Detail);
        Assert.Contains("The commits stand", failing.Detail);
        var pushed = await new GitRemoteProbe(() => new GitPushStatus("https://example.com/c.git", false, DateTimeOffset.UnixEpoch, null, null, "abcdef0123456789")).CheckAsync(TestContext.Current.CancellationToken);
        Assert.Equal(HealthStatus.Healthy, pushed.Status);
        Assert.Contains("abcdef01", pushed.Detail);
    }

    [Fact]
    public void A_project_is_given_an_authenticated_remote_and_cloned_from_it_with_the_login_kept_out_of_its_config()
    {
        using var server = new AuthenticatedGitServer("ada", "ghp_FollowToken0123");
        var url = server.CreateBare("orders");
        var seed = NewRepository("seed", ("a.txt", "one\n"));
        GitRemote.Attach(seed, url, "main", new GitCredential("ada", "ghp_FollowToken0123", "test"));

        var clone = Path.Combine(_root, "clone");
        var cloned = GitRemote.CloneOrUpdate(url, "main", clone, new GitCredential("ada", "ghp_FollowToken0123", "test"));
        Assert.Equal(TipOf(seed, Branch(seed)), cloned.Head);
        Assert.DoesNotContain("ghp_FollowToken0123", File.ReadAllText(Path.Combine(clone, ".git", "config")));
    }
}
