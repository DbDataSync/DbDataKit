using System.Text.Json;
using System.Text.RegularExpressions;
using DbDataKit.Config.Git;

namespace DbDataKit.Authoring;

/// <summary>One person's draft of a workspace, every project of it: a git worktree on a branch of its own, in a folder the server owns.</summary>
/// <param name="Id">What the API calls it: the owner and the name, <c>ada-new-orders</c>.</param>
/// <param name="Project">The workspace it is a draft of (the git repository the server hosts under that id); each of the workspace's projects reaches it.</param>
/// <param name="Owner">The owner's id as the token carries it; only they run commands in it.</param>
/// <param name="Branch">The branch the draft is committed on, <c>ws/&lt;id&gt;</c>.</param>
/// <param name="OwnerName">The owner as people read them.</param>
/// <param name="Name">The name the owner gave it.</param>
/// <param name="Base">The commit the draft started at.</param>
/// <param name="Created">When it was made.</param>
/// <remarks>
/// <see cref="Base"/> moves when the draft is updated from its project (<see cref="GitWorkspaceOperations.Pull"/>), so the draft's changes are its own and not what the update brought.
/// While an update has files to resolve, <see cref="Updating"/> is the project's commit being taken in and <see cref="Conflicts"/> the files that conflicted; the commit that ends the update
/// makes <see cref="Updating"/> the base.
/// </remarks>
public sealed record Workspace(string Id, string Project, string Owner, string OwnerName, string Name, string Branch, string Base, DateTimeOffset Created)
{
    /// <summary>The project's commit an update in progress takes in; null when no update waits on the person.</summary>
    public string? Updating { get; init; }

    /// <summary>The files the update in progress left to resolve; empty when none.</summary>
    public IReadOnlyList<string> Conflicts { get; init; } = [];

    /// <summary>What the draft's changes are counted from: the commit an update in progress takes in, else where the draft started or was last updated to.</summary>
    public string ChangesFrom => Updating ?? Base;
}

/// <summary>
/// Workspaces of a server (plan 13, W02; plan 22a, GP30): authoring happens in a git worktree per person and name, never in the checkout the scheduler and the deploys read, so a draft cannot change what runs. A workspace
/// starts at the commit the project's checkout is at; it is listed, and abandoned (the worktree and its branch removed) by its owner. What is in <c>workspaces/&lt;project&gt;/</c> of the server's directory: the worktree
/// folder <c>&lt;id&gt;</c>, a record <c>&lt;id&gt;.json</c> beside it that says whose it is, and, once something needs it, the draft's scratch folder <c>&lt;id&gt;.scratch</c> (<see cref="ScratchOf"/>). The store knows nothing of what a project is (a Build project, an app, an agent); it needs a git repository and a folder.
/// </summary>
public sealed partial class Workspaces(string serverDirectory, TimeProvider clock)
{
    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,31}$")]
    private static partial Regex NamePattern();

    public static bool IsValidName(string name) => NamePattern().IsMatch(name);

    private string FolderOf(string project) => Path.Combine(serverDirectory, DbDataKit.Recovery.RecoveryFiles.WorkspaceWorkspacesFolder, project);

    /// <summary>The folder commands run in for this workspace.</summary>
    public string RootOf(Workspace workspace) => Path.Combine(FolderOf(workspace.Project), workspace.Id);

    /// <summary>
    /// The draft's scratch folder: files the server makes for the draft that are not the project's own (Build's sample data, say), kept beside the worktree so that no commit of the draft can take them,
    /// and removed with the draft (<see cref="Abandon"/>). It is not made here; whoever writes into it makes it.
    /// </summary>
    public string ScratchOf(Workspace workspace) => Path.Combine(FolderOf(workspace.Project), workspace.Id + ScratchSuffix);

    private const string ScratchSuffix = ".scratch";

    /// <summary>Makes the workspace. Throws <see cref="ArgumentException"/> for a name that is not valid or already taken and <see cref="GitWorktreeException"/> when git cannot make it (the project is not a repository, say).</summary>
    public Workspace Create(string project, string projectRoot, string ownerId, string ownerName, string name)
    {
        if (!IsValidName(name)) throw new ArgumentException($"'{name}' is not a workspace name: lower-case letters, digits, '-' and '_', at most 32.");
        if (!GitCommitService.IsRepositoryAt(projectRoot)) throw new GitWorktreeException("This project is not a git repository, so it has no workspaces.");
        var id = $"{Slug(ownerId)}-{name}";
        if (Find(project, id) is not null) throw new ArgumentException($"You already have a workspace called '{name}'.");
        var branch = $"ws/{id}";
        var folder = Path.Combine(FolderOf(project), id);
        var start = GitWorktrees.Add(projectRoot, branch, folder);
        var scratch = folder + ScratchSuffix;
        if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);   // left by an earlier draft of the same name whose removal stopped part way
        var workspace = new Workspace(id, project, ownerId, ownerName, name, branch, start, clock.GetUtcNow());
        File.WriteAllText(RecordOf(project, id), JsonSerializer.Serialize(workspace));
        return workspace;
    }

    public IReadOnlyList<Workspace> List(string project)
    {
        var folder = FolderOf(project);
        if (!Directory.Exists(folder)) return [];
        var found = new List<Workspace>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.Ordinal))
        {
            try
            {
                if (JsonSerializer.Deserialize<Workspace>(File.ReadAllText(file)) is { } w && Directory.Exists(Path.Combine(folder, w.Id))) found.Add(w);
            }
            catch (JsonException) { }
        }
        return found;
    }

    public Workspace? Find(string project, string id) => List(project).FirstOrDefault(w => w.Id == id);

    /// <summary>Writes the record of a draft that changed (its base after an update, an update that waits on the person); its folder and branch are as they are.</summary>
    public Workspace Save(Workspace workspace)
    {
        if (Find(workspace.Project, workspace.Id) is null) throw new ArgumentException($"There is no workspace '{workspace.Id}' in '{workspace.Project}'.");
        File.WriteAllText(RecordOf(workspace.Project, workspace.Id), JsonSerializer.Serialize(workspace));
        return workspace;
    }

    /// <summary>Removes the scratch folder, the worktree, its branch and its record. Whatever was committed there and not merged is gone with the branch.</summary>
    /// <remarks>The scratch folder goes first, so a file in it that cannot be deleted stops the removal with the draft still whole.</remarks>
    public void Abandon(Workspace workspace, string projectRoot)
    {
        var scratch = ScratchOf(workspace);
        if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true);
        GitWorktrees.Remove(projectRoot, workspace.Branch, RootOf(workspace));
        var record = RecordOf(workspace.Project, workspace.Id);
        if (File.Exists(record)) File.Delete(record);
    }

    private string RecordOf(string project, string id) => Path.Combine(FolderOf(project), id + ".json");

    private static string Slug(string text) => Regex.Replace(text.ToLowerInvariant(), "[^a-z0-9_-]+", "-").Trim('-') is { Length: > 0 } s ? s[..Math.Min(s.Length, 24)] : "user";
}
