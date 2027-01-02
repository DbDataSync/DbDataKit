using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Config.Git;
using DbDataKit.Outbound;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Authoring;

/// <summary>A project a server serves, as authoring needs to know it: a folder of a workspace, the git repository that holds it.</summary>
/// <param name="Id">The project's name in its workspace file, unique in that workspace; the workspace's own name for <see cref="IAuthoringProjects.FindWorkspace"/>.</param>
/// <param name="Root">The checkout of the workspace the project is in (what a merge changes and a draft starts at).</param>
/// <param name="RemoteUrl">The address of the git remote the workspace follows, or null when it lives only in this server.</param>
/// <remarks>
/// A draft is a draft of the whole workspace (<see cref="Workspace"/>), so every project of the workspace sees the same drafts; the project's own files are those under
/// <see cref="Folder"/> of a draft. The right to read is the workspace's: the token's per-project scope names the workspace.
/// Design: DbDataWorkspace/README.md#workspaces-and-projects
/// </remarks>
public sealed record AuthoringProject(string Id, string Root, string? RemoteUrl)
{
    public bool IsRemote => RemoteUrl is not null;

    /// <summary>The workspace (the git repository) the project is in; its drafts and the right to read are the workspace's. Its id, when the host does not say.</summary>
    public string Workspace { get => workspace ?? Id; init => workspace = value; }

    private readonly string? workspace;

    /// <summary>The project's folder in the repository, <c>/</c> between the parts; <see cref="WorkspaceLayout.RootFolder"/> when its files are the whole repository.</summary>
    public string Folder { get; init; } = WorkspaceLayout.RootFolder;

    /// <summary>The project's kind as the workspace file names it; empty when the host does not say.</summary>
    public string Kind { get; init; } = "";

    /// <summary>The project's folder in a draft (or a checkout) whose root is <paramref name="draftRoot"/>: where its kind reads and its file calls write.</summary>
    public string FolderIn(string draftRoot) => Folder == WorkspaceLayout.RootFolder ? draftRoot : Path.Combine(draftRoot, Folder.Replace('/', Path.DirectorySeparatorChar));

    /// <summary>What names the project on the server: its workspace and its name, <c>sales/models</c>. A project's name is unique in its workspace only.</summary>
    public string Key => $"{Workspace}/{Id}";

    /// <summary>A path inside the project as a path inside the repository (what git's history names).</summary>
    public string InRepository(string path) => Folder == WorkspaceLayout.RootFolder ? path : $"{Folder}/{path}";
}

/// <summary>What a server tells the authoring calls: which projects it serves and how it reaches a project's remote. Read again on every call, so a project added or removed is served or gone at once.</summary>
public interface IAuthoringProjects
{
    /// <summary>The project <paramref name="project"/> of the workspace <paramref name="workspace"/>, or null when the workspace does not serve it.</summary>
    AuthoringProject? Find(string workspace, string project);

    /// <summary>The whole workspace as the calls that are the workspace's see it (a draft's files, changes, history, commit, push, pull, merge): its root folder, named by the workspace, of no kind; null when the server hosts no such workspace. Its file need not read, so a draft can fix it.</summary>
    AuthoringProject? FindWorkspace(string workspace);

    /// <summary>The login for the project's remote, or null for one that needs none.</summary>
    GitCredential? CredentialFor(AuthoringProject project);

    /// <summary>
    /// The commit a draft is updated to: the project's checkout brought up to its remote first when it follows one (a fetch through the outbound list), else the commit its checkout is at.
    /// A remote that cannot be reached throws <see cref="GitRemoteException"/>.
    /// </summary>
    string Refresh(AuthoringProject project)
    {
        using var repo = new LibGit2Sharp.Repository(project.Root);
        return repo.Head.Tip?.Sha ?? throw new GitOperationException("The project has no commit yet.");
    }
}

