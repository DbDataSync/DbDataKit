using DbDataKit.Config.Git;

namespace DbDataKit.Server;

/// <summary>Who made a change to the console's configuration files: a person by id and name, or the console itself.</summary>
public sealed record ConfigActor(string Id, string Name)
{
    /// <summary>The console's own changes, made by no request (a migration of a file, a clean-up after a removal).</summary>
    public static readonly ConfigActor Console = new("console", "the console");

    /// <summary>The author a commit names: the person's name, with the id as the address so two people of one name are told apart.</summary>
    public GitAuthor Author => new(Name, $"{Id}@dbdatakit.console");
}

/// <summary>
/// The console's directory kept as a git repository: its configuration files (connections, the install agent policy, the bindings, the agents'
/// definitions and skills, the alert rules) are committed at each change the console makes, naming who made it, so an administrator can see every change and undo
/// one. The file <c>.gitignore</c> the console writes lets in only those files: the state database, the certificate, the secret store and the
/// knowledge projects (git repositories of their own) never enter it. Its <c>.gitattributes</c> marks every file as not text, so git stores and writes
/// back each file byte for byte, whatever the machine's git settings (no line endings changed on Windows). A file changed on the machine by hand stays uncommitted until an administrator
/// commits it or reverts it from the screen. A commit that fails is logged and never fails the change it records: the file on disk is the configuration.
/// Design: DbDataKit/README.md#configuration-history
/// </summary>
public sealed class ConsoleConfigRepository
{
    /// <summary>The paths kept in git, relative to the console's directory; a folder ends in <c>/</c>.</summary>
    public static readonly string[] Kept = ["connections/", "agents/", "skills/", "agent-policy.yml", "bindings.yml", "alerts.yml", ConsoleOutbound.FileName, DbDataKit.Trust.TrustPolicy.FileName, ServersFolder];

    /// <summary>The folder of the servers' configuration folders: <c>servers/&lt;instance id&gt;/</c> holds the files one server runs from (<see cref="ConsoleConfigDistribution"/>).</summary>
    public const string ServersFolder = "servers/";

    private static readonly AsyncLocal<ConfigActor?> Ambient = new();
    private readonly Lazy<GitCommitService?> git;
    private readonly ILogger? logger;

    public ConsoleConfigRepository(string directory, ILogger<ConsoleConfigRepository>? logger = null)
    {
        Directory = directory;
        this.logger = logger;
        git = new Lazy<GitCommitService?>(Open);
    }

    /// <summary>The console's directory, the repository's root.</summary>
    public string Directory { get; }

    /// <summary>
    /// The person a request acts for, set by the console for the length of each signed-in request; the writers of configuration files read it, so a
    /// change made by a screen or an API call is committed in that person's name and one made with no request in the console's.
    /// </summary>
    public static ConfigActor? Current
    {
        get => Ambient.Value;
        set => Ambient.Value = value;
    }

    /// <summary>The text of the <c>.gitignore</c> the console keeps: everything out, then each kept path in.</summary>
    public static string IgnoreText() =>
        "# Written by the console: only its configuration files are kept in git; the state, the certificate and the secrets never are.\n/*\n!/.gitignore\n!/.gitattributes\n"
        + string.Concat(Kept.Select(k => $"!/{k}\n"));

    /// <summary>
    /// The text of the <c>.gitattributes</c> the console keeps: no file is text to git, so a commit stores the bytes on disk and a revert writes the same
    /// bytes back, whatever <c>core.autocrlf</c> the machine sets.
    /// </summary>
    public static string AttributesText() =>
        "# Written by the console: every file is kept and written back byte for byte, with no line endings changed.\n* -text\n";

