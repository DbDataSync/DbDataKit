using System.Text.RegularExpressions;
using DbDataKit.Apps;
using DbDataKit.Authoring;
using DbDataKit.Config.Git;
using DbDataKit.State;

namespace DbDataKit.Authoring.Server;

/// <summary>Why a project could not be made or added, in a sentence a person can read; <see cref="Status"/> is the HTTP status the route answers with.</summary>
public sealed class WorkspaceProjectException(string message, int status, Exception? inner = null) : Exception(message, inner)
{
    public int Status { get; } = status;
}

/// <summary>Where a project's checkout stands against its git remote, as the server last fetched it.</summary>
/// <param name="At">When the fetch was tried.</param>
/// <param name="Head">The commit the checkout is at after it (the remote's branch, when the fetch worked).</param>
/// <param name="Moved">Whether that fetch brought new commits.</param>
/// <param name="Failure">Why the fetch failed, in a sentence with no login in it; null when it worked.</param>
public sealed record WorkspaceRemoteFetch(DateTimeOffset At, string? Head, bool Moved, string? Failure);

/// <summary>One project of a hosted workspace as the server serves it, or why the workspace serves none (its workspace file is missing or does not read).</summary>
public sealed record HostedProject(WorkspaceProjectRow Workspace, WorkspaceProject Project, AuthoringProject Served);

/// <summary>A workspace this server hosts, with its projects as its workspace file lists them, or the sentence that says why the file does not read.</summary>
public sealed record HostedWorkspace(WorkspaceProjectRow Row, string Root, WorkspaceLayout? File, string? Problem);