/// <param name="MailDomain">The domain of the address a commit carries for a person who has none of their own (<c>ada@dbdatabuild.local</c>).</param>
/// <param name="Ending">Told before a workspace's folder goes (abandoned or merged): a process that has it open (a warm session) lets go first.</param>
/// <param name="Changed">Told after something happened to a workspace (see <see cref="WorkspaceChange"/>): a server that keeps a record of them writes it here. What it throws is the host's to catch; the git work is done by then.</param>
/// <param name="Outbound">The server's outbound list: a push goes only to a remote on it (operation <c>git.push</c>), and a refusal is logged and audited by the gate; null: no check.</param>
public sealed record WorkspaceApiOptions(string MailDomain, Action<string>? Ending = null, Action<WorkspaceChange>? Changed = null, OutboundGate? Outbound = null);

/// <summary>Something that happened to a workspace, as a host that keeps a history is told.</summary>
/// <param name="Kind"><c>created</c>, <c>committed</c>, <c>pushed</c>, <c>merged</c>, <c>abandoned</c>, or for a file command (GP35a) <c>file-written</c>, <c>file-moved</c> or <c>file-deleted</c> (the detail is the path, <c>from -&gt; to</c> for a move).</param>
/// <param name="Workspace">The workspace it happened to (for <c>abandoned</c> and <c>merged</c>, as it was).</param>
/// <param name="ActorId">Who did it, as the token carries them.</param>
/// <param name="ActorName">Their name as people read it.</param>
/// <param name="Detail">A sentence: the branch made, the commit message, the commit a merge made. Never file content.</param>
public sealed record WorkspaceChange(string Kind, Workspace Workspace, string ActorId, string ActorName, string? Detail);

/// <summary>
/// The calls of a draft that a server's operations do not answer, the same for every kind of project (a workspace's drafts, a draft's files and its commit are the host's operations, mapped
/// beside these). On the whole draft (<see cref="DraftRoute"/>, <c>/api/v1/workspaces/{workspace}/drafts/{draft}</c>), whose paths are the repository's: <c>POST .../move</c>
/// (<c>{"from","to"}</c>, the owner's, author role, limited by <see cref="WorkspaceFiles"/>: inside the folder, no <c>.git</c>), <c>GET .../changes</c>, <c>.../history</c>,
/// <c>.../file-history/{**path}</c> and <c>.../file-at/{sha}/{**path}</c> (a viewer's), <c>POST .../push</c> (the owner, author role) and <c>POST .../merge</c> (the approver role, because it
/// changes what the scheduler and the deploys read). The file calls (move, file-history, file-at) are also served on one project of the draft (<see cref="ProjectRoute"/>), with paths inside
/// the project's folder.
/// A workspace with a git remote is pushed to and never merged inside the server, since the server's copy of a remote is reset to the remote's branch: its merge pushes the draft's branch and
/// answers where the pull request is opened, and the draft stays. A workspace without one is merged inside the server, in the author's name. A merge that conflicts changes nothing and answers
/// 409 with the files. A merged draft is abandoned. <c>POST .../pull</c> (the owner, author role) updates a draft from its workspace, from the remote first when it follows one; files that
/// conflict wait for the person to resolve them and commit, or for <c>POST .../pull/abort</c>.
/// Design: DbDataWorkspace/README.md#workspaces-and-projects
/// </summary>
public static class WorkspaceApi
{
    /// <summary>The route of a draft: what is the whole workspace's (its files by their paths in the repository, changes, history, commit, push, pull, merge, events).</summary>
    public const string DraftRoute = "/api/v1/workspaces/{workspace}/drafts/{draft}";

    /// <summary>The route of one project of a draft: its kind's calls, builds and previews, and its files by their paths inside the project's folder.</summary>
    public const string ProjectRoute = DraftRoute + "/projects/{project}";

    /// <summary>The project a call names in its route; null for a call on the whole draft.</summary>
    public static string? ProjectOf(HttpContext context) => context.Request.RouteValues.TryGetValue("project", out var value) ? value as string : null;