    private GitCommitService? Open()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            var ignore = Path.Combine(Directory, ".gitignore");
            var created = !GitCommitService.IsRepositoryAt(Directory);
            var attributes = Path.Combine(Directory, ".gitattributes");
            var rules = new List<string>();
            if (!File.Exists(ignore) || File.ReadAllText(ignore) != IgnoreText()) { File.WriteAllText(ignore, IgnoreText()); rules.Add(ignore); }
            if (!File.Exists(attributes) || File.ReadAllText(attributes) != AttributesText()) { File.WriteAllText(attributes, AttributesText()); rules.Add(attributes); }
            var service = new GitCommitService(Directory);
            service.Committed += () => Committed?.Invoke();
            if (created) service.CommitAll("The console's configuration as it was when it was first kept in git", ConfigActor.Console.Author);
            else if (rules.Count > 0) service.CommitChanges(rules, "Update the rules of what the console keeps in git and how", ConfigActor.Console.Author);
            return service;
        }
        catch (Exception ex)
        {
            // recovery: the console works on without committing its configuration
            logger?.LogError(ex, "The console's directory {Directory} could not be kept as a git repository; changes to its configuration files are not committed", Directory);
            return null;
        }
    }

    /// <summary>Whether the repository could be opened; when it could not, the screen says why and changes are still saved.</summary>
    public bool Available => git.Value is not null;

    /// <summary>
    /// Commits <paramref name="files"/> (absolute paths of kept files, written or deleted) with <paramref name="message"/>, in the name of
    /// <paramref name="actor"/>, the request's person (<see cref="Current"/>) or the console. Returns the new commit's sha, or null when nothing changed
    /// or the commit failed (the failure is logged).
    /// </summary>
    public string? Commit(IReadOnlyCollection<string> files, string message, ConfigActor? actor = null)
    {
        if (git.Value is not { } service) return null;
        var who = actor ?? Current ?? ConfigActor.Console;
        try { return service.CommitChanges(files, message, who.Author); }
        catch (Exception ex)
        {
            // recovery: the change is saved; only its commit is missing
            logger?.LogError(ex, "The change '{Message}' by {Actor} was saved but not committed to the console's configuration repository", message, who.Id);
            return null;
        }
    }

    /// <summary>
    /// Commits <paramref name="files"/> in the name of <paramref name="author"/> as git names it: a change a server made to its own files, taken into the
    /// repository in the name the server recorded. Returns the sha, or null when nothing changed or the commit failed (the failure is logged).
    /// </summary>
    public string? CommitAs(IReadOnlyCollection<string> files, string message, GitAuthor author)
    {
        if (git.Value is not { } service) return null;
        try { return service.CommitChanges(files, message, author); }
        catch (Exception ex)
        {
            // recovery: the change is saved; only its commit is missing
            logger?.LogError(ex, "The change '{Message}' by {Author} was saved but not committed to the console's configuration repository", message, author.Name);
            return null;
        }
    }

    /// <summary>Raised after each commit that recorded something (a change, a revert, the changes made by hand).</summary>
    public event Action? Committed;

    /// <summary>The text of every file under <paramref name="prefix"/> at commit <paramref name="sha"/>, by its path in the repository.</summary>
    public IReadOnlyDictionary<string, string> FilesAt(string prefix, string sha) => git.Value?.GetTextFilesAt(prefix, sha) ?? new Dictionary<string, string>();

    /// <summary>The commits of the console's configuration, newest first, optionally only those that touched <paramref name="path"/>.</summary>
    public IReadOnlyList<CommitInfo> History(string? path = null, int limit = 50) => git.Value?.GetHistory(path ?? "", limit) ?? [];

    /// <summary>What one commit changed.</summary>
    public ConfigDiff? Diff(string sha) => git.Value?.GetCommitDiff("", sha);

    /// <summary>The kept files changed on disk that no commit has taken: edits made on the machine by hand.</summary>
    public IReadOnlyList<UncommittedFile> Uncommitted() => git.Value?.GetUncommitted() ?? [];

    /// <summary>Commits every change made by hand, in the name of the administrator who accepts them.</summary>
    public string? CommitUncommitted(ConfigActor actor, string? note) =>
        git.Value?.CommitAll(string.IsNullOrWhiteSpace(note) ? "Changes made on the machine, committed from the console" : note.Trim(), actor.Author);

    /// <summary>Undoes one commit with a new commit in the name of <paramref name="actor"/>; the files are written back to disk.</summary>
    public string? Revert(string sha, ConfigActor actor)
    {
        if (git.Value is not { } service) return null;
        var shortSha = sha[..Math.Min(7, sha.Length)];
        return service.Revert(sha, $"Undo {shortSha}", actor.Author);
    }
}