/// <summary>
/// The workspaces this server hosts and their projects (plan 22a GP31), kept in the <c>workspace</c> state module and served to the shared authoring calls (<see cref="IAuthoringProjects"/>, GP30). A workspace is a git
/// repository: one the server made in <c>projects/&lt;id&gt;</c> of its directory, one cloned there from a git remote, or one already on this machine that an operator added by path. Its projects are
/// the folders its workspace file (<see cref="WorkspaceLayout"/>, <c>workspace.yaml</c> at the repository's root) lists, each with a kind; a repository without the file is refused, naming the file.
/// A project is named by its workspace and its name, which is unique in its workspace only: two workspaces may each hold a project called <c>models</c>.
/// Design: DbDataWorkspace/README.md#workspaces-and-projects
/// <para>
/// A project that follows a git remote (<see cref="WorkspaceProjectRemote"/>) is cloned and fetched through the server's outbound list (operation <c>git.fetch</c>), its drafts are pushed there
/// (<c>git.push</c>), and its checkout is only ever the remote's branch. The remote's login is a <c>vault:</c> reference, read with <paramref name="secrets"/> each time the server connects and
/// kept nowhere: not in the state, the settings or the repository's <c>.git/config</c>.
/// Design: DbDataWorkspace/README.md#a-project-that-follows-a-git-remote
/// </para>
/// </summary>
/// <param name="directory">The server's volume, where <c>projects/</c> is.</param>
/// <param name="store">The server's state: the projects.</param>
/// <param name="registry">The kinds this server hosts.</param>
/// <param name="secrets">Reads the remote's login from its reference (the server's vaults); null: a remote that needs a login cannot be followed.</param>
/// <param name="outbound">The server's outbound list, which every clone, fetch and push goes through; null: no check.</param>
/// <param name="clock">The clock of the fetch record.</param>
public sealed partial class WorkspaceProjects(string directory, WorkspaceStore store, ProjectKinds? registry = null, DbDataKit.Secrets.ISecretResolver? secrets = null,
    DbDataKit.Outbound.OutboundGate? outbound = null, TimeProvider? clock = null) : IAuthoringProjects
{
    private readonly object gate = new();

    /// <summary>The kinds of secret reference a remote's login may be: a vault's only, so the Workspace holds no login.</summary>
    public static IReadOnlyList<DbDataKit.Secrets.SecretRefKind> CredentialKinds { get; } = [DbDataKit.Secrets.SecretRefKind.Vault];

    /// <summary>How long a fetch answers for: a project's screen asks again within it and is given the last fetch, so opening a page does not reach the remote each time.</summary>
    public static readonly TimeSpan FetchFreshFor = TimeSpan.FromSeconds(30);

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, WorkspaceRemoteFetch> fetches = new(StringComparer.Ordinal);
    private readonly TimeProvider time = clock ?? TimeProvider.System;

    /// <summary>The server's outbound list, for a caller that pushes a project's draft.</summary>
    public DbDataKit.Outbound.OutboundGate? Outbound => outbound;

    /// <summary>The kinds this server hosts (plan 33 SC20a): what a new project starts as and how a draft is checked are the kind's, not this class's.</summary>
    public ProjectKinds Kinds { get; } = registry ?? StandardProjectKinds.Create();

    [GeneratedRegex("^[a-z0-9][a-z0-9_-]{0,31}$")]
    private static partial Regex IdPattern();

    public static bool IsValidId(string id) => IdPattern().IsMatch(id);

    /// <summary>The checkout of a hosted workspace.</summary>
    public string RootOf(WorkspaceProjectRow workspace) => workspace.Path ?? Path.Combine(directory, DbDataKit.Recovery.RecoveryFiles.WorkspaceProjectsFolder, workspace.Id);

    /// <summary>The workspaces this server hosts, each with its workspace file as its checkout holds it now, or why that file does not read.</summary>
    public IReadOnlyList<HostedWorkspace> Workspaces() => [.. store.Projects().Select(row =>
    {
        var root = RootOf(row);
        try { return new HostedWorkspace(row, root, WorkspaceLayout.Read(root), null); }
        catch (WorkspaceLayoutException ex) { return new HostedWorkspace(row, root, null, ex.Message); }
    })];

    /// <summary>
    /// Every project the server serves, in the order of its workspaces and of their files. <paramref name="problems"/> gets a sentence, under the workspace's id, for each workspace whose file
    /// does not read.
    /// </summary>
    public IReadOnlyList<HostedProject> Projects(IDictionary<string, string>? problems = null)
    {
        var all = Workspaces();
        foreach (var w in all.Where(w => w.Problem is not null)) problems?.TryAdd(w.Row.Id, w.Problem!);
        return [.. all.Where(w => w.File is not null).SelectMany(w => w.File!.Projects.Select(p => new HostedProject(w.Row, p,
            new AuthoringProject(p.Name, w.Root, w.Row.Remote?.Url) { Workspace = w.Row.Id, Folder = p.Path, Kind = p.Kind })))];
    }

    /// <summary>The project <paramref name="project"/> of the workspace <paramref name="workspace"/>, or null.</summary>
    public HostedProject? FindHosted(string workspace, string project)
    {
        if (store.FindProject(workspace) is not { } row) return null;
        var root = RootOf(row);
        WorkspaceLayout file;
        try { file = WorkspaceLayout.Read(root); }
        catch (WorkspaceLayoutException) { return null; }   // recovery: a workspace whose file does not read serves no project; the list of workspaces says why
        return file.Projects.FirstOrDefault(p => p.Name == project) is { } found
            ? new HostedProject(row, found, new AuthoringProject(found.Name, root, row.Remote?.Url) { Workspace = row.Id, Folder = found.Path, Kind = found.Kind })
            : null;
    }

    public AuthoringProject? Find(string workspace, string project) => FindHosted(workspace, project)?.Served;

    public AuthoringProject? FindWorkspace(string workspace) =>
        store.FindProject(workspace) is { } row ? new AuthoringProject(row.Id, RootOf(row), row.Remote?.Url) { Workspace = row.Id } : null;

    /// <summary>The login of the workspace's remote, read from its reference now; null for a workspace with no remote or a remote that needs none.</summary>
    public GitCredential? CredentialFor(AuthoringProject project) => store.FindProject(project.Workspace)?.Remote is { } remote ? CredentialOf(remote) : null;

    /// <summary>Fetches the workspace's remote into its checkout (the checkout becomes the remote's branch), or, for a workspace with none, reads the commit its checkout is at.</summary>
    public string Refresh(AuthoringProject project)
    {
        if (store.FindProject(project.Workspace) is not { Remote: { } remote } row) return GitWorktrees.TipOf(project.Root, CurrentBranch(project.Root)) ?? throw new GitOperationException("The project has no commit yet.");
        var fetched = Fetch(row, remote);
        return fetched.Failure is null ? fetched.Head! : throw new GitRemoteException(fetched.Failure);
    }

    /// <summary>
    /// Where a project stands against its remote: the last fetch when it is newer than <see cref="FetchFreshFor"/>, else a new fetch. Null for a project with no remote.
    /// A fetch that fails is recorded with its reason and returned, never thrown.
    /// </summary>
    public WorkspaceRemoteFetch? FetchState(string id, bool fetch)
    {
        if (store.FindProject(id) is not { Remote: { } remote } row) return null;
        if (!fetch || (fetches.TryGetValue(id, out var last) && time.GetUtcNow() - last.At < FetchFreshFor)) return fetches.GetValueOrDefault(id);
        return Fetch(row, remote);
    }

    private WorkspaceRemoteFetch Fetch(WorkspaceProjectRow row, WorkspaceProjectRemote remote)
    {
        var root = RootOf(row);
        var before = GitWorktrees.TipOf(root, CurrentBranch(root));
        WorkspaceRemoteFetch result;
        try
        {
            var done = GitRemote.CloneOrUpdate(remote.Url, remote.Branch, root, CredentialOf(remote), Check("git.fetch"));
            result = new WorkspaceRemoteFetch(time.GetUtcNow(), done.Head, before is not null && before != done.Head, null);
        }
        // recovery: a remote that cannot be fetched is shown with its reason on the project, and the checkout stays where it was
        catch (Exception ex) when (ex is GitRemoteException or DbDataKit.Outbound.OutboundRefusedException or LibGit2Sharp.LibGit2SharpException)
        {
            result = new WorkspaceRemoteFetch(time.GetUtcNow(), before, false, $"The remote {GitRemote.Redact(remote.Url)} could not be fetched: {ex.Message}");
        }
        fetches[row.Id] = result;
        return result;
    }

    private static string CurrentBranch(string root)
    {
        using var repo = new LibGit2Sharp.Repository(root);
        return repo.Head.FriendlyName;
    }

    private Action<string>? Check(string operation) => outbound is null ? null : address => outbound.CheckGitRemote(operation, address);

    private GitCredential? CredentialOf(WorkspaceProjectRemote remote)
    {
        if (remote.Credential is not { } reference) return null;
        if (secrets is null) throw new GitRemoteException($"The git credential '{reference}' cannot be read: this server reads no vault.");
        return GitCredential.ResolveAsync(secrets, reference, CredentialKinds).GetAwaiter().GetResult();
    }

    /// <summary>Refuses a remote that is not one: an address with a login in it, a branch name git would not take, a login that is not a vault reference.</summary>
    private static WorkspaceProjectRemote Checked(WorkspaceProjectRemote remote)
    {
        var url = remote.Url?.Trim() ?? "";
        try { GitRemote.RefuseLogin(url); }
        catch (GitRemoteException ex) { throw new WorkspaceProjectException(ex.Message, 400, ex); }
        var branch = string.IsNullOrWhiteSpace(remote.Branch) ? null : remote.Branch.Trim();
        if (branch is not null && !BranchPattern().IsMatch(branch)) throw new WorkspaceProjectException($"'{branch}' is not a branch name: letters, digits, '.', '_', '-' and '/' between parts.", 400);
        var credential = string.IsNullOrWhiteSpace(remote.Credential) ? null : remote.Credential.Trim();
        if (credential is not null && (!DbDataKit.Secrets.SecretRef.TryParse(credential, out var parsed, out var error) || parsed.Kind != DbDataKit.Secrets.SecretRefKind.Vault))
            throw new WorkspaceProjectException($"The remote's login '{credential}' is not a vault reference (vault:<connection>/<path>#<field>){(error is null ? "" : ": " + error)}. The Workspace holds no login: put the token in a vault and name it here.", 400);
        return new WorkspaceProjectRemote(url, branch, credential);
    }

    [GeneratedRegex(@"^(?!/)(?!.*//)(?!.*\.\.)[A-Za-z0-9._/-]{1,200}(?<!/)$")]
    private static partial Regex BranchPattern();

    /// <summary>
    /// Makes a project from a git remote: the remote's branch is cloned into <c>projects/&lt;id&gt;</c> through the outbound list, as the remote's login, and hosted from then on. Nothing is
    /// overwritten: an id that is taken, or a folder that is there and not empty, is refused; a remote off the outbound list is refused naming it, before anything connects.
    /// </summary>
    public WorkspaceProjectRow CreateFromRemote(string id, string kind, string? title, WorkspaceProjectRemote remote, string createdBy)
    {
        CheckId(id, kind);
        var wanted = Checked(remote);
        lock (gate)
        {
            if (store.FindProject(id) is not null) throw new WorkspaceProjectException($"This server already hosts a workspace called '{id}'.", 409);
            var folder = Path.Combine(directory, DbDataKit.Recovery.RecoveryFiles.WorkspaceProjectsFolder, id);
            if (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())
                throw new WorkspaceProjectException($"The server already has a folder for '{id}' that is not empty, so no project was made over it.", 409);
            try
            {
                var done = GitRemote.CloneOrUpdate(wanted.Url, wanted.Branch, folder, CredentialOf(wanted), Check("git.fetch"));
                CheckFile(folder);
                store.AddProject(id, kind, title, null, createdBy);
                store.SetRemote(id, wanted with { Branch = done.Branch });
                return store.FindProject(id)!;
            }
            catch (Exception ex) when (ex is GitRemoteException or DbDataKit.Outbound.OutboundRefusedException or IOException or UnauthorizedAccessException or LibGit2Sharp.LibGit2SharpException or WorkspaceProjectException)
            {
                RemoveFolder(folder);
                throw new WorkspaceProjectException($"The project could not be made from {GitRemote.Redact(wanted.Url)}: {ex.Message}", 409, ex);
            }
        }
    }

    /// <summary>
    /// Gives a project a git remote, or takes it away (<paramref name="remote"/> null: the project lives only in this server from then on, and its drafts are merged here). A project given one
    /// is brought together with it without losing a commit (<see cref="GitRemote.Attach"/>): pushed to an empty remote, moved forward to one that is ahead, refused when both have commits the
    /// other lacks. Returns the project and what was done.
    /// </summary>
    public (WorkspaceProjectRow Project, GitAttachOutcome? Outcome) SetRemote(string id, WorkspaceProjectRemote? remote)
    {
        lock (gate)
        {
            if (store.FindProject(id) is not { } row) throw new WorkspaceProjectException($"This server hosts no project '{id}'.", 404);
            if (remote is null)
            {
                store.SetRemote(id, null);
                fetches.TryRemove(id, out _);
                return (store.FindProject(id)!, null);
            }
            var wanted = Checked(remote);
            try
            {
                var done = GitRemote.Attach(RootOf(row), wanted.Url, wanted.Branch, CredentialOf(wanted), Check("git.push"));
                store.SetRemote(id, wanted with { Branch = done.Branch });
                fetches.TryRemove(id, out _);
                return (store.FindProject(id)!, done.Outcome);
            }
            catch (Exception ex) when (ex is GitRemoteException or DbDataKit.Outbound.OutboundRefusedException or LibGit2Sharp.LibGit2SharpException)
            {
                throw new WorkspaceProjectException($"The project '{id}' was not given the remote {GitRemote.Redact(wanted.Url)}: {ex.Message}", 409, ex);
            }
        }
    }

    private static void RemoveFolder(string folder)
    {
        try
        {
            if (!Directory.Exists(folder)) return;
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
            Directory.Delete(folder, true);
        }
        catch (IOException) { }   // recovery: a folder left behind is named when the id is tried again
    }

    /// <summary>
    /// Makes a new project from its kind's template (an app: the app template, plan 22a GP32, <c>DbDataKit.Apps.AppTemplate</c>; any other kind its own), with a first commit in the person's name.
    /// <list type="bullet">
    /// <item>With no <paramref name="workspace"/>, or a new one of the project's name: a new workspace of that name, the folder <c>projects/&lt;id&gt;</c> made a git repository whose workspace file lists the one project at its root (or in <paramref name="folder"/>).</item>
    /// <item>With another <paramref name="workspace"/> the server does not host yet: that workspace is made, and the project is its folder <paramref name="folder"/> (its name when not given).</item>
    /// <item>With a <paramref name="workspace"/> the server hosts: the project is added to it in the folder, with its line in the workspace file, committed on the workspace's branch. A workspace that
    /// follows a git remote is changed only by a draft that is merged there, so it is refused.</item>
    /// </list>
    /// Nothing is overwritten: a project name the workspace lists, a folder that is there and not empty, and a folder inside another project's are refused. Returns the workspace.
    /// </summary>
    public WorkspaceProjectRow Create(string id, string kind, string? title, GitAuthor author, string createdBy, string? template = null, string? workspace = null, string? folder = null)
    {
        CheckId(id, kind);
        if (template is not null && Kinds.Find(kind)!.Templates.All(t => t.Name != template))
            throw new WorkspaceProjectException($"The {kind} kind has no template called '{template}' ({(Kinds.Find(kind)!.Templates.Count == 0 ? "it has none" : string.Join(", ", Kinds.Find(kind)!.Templates.Select(t => t.Name)))}).", 400);
        if (workspace is not null && !IsValidId(workspace)) throw new WorkspaceProjectException($"'{workspace}' is not a workspace name: lower-case letters, digits, '-' and '_', starting with a letter or digit, at most 32.", 400);
        var workspaceId = workspace ?? id;
        lock (gate)
        {
            if (workspace is null && store.FindProject(id) is not null)
                throw new WorkspaceProjectException($"This server already hosts a workspace called '{id}'; name it as the workspace to add the project to it.", 409);
            var place = folder is null ? (workspaceId == id && store.FindProject(workspaceId) is null ? WorkspaceLayout.RootFolder : id) : WorkspaceLayout.NormalFolder(folder)
                ?? throw new WorkspaceProjectException($"'{folder}' is not a folder of the repository: a relative path with '/' between the parts, no '..', no '.git'.", 400);
            if (store.FindProject(workspaceId) is { } existing) return AddTo(existing, id, kind, title, author, template, place);
            var repository = Path.Combine(directory, DbDataKit.Recovery.RecoveryFiles.WorkspaceProjectsFolder, workspaceId);
            if (Directory.Exists(repository) && Directory.EnumerateFileSystemEntries(repository).Any())
                throw new WorkspaceProjectException($"The server already has a folder for '{workspaceId}' that is not empty, so no project was made over it.", 409);
            try
            {
                var file = new WorkspaceLayout([]).With(new WorkspaceProject(id, kind, place));
                Directory.CreateDirectory(repository);
                WriteTemplate(repository, id, kind, title, template, place);
                file.Write(repository);
                File.WriteAllText(Path.Combine(repository, ".gitattributes"), "* text=auto eol=lf\n");
                LibGit2Sharp.Repository.Init(repository);
                GitWorkspaceOperations.Commit(repository, $"New {kind} project", author);
                store.AddProject(workspaceId, kind, title, null, createdBy);
                return store.FindProject(workspaceId)!;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or GitOperationException or LibGit2Sharp.LibGit2SharpException or WorkspaceLayoutException or WorkspaceProjectException)
            {
                // a half-made folder is removed so the name can be tried again
                RemoveFolder(repository);
                throw ex as WorkspaceProjectException ?? new WorkspaceProjectException($"The project could not be made: {ex.Message}", ex is WorkspaceLayoutException ? 400 : 500, ex);
            }
        }
    }

    /// <summary>Adds a project to a workspace the server hosts: the kind's template in its folder and its line in the workspace file, committed on the workspace's branch.</summary>
    private WorkspaceProjectRow AddTo(WorkspaceProjectRow workspace, string id, string kind, string? title, GitAuthor author, string? template, string place)
    {
        if (workspace.Remote is not null)
            throw new WorkspaceProjectException($"The workspace '{workspace.Id}' follows a git remote, so it changes only by a draft merged there: add the project's folder and its line in {WorkspaceLayout.FileName} in a draft.", 409);
        var root = RootOf(workspace);
        WorkspaceLayout file;
        try { file = WorkspaceLayout.Read(root).With(new WorkspaceProject(id, kind, place)); }
        catch (WorkspaceLayoutException ex) { throw new WorkspaceProjectException(ex.Message, 409, ex); }
        var target = Path.Combine(root, place.Replace('/', Path.DirectorySeparatorChar));
        if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any())
            throw new WorkspaceProjectException($"The workspace '{workspace.Id}' already has a folder {place} that is not empty, so no project was made over it.", 409);
        try
        {
            WriteTemplate(root, id, kind, title, template, place);
            file.Write(root);
            GitWorkspaceOperations.Commit(root, $"New {kind} project {id}", author);
            return workspace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or GitOperationException or LibGit2Sharp.LibGit2SharpException)
        {
            // what was written is taken back, so the checkout is as it was
            try
            {
                using var repo = new LibGit2Sharp.Repository(root);
                repo.Reset(LibGit2Sharp.ResetMode.Hard, repo.Head.Tip);
                if (Directory.Exists(target)) RemoveFolder(target);
            }
            catch (LibGit2Sharp.LibGit2SharpException) { }   // recovery: the original error is the one the person is told
            throw new WorkspaceProjectException($"The project could not be added to '{workspace.Id}': {ex.Message}", 500, ex);
        }
    }

    /// <summary>
    /// Removes the project <paramref name="project"/> from the workspace <paramref name="workspace"/>: its line leaves the workspace file and its folder leaves the repository, in one commit on the
    /// workspace's branch, so the git history keeps both. Refused, with nothing changed: a workspace the server does not host or a project it does not list (404), a workspace that follows a git
    /// remote (it changes only by a draft merged there), and a project at the repository's root (it is the whole workspace). A draft made earlier still holds the folder until it is updated from the
    /// workspace. Design: DbDataWorkspace/README.md#workspaces-and-projects
    /// </summary>
    public WorkspaceProjectRow Remove(string workspace, string project, GitAuthor author)
    {
        lock (gate)
        {
            if (store.FindProject(workspace) is not { } row) throw new WorkspaceProjectException($"This server hosts no workspace called '{workspace}'.", 404);
            var root = RootOf(row);
            WorkspaceLayout file;
            try { file = WorkspaceLayout.Read(root); }
            catch (WorkspaceLayoutException ex) { throw new WorkspaceProjectException(ex.Message, 409, ex); }
            if (file.Find(project) is not { } listed) throw new WorkspaceProjectException($"The workspace '{workspace}' has no project called '{project}'.", 404);
            if (row.Remote is not null)
                throw new WorkspaceProjectException($"The workspace '{workspace}' follows a git remote, so it changes only by a draft merged there: remove the project's folder and its line in {WorkspaceLayout.FileName} in a draft.", 409);
            if (listed.AtRoot)
                throw new WorkspaceProjectException($"The project '{project}' is at the root of the workspace '{workspace}', so its files are the whole workspace and it is not removed.", 409);
            var folder = Path.Combine(root, listed.Path.Replace('/', Path.DirectorySeparatorChar));
            try
            {
                file.Without(project).Write(root);
                if (Directory.Exists(folder))
                {
                    foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
                    Directory.Delete(folder, true);
                }
                GitWorkspaceOperations.Commit(root, $"Remove project {project}", author);
                return row;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or GitOperationException or LibGit2Sharp.LibGit2SharpException)
            {
                // what was changed is taken back, so the checkout is as it was
                try
                {
                    using var repo = new LibGit2Sharp.Repository(root);
                    repo.Reset(LibGit2Sharp.ResetMode.Hard, repo.Head.Tip);
                }
                catch (LibGit2Sharp.LibGit2SharpException) { }   // recovery: the original error is the one the person is told
                throw new WorkspaceProjectException($"The project '{project}' could not be removed from '{workspace}': {ex.Message}", 500, ex);
            }
        }
    }

    /// <summary>Writes the kind's template for project <paramref name="id"/> into its folder of <paramref name="repository"/>; a kind that cannot make it writes nothing.</summary>
    private void WriteTemplate(string repository, string id, string kind, string? title, string? template, string place)
    {
        var projectKind = Kinds.Require(kind);
        IReadOnlyList<ProjectKindFile> files;
        try { files = projectKind.Template(id, title, template); }
        catch (ProjectKindUnavailableException ex) { throw new WorkspaceProjectException(ex.Message, 409, ex); }
        var folder = place == WorkspaceLayout.RootFolder ? repository : Path.Combine(repository, place.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(folder);
        foreach (var file in files)
        {
            var target = Path.Combine(folder, file.Path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllBytes(target, file.Content);
        }
        if (projectKind.GitIgnore is { } ignore) File.WriteAllText(Path.Combine(folder, ".gitignore"), ignore);
    }

    /// <summary>
    /// Refuses a repository that is not a workspace this server can host: no workspace file or one that does not read (named), or a kind the server does not know.
    /// </summary>
    private void CheckFile(string root)
    {
        WorkspaceLayout file;
        try { file = WorkspaceLayout.Read(root); }
        catch (WorkspaceLayoutException ex) { throw new WorkspaceProjectException(ex.Message, 400, ex); }
        foreach (var project in file.Projects)
        {
            if (Kinds.Find(project.Kind) is null)
                throw new WorkspaceProjectException($"{WorkspaceLayout.FileName}: the project '{project.Name}' is of the kind '{project.Kind}', which this server does not know ({string.Join(", ", Kinds.Names)}).", 400);
        }
    }

    /// <summary>Hosts a repository that is already on this machine as the workspace <paramref name="id"/>, in place (its folder is where merges land). A repository without a workspace file is refused, naming the file.</summary>
    public WorkspaceProjectRow Add(string id, string kind, string? title, string path, string createdBy)
    {
        CheckId(id, kind);
        var full = Path.GetFullPath(path);
        if (!GitCommitService.IsRepositoryAt(full)) throw new WorkspaceProjectException($"'{full}' is not the folder of a git repository (it has no .git folder).", 400);
        lock (gate)
        {
            CheckFile(full);
            if (!store.AddProject(id, kind, title, full, createdBy)) throw new WorkspaceProjectException($"This server already hosts a workspace called '{id}'.", 409);
            return store.FindProject(id)!;
        }
    }

    private void CheckId(string id, string kind)
    {
        if (!IsValidId(id)) throw new WorkspaceProjectException($"'{id}' is not a project name: lower-case letters, digits, '-' and '_', starting with a letter or digit, at most 32.", 400);
        if (Kinds.Find(kind) is null) throw new WorkspaceProjectException($"'{kind}' is not a kind of project this server knows ({string.Join(", ", Kinds.Names)}).", 400);
    }
}