    public static IResult Refused(AuthorizationDecision decision) => Results.Json(new { error = $"This needs the {decision.Needed.ToString().ToLowerInvariant()} role." }, statusCode: StatusCodes.Status403Forbidden);

    /// <summary>
    /// Pushes a draft's branch to the remote its project follows, as the project's login, to a remote the outbound list allows (operation <c>git.push</c>; null: no check), and returns the
    /// branch and the page where a person opens the pull request (null for a remote whose host is none of GitHub, Azure DevOps and GitLab). The push and the merge of a project that follows a
    /// remote both come here. Throws <see cref="GitOperationException"/>, <see cref="GitRemoteException"/> or <see cref="OutboundRefusedException"/> with a sentence that names what refused.
    /// </summary>
    public static (string Branch, string? PullRequestUrl) PushDraft(IAuthoringProjects projects, AuthoringProject project, string worktree, string branch, OutboundGate? outbound)
    {
        if (!project.IsRemote) throw new GitOperationException("This workspace has no git remote to push to; merge the draft inside the server instead.");
        GitWorkspaceOperations.Push(worktree, branch, projects.CredentialFor(project), outbound is null ? null : remote => outbound.CheckGitRemote("git.push", remote));
        return (branch, GitPullRequestLink.For(project.RemoteUrl, branch));
    }

    /// <summary>
    /// Updates a draft from its project: the project's newest commit (fetched from its remote first, when it follows one) is merged into the draft (<see cref="GitWorkspaceOperations.Pull"/>),
    /// and the draft's record says where its changes are counted from now, or which files wait on the person. Returns the record and what the update did.
    /// </summary>
    public static (Workspace Workspace, GitPullResult Result) UpdateDraft(IAuthoringProjects projects, Workspaces workspaces, AuthoringProject project, Workspace workspace, GitAuthor author)
    {
        var sha = projects.Refresh(project);
        var result = GitWorkspaceOperations.Pull(workspaces.RootOf(workspace), sha, author);
        var saved = workspaces.Save(result.Status == GitPullStatus.Conflicts
            ? workspace with { Updating = sha, Conflicts = result.Conflicts }
            : workspace with { Base = sha, Updating = null, Conflicts = [] });
        return (saved, result);
    }

    /// <summary>After a commit of a draft: when it ended an update, the commit the update took in becomes the draft's base and its record no longer waits on the person.</summary>
    public static Workspace AfterCommit(Workspaces workspaces, Workspace workspace) =>
        workspace.Updating is { } taken && !GitWorkspaceOperations.IsUpdating(workspaces.RootOf(workspace))
            ? workspaces.Save(workspace with { Base = taken, Updating = null, Conflicts = [] })
            : workspace;

    /// <summary>The commit the project's checkout is at; null for one with no commit.</summary>
    private static string? ProjectTip(AuthoringProject project)
    {
        using var repo = new LibGit2Sharp.Repository(project.Root);
        return repo.Head.Tip?.Sha;
    }

    /// <summary>The name of an update's outcome as the calls answer it.</summary>
    public static string StatusName(GitPullStatus status) => status switch
    {
        GitPullStatus.UpToDate => "up-to-date",
        GitPullStatus.FastForward => "fast-forward",
        GitPullStatus.Merged => "merged",
        _ => "conflicts",
    };

