using DbDataKit.Config.Git;

namespace DbDataKit.Server.Tests;

/// <summary>The console's configuration files kept in git: each change a commit naming its author, a hand edit shown as uncommitted, a commit undone.</summary>
public sealed class ConsoleConfigRepositoryTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-config-git-" + Guid.NewGuid().ToString("N")[..8]);

    public void Dispose()
    {
        TestFolders.Delete(directory);
    }

    private string Write(string relative, string text)
    {
        var path = Path.Combine(directory, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void A_change_is_a_commit_with_its_author_and_the_state_and_secrets_never_enter_it()
    {
        Write("state.db", "not configuration");
        Write("secrets.json", "a secret");
        var config = new ConsoleConfigRepository(directory);
        Assert.True(config.Available);

        var file = Write("connections/crm.yml", "connection: 2\nname: crm\n");
        var sha = config.Commit([file], "Add the connection 'crm'", new ConfigActor("u1", "Ana"));

        Assert.NotNull(sha);
        var last = config.History().First();
        Assert.Equal(("Add the connection 'crm'", "Ana"), (last.Message, last.AuthorName));
        Assert.DoesNotContain(config.Uncommitted(), f => f.Path is "state.db" or "secrets.json");
        Assert.Empty(config.Uncommitted());
    }

    [Fact]
    public void A_change_made_with_no_request_is_the_consoles_own()
    {
        var config = new ConsoleConfigRepository(directory);
        var file = Write("agent-policy.yml", "agent-policy: 1\n");
        config.Commit([file], "Change the install agent policy");
        Assert.Equal("the console", config.History().First().AuthorName);
    }

    [Fact]
    public void A_hand_edit_shows_as_uncommitted_until_an_administrator_commits_it()
    {
        var config = new ConsoleConfigRepository(directory);
        var file = Write("bindings.yml", "bindings: 1\n");
        config.Commit([file], "Change the bindings", new ConfigActor("u1", "Ana"));

        File.WriteAllText(file, "bindings: 1\n# by hand\n");

        var changed = Assert.Single(config.Uncommitted());
        Assert.Equal(("bindings.yml", ConfigChangeKind.Modified), (changed.Path, changed.Kind));
        Assert.NotNull(config.CommitUncommitted(new ConfigActor("u2", "Bob"), null));
        Assert.Empty(config.Uncommitted());
        Assert.Equal("Bob", config.History().First().AuthorName);
    }

    [Fact]
    public void Reverting_a_commit_restores_the_file()
    {
        var config = new ConsoleConfigRepository(directory);
        var file = Write("connections/crm.yml", "connection: 2\nname: crm\nhost: a\n");
        config.Commit([file], "Add the connection 'crm'", new ConfigActor("u1", "Ana"));
        File.WriteAllText(file, "connection: 2\nname: crm\nhost: b\n");
        var change = config.Commit([file], "Change the connection 'crm'", new ConfigActor("u1", "Ana"))!;

        Assert.NotNull(config.Revert(change, new ConfigActor("u2", "Bob")));

        Assert.Equal("connection: 2\nname: crm\nhost: a\n", File.ReadAllText(file));
        Assert.Equal("Bob", config.History().First().AuthorName);
    }

    [Fact]
    public void A_revert_writes_back_the_committed_bytes_whatever_the_machines_line_ending_setting()
    {
        var config = new ConsoleConfigRepository(directory);
        Assert.True(config.Available);
        // git for Windows sets core.autocrlf=true; the repository's own .gitattributes must win over it
        using (var repository = new LibGit2Sharp.Repository(directory)) repository.Config.Set("core.autocrlf", true);
        var lf = Write("connections/crm.yml", "connection: 2\nname: crm\nhost: a\n");
        var crlf = Write("bindings.yml", "bindings: 1\r\nkeep: crlf\r\n");
        config.Commit([lf, crlf], "Add the connection 'crm' and the bindings", new ConfigActor("u1", "Ana"));
        File.WriteAllText(lf, "connection: 2\nname: crm\nhost: b\n");
        File.WriteAllText(crlf, "bindings: 1\r\nkeep: changed\r\n");
        var change = config.Commit([lf, crlf], "Change both", new ConfigActor("u1", "Ana"))!;

        Assert.NotNull(config.Revert(change, new ConfigActor("u2", "Bob")));

        Assert.Equal("connection: 2\nname: crm\nhost: a\n"u8.ToArray(), File.ReadAllBytes(lf));
        Assert.Equal("bindings: 1\r\nkeep: crlf\r\n"u8.ToArray(), File.ReadAllBytes(crlf));
        Assert.Equal(ConsoleConfigRepository.AttributesText(), File.ReadAllText(Path.Combine(directory, ".gitattributes")));
        Assert.Empty(config.Uncommitted());
    }

    [Fact]
    public void Removing_a_file_is_a_commit_too()
    {
        var config = new ConsoleConfigRepository(directory);
        var file = Write("connections/crm.yml", "connection: 2\nname: crm\n");
        config.Commit([file], "Add the connection 'crm'", new ConfigActor("u1", "Ana"));
        File.Delete(file);
        Assert.NotNull(config.Commit([file], "Remove the connection 'crm'", new ConfigActor("u1", "Ana")));
        Assert.Empty(config.Uncommitted());
    }

    [Fact]
    public void A_folder_is_committed_with_every_file_in_it_and_a_path_never_kept_and_now_gone_commits_nothing()
    {
        var config = new ConsoleConfigRepository(directory);
        Assert.True(config.Available);   // opened first, so the files below are new to it
        Write("agents/helper/agent.yml", "agent: 1\nname: helper\n");
        Write("agents/helper/instructions/role.md", "You help.\n");

        var sha = config.Commit([Path.Combine(directory, "agents", "helper"), Path.Combine(directory, "skills")], "Install the build helper agent", new ConfigActor("u1", "Ana"));

        Assert.NotNull(sha);
        Assert.Empty(config.Uncommitted());
        Assert.Equal(["agents/helper/agent.yml", "agents/helper/instructions/role.md"], config.Diff(sha!)!.Changes.Select(f => f.Path).Order(StringComparer.Ordinal));
        Assert.Null(config.Commit([Path.Combine(directory, "connections", "never.yml")], "Remove the connection 'never'"));
    }
}