    public static void Map(IEndpointRouteBuilder app, IAuthoringProjects projects, Workspaces workspaces, WorkspaceApiOptions options)
    {
        static GitAuthor AuthorOf(ValidatedToken token, string domain) => new(token.SubjectName ?? token.SubjectId, $"{token.SubjectId}@{domain}");

        // the workspace (or one project of it), the draft, and whether this caller may do this to it; the failure is the answer. `project` null: the call is the whole workspace's, and its
        // paths are the repository's; a project's calls read and write inside the project's folder
        IResult? Resolve(string workspaceName, string? project, string id, HttpContext context, ServerRole needed, bool ownerOnly, out AuthoringProject hosted, out Workspace workspace)
        {
            hosted = null!;
            workspace = null!;
            if ((project is null ? projects.FindWorkspace(workspaceName) : projects.Find(workspaceName, project)) is not { } found) return Results.NotFound();
            hosted = found;
            var token = context.ManagementToken();
            // the right to read, and every other role, is held on the workspace
            var decision = ManagementAuthorization.Authorize(token, needed, hosted.Workspace);
            if (!decision.Allowed) return Refused(decision);
            if (workspaces.Find(hosted.Workspace, id) is not { } w) return Results.NotFound();
            workspace = w;
            return ownerOnly && w.Owner != token.SubjectId ? Results.Json(new { error = "A draft is its owner's." }, statusCode: StatusCodes.Status403Forbidden) : null;
        }

        static IResult Failed(GitOperationException ex) => Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status409Conflict);

        static IResult FileFailed(WorkspaceFileException ex) => Results.Json(new { error = ex.Message }, statusCode: ex.Status);
        static async Task<JsonObject?> BodyOf(HttpContext context)
        {
            try { return await JsonSerializer.DeserializeAsync<JsonObject>(context.Request.Body, cancellationToken: context.RequestAborted); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
        }
        static string? Text(JsonObject? body, string name)
        {
            try { return body?[name]?.GetValue<string>(); }
            catch (InvalidOperationException) { return null; }
        }
        void Told(HttpContext context, Workspace workspace, string kind, string detail)
        {
            var who = context.ManagementToken();
            options.Changed?.Invoke(new WorkspaceChange(kind, workspace, who.SubjectId, who.SubjectName ?? who.SubjectId, detail));
        }

        // a file's calls: on the whole draft (paths of the repository) and on one project of it (paths inside the project's folder)
        foreach (var prefix in new[] { DraftRoute, ProjectRoute })
        {
            app.MapPost(prefix + "/move", async (string workspace, string draft, HttpContext context) =>
            {
                if (Resolve(workspace, ProjectOf(context), draft, context, ServerRole.Author, true, out var hosted, out var found) is { } refused) return refused;
                var body = await BodyOf(context);
                if (Text(body, "from") is not { } from || Text(body, "to") is not { } to) return Results.Json(new { error = "The body is a JSON object with the file's \"from\" and \"to\" paths." }, statusCode: StatusCodes.Status400BadRequest);
                try
                {
                    WorkspaceFiles.Move(hosted.FolderIn(workspaces.RootOf(found)), from, to);
                    Told(context, found, "file-moved", $"{WorkspaceFiles.Normalize(from)} -> {WorkspaceFiles.Normalize(to)}");
                    return Results.Json(new { from = WorkspaceFiles.Normalize(from), to = WorkspaceFiles.Normalize(to) });
                }
                catch (WorkspaceFileException ex) { return FileFailed(ex); }
            });

            // the earlier texts of one file (plan 33 SC21e): the commits in which it changed, and its text as one of them committed it; a screen shows it beside the current text and the author puts it into the editor
            app.MapGet(prefix + "/file-history/{**path}", (string workspace, string draft, string path, HttpContext context) =>
            {
                if (Resolve(workspace, ProjectOf(context), draft, context, ServerRole.Viewer, false, out var hosted, out var found) is { } refused) return refused;
                try
                {
                    var normal = WorkspaceFiles.Normalize(path);
                    return Results.Json(new { path = normal, commits = GitWorkspaceOperations.FileHistory(workspaces.RootOf(found), hosted.InRepository(normal)).Select(c => new { sha = c.Sha, message = c.Message, author = c.AuthorName, when = c.WhenUtc }) });
                }
                catch (WorkspaceFileException ex) { return FileFailed(ex); }
                catch (GitOperationException ex) { return Failed(ex); }
            });

            app.MapGet(prefix + "/file-at/{sha}/{**path}", (string workspace, string draft, string sha, string path, HttpContext context) =>
            {
                if (Resolve(workspace, ProjectOf(context), draft, context, ServerRole.Viewer, false, out var hosted, out var found) is { } refused) return refused;
                if (sha.Length is < 7 or > 40 || !sha.All(Uri.IsHexDigit)) return Results.Json(new { error = "A commit is named by its hexadecimal id (7 to 40 digits)." }, statusCode: StatusCodes.Status400BadRequest);
                try
                {
                    var normal = WorkspaceFiles.Normalize(path);
                    var content = GitWorkspaceOperations.FileAt(workspaces.RootOf(found), sha, hosted.InRepository(normal));
                    return content is null ? Results.Json(new { error = $"{normal} is not a text file of that commit (it has none there, or it is binary or too large)." }, statusCode: StatusCodes.Status404NotFound) : Results.Json(new { path = normal, sha, content });
                }
                catch (WorkspaceFileException ex) { return FileFailed(ex); }
                catch (GitOperationException ex) { return Failed(ex); }
            });
        }

        app.MapGet(DraftRoute + "/changes", (string workspace, string draft, HttpContext context) =>
        {
            if (Resolve(workspace, null, draft, context, ServerRole.Viewer, false, out var hosted, out var found) is { } refused) return refused;
            try
            {
                var root = workspaces.RootOf(found);
                var changes = GitWorkspaceOperations.Changes(root, found.ChangesFrom).Select(c => new { path = c.Path, status = c.Status, patch = c.Patch, before = c.Before, after = c.After, sides = c.Sides }).ToList();
                // whether a commit has not taken some of them yet: a merge takes what is committed. `behind` counts the project's commits the draft does not have (for a project that
                // follows a remote, as of the server's last fetch), so the screen offers the update. An update in progress names the commit it takes in and the files it left to
                // resolve, those still holding conflict markers among them
                return Results.Json(new
                {
                    changes, uncommitted = GitWorkspaceOperations.HasUncommitted(root), behind = ProjectTip(hosted) is { } tip ? GitWorkspaceOperations.Behind(root, tip) : 0,
                    updating = found.Updating, conflicts = found.Conflicts, unresolved = GitWorkspaceOperations.Unresolved(root, found.Conflicts),
                });
            }
            catch (GitOperationException ex) { return Failed(ex); }
        });

        app.MapGet(DraftRoute + "/history", (string workspace, string draft, HttpContext context) =>
        {
            if (Resolve(workspace, null, draft, context, ServerRole.Viewer, false, out _, out var found) is { } refused) return refused;
            return Results.Json(new { commits = GitWorkspaceOperations.History(workspaces.RootOf(found), found.Base).Select(c => new { sha = c.Sha, message = c.Message, author = c.AuthorName, when = c.WhenUtc }) });
        });

        app.MapPost(DraftRoute + "/push", (string workspace, string draft, HttpContext context) =>
        {
            if (Resolve(workspace, null, draft, context, ServerRole.Author, true, out var hosted, out var found) is { } refused) return refused;
            if (!hosted.IsRemote) return Results.Json(new { error = "This workspace has no git remote to push to; merge the draft inside the server instead." }, statusCode: StatusCodes.Status409Conflict);
            try
            {
                var (branch, link) = PushDraft(projects, hosted, workspaces.RootOf(found), found.Branch, options.Outbound);
                Told(context, found, "pushed", branch);
                // where the person opens the pull request: a link built from the remote's address (GitHub, Azure DevOps, GitLab), null for any other remote
                return Results.Json(new { pushed = true, branch, pull_request_url = link });
            }
            catch (GitOperationException ex) { return Failed(ex); }
            catch (GitRemoteException ex) { return Failed(new GitOperationException(ex.Message, ex)); }
            catch (OutboundRefusedException ex) { return Failed(new GitOperationException(ex.Message, ex)); }
        });

        // an update of the draft from its project (from the remote, for a project that follows one): the owner's, author role. Files that conflict are left with both texts for the
        // person to resolve, and the answer names them; the commit that follows ends the update, and .../pull/abort puts the draft back
        app.MapPost(DraftRoute + "/pull", (string workspace, string draft, HttpContext context) =>
        {
            if (Resolve(workspace, null, draft, context, ServerRole.Author, true, out var hosted, out var found) is { } refused) return refused;
            try
            {
                var (_, result) = UpdateDraft(projects, workspaces, hosted, found, AuthorOf(context.ManagementToken(), options.MailDomain));
                var status = StatusName(result.Status);
                if (result.Status != GitPullStatus.UpToDate) Told(context, found, "updated", result.Status == GitPullStatus.Conflicts ? $"conflicts in {string.Join(", ", result.Conflicts)}" : $"{status} to {result.Sha}");
                return Results.Json(new { status, sha = result.Sha, conflicts = result.Conflicts });
            }
            // recovery: the person is answered with git's, the remote's or the outbound list's refusal, and the draft is as it was
            catch (Exception ex) when (ex is GitOperationException or GitRemoteException or OutboundRefusedException) { return Failed(new GitOperationException(ex.Message, ex)); }
        });

        app.MapPost(DraftRoute + "/pull/abort", (string workspace, string draft, HttpContext context) =>
        {
            if (Resolve(workspace, null, draft, context, ServerRole.Author, true, out _, out var found) is { } refused) return refused;
            try
            {
                GitWorkspaceOperations.AbortPull(workspaces.RootOf(found));
                workspaces.Save(found with { Updating = null, Conflicts = [] });
                return Results.Json(new { aborted = true });
            }
            // recovery: the person is answered with git's refusal
            catch (GitOperationException ex) { return Failed(ex); }
        });

        app.MapPost(DraftRoute + "/merge", (string workspace, string draft, HttpContext context) =>
        {
            if (Resolve(workspace, null, draft, context, ServerRole.Approver, false, out var hosted, out var found) is { } refused) return refused;
            if (hosted.IsRemote)
            {
                // a project that follows a remote is merged where the remote lives: the merge pushes the draft's branch and answers where the pull request is opened; the draft stays
                if (GitWorkspaceOperations.HasUncommitted(workspaces.RootOf(found)))
                    return Failed(new GitOperationException("The draft has changes that are not committed; commit them first, so the pull request holds them."));
                try
                {
                    var (branch, link) = PushDraft(projects, hosted, workspaces.RootOf(found), found.Branch, options.Outbound);
                    Told(context, found, "pushed", branch);
                    return Results.Json(new { merged = false, pushed = true, branch, pull_request_url = link });
                }
                // recovery: the approver is answered with the push's refusal, and the draft stays
                catch (Exception ex) when (ex is GitOperationException or GitRemoteException or OutboundRefusedException) { return Failed(new GitOperationException(ex.Message, ex)); }
            }
            try
            {
                var approver = context.ManagementToken();
                var merged = GitWorkspaceOperations.Merge(hosted.Root, found.Branch, AuthorOf(approver, options.MailDomain));
                if (!merged.Merged) return Results.Json(new { error = "The draft conflicts with the workspace's branch; nothing was merged.", conflicts = merged.Conflicts }, statusCode: StatusCodes.Status409Conflict);
                options.Ending?.Invoke(workspaces.RootOf(found));
                workspaces.Abandon(found, hosted.Root);
                options.Changed?.Invoke(new WorkspaceChange("merged", found, approver.SubjectId, approver.SubjectName ?? approver.SubjectId, merged.Sha));
                return Results.Json(new { merged = true, sha = merged.Sha, fast_forward = merged.FastForward });
            }
            catch (GitOperationException ex) { return Failed(ex); }
            catch (GitWorktreeException ex) { return Failed(new GitOperationException(ex.Message, ex)); }
        });
    }
}
