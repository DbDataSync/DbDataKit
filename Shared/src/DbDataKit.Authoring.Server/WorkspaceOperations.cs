using System.ComponentModel;
using System.Text.Json.Nodes;
using DbDataKit.Agents.Projects;
using DbDataKit.Authoring;
using DbDataKit.Cli;
using DbDataKit.Config.Git;
using DbDataKit.Operations;
using DbDataKit.State;

namespace DbDataKit.Authoring.Server;

/// <summary>The input of <c>project list</c>: it takes nothing.</summary>
public sealed record ProjectListInput;

/// <summary>A project this server hosts.</summary>
/// <param name="Id">The project's name in its workspace: what every other operation names as <c>project</c>, beside the workspace.</param>
/// <param name="Kind">Its kind: app, build, store, sync, integration or agent.</param>
/// <param name="Title">Its title, if it has one.</param>
/// <param name="Drafts">How many drafts of its workspace exist now.</param>
/// <param name="Created">When it was made or added.</param>
public sealed record ProjectSummary(string Id, string Kind, string? Title, int Drafts, DateTimeOffset Created)
{
    /// <summary>The workspace (the git repository) the project is a folder of; its drafts are the workspace's.</summary>
    public string? Workspace { get; init; }

    /// <summary>The project's folder in the workspace's repository; <c>.</c> for the root.</summary>
    public string? Path { get; init; }
}

/// <summary>The projects this server hosts.</summary>
public sealed record ProjectList(IReadOnlyList<ProjectSummary> Projects);

/// <summary>The input of <c>project create</c>.</summary>
public sealed record ProjectCreateInput(
    [property: Description("The workspace (git repository) to put the project in: one this server hosts gets the project as a new folder, a new name makes that workspace. A new workspace of the project's own name has the project at its root.")] string Workspace,
    [property: Description("The new project's name, unique in its workspace: lower-case letters, digits and '-', starting with a letter.")] string Project,
    [property: Description("Its kind: app (the default), build, store, sync, integration or agent.")] string? Kind = null,
    [property: Description("A title people read.")] string? Title = null,
    [property: Description("A template of that kind to start from; the kind's own starter when left out.")] string? Template = null,
    [property: Description("The project's folder in the workspace; its name when left out (the root for a new workspace of its own name).")] string? Path = null);

/// <summary>The input of an operation on the drafts of one workspace.</summary>
public sealed record WorkspaceInput([property: Description("The workspace (the git repository), as project list gives it.")] string Workspace);

/// <summary>A draft of a workspace: one person's git worktree on its own branch, holding their edits to every project of the workspace.</summary>
/// <param name="Workspace">The workspace it is a draft of.</param>
/// <param name="Id">The draft's id: what the other operations name as <c>draft</c>.</param>
/// <param name="Name">The name its owner gave it.</param>
/// <param name="Owner">Its owner's name. Only the owner changes its files, commits it or abandons it.</param>
/// <param name="Mine">Whether the caller owns it.</param>
/// <param name="Branch">Its git branch.</param>
/// <param name="Base">The commit of the workspace it started from.</param>
/// <param name="Created">When it was made.</param>
public sealed record DraftSummary(string Workspace, string Id, string Name, string Owner, bool Mine, string Branch, string Base, DateTimeOffset Created);

/// <summary>The drafts of a workspace that exist now.</summary>
public sealed record DraftList(IReadOnlyList<DraftSummary> Drafts);

/// <summary>The input of <c>draft create</c>.</summary>
public sealed record DraftCreateInput(
    [property: Description("The workspace (the git repository), as project list gives it.")] string Workspace,
    [property: Description("The draft's name: lower-case letters, digits and '-'.")] string Name);

/// <summary>The input of an operation on one draft, the whole workspace's.</summary>
public sealed record DraftInput(
    [property: Description("The workspace (the git repository), as project list gives it.")] string Workspace,
    [property: Description("The draft's id, as draft list gives it.")] string Draft);

/// <summary>The input of an operation on one project of a draft: its kind's calls and builds.</summary>
public sealed record ProjectDraftInput(
    [property: Description("The workspace (the git repository), as project list gives it.")] string Workspace,
    [property: Description("The draft's id, as draft list gives it.")] string Draft,
    [property: Description("The project of the workspace, by its name there.")] string Project);

/// <summary>A draft that was abandoned: its folder and branch are gone.</summary>
public sealed record DraftAbandoned(string Workspace, string Draft);

/// <summary>The input of <c>draft commit</c>.</summary>
public sealed record DraftCommitInput(
    [property: Description("The workspace (the git repository), as project list gives it.")] string Workspace,
    [property: Description("The draft's id, as draft list gives it.")] string Draft,
    [property: Description("The commit's message.")] string Message);

/// <summary>What a commit did: nothing when there was nothing to commit.</summary>
public sealed record DraftCommitted(bool Committed, string? Sha);

/// <summary>What a merge did. A project that follows a git remote is merged where the remote lives: its merge pushes the draft's branch, and the draft stays until it is abandoned.</summary>
/// <param name="Sha">The project's commit after the merge; null when the merge pushed.</param>
/// <param name="FastForward">Whether the project's branch only moved forward to the draft's.</param>
public sealed record DraftMerged(string? Sha, bool FastForward)
{
    /// <summary>Whether the merge pushed the draft's branch to the project's remote instead.</summary>
    public bool Pushed { get; init; }

    /// <summary>The branch pushed.</summary>
    public string? Branch { get; init; }

    /// <summary>Where a person opens the pull request for the pushed branch; null when the remote's host is none of GitHub, Azure DevOps and GitLab.</summary>
    public string? PullRequestUrl { get; init; }
}

/// <summary>One file a draft changed against the commit it started from.</summary>
/// <param name="Path">The file's path in the draft.</param>
/// <param name="Status">added, modified, deleted or renamed.</param>
public sealed record DraftChangeLine(string Path, string Status);

/// <summary>The files a draft changed, and whether some of the changes are not committed yet (a merge takes what is committed).</summary>
public sealed record DraftChanges(IReadOnlyList<DraftChangeLine> Changes, bool Uncommitted);

/// <summary>A finding of a check or a build.</summary>
/// <param name="Severity">error, warning, note.</param>
/// <param name="Code">The finding's code, if it has one.</param>
/// <param name="Message">What is wrong, in the product's words.</param>
/// <param name="File">The file, when the finding names one.</param>
/// <param name="Line">The line in that file.</param>
public sealed record WorkspaceDiagnostic(string Severity, string? Code, string Message, string? File, int? Line);

/// <summary>A draft checked by its kind's own validators.</summary>
/// <param name="Kind">The project's kind.</param>
/// <param name="Ok">True when no finding is an error.</param>
/// <param name="Diagnostics">What the validators found.</param>
public sealed record WorkspaceCheck(string Kind, bool Ok, IReadOnlyList<WorkspaceDiagnostic> Diagnostics);

/// <summary>One test of a test run: its file, whether it passed, why not, and how long it took (0 where it is not measured).</summary>
public sealed record WorkspaceTestLine(string File, bool Passed, string? Message, long Milliseconds)
{
    /// <summary>A Build test's name; an integration's test is named by its file.</summary>
    public string? Name { get; init; }

    /// <summary>A Build test's status: pass, fail, warn (a test of severity warning, which does not fail the run) or error (it could not run).</summary>
    public string? Status { get; init; }

    /// <summary>How many rows violate a Build test.</summary>
    public int? Violations { get; init; }

    /// <summary>The columns of the violating rows.</summary>
    public IReadOnlyList<string>? Columns { get; init; }

    /// <summary>The first violating rows of a Build test, each value as text in the order of <see cref="Columns"/>. They come from the test's own given rows, not from a database.</summary>
    public IReadOnlyList<IReadOnlyList<string?>>? Rows { get; init; }
}

/// <summary>A draft's tests run: an integration's in the Workspace's sandbox, a Build project's in the Workspace on an in-memory DuckDB.</summary>
/// <param name="Ok">True when the package built and every test passed.</param>
/// <param name="Message">What the run found, in a sentence: how many passed, or why nothing ran.</param>
/// <param name="Isolation">How the tests ran: sandboxed, unsandboxed-allowed (no sandbox answered and sandbox.missing is allow), refused (no sandbox answered and sandbox.missing is refuse), workspace (a Build project's tests, on a DuckDB with no access to files or the network), or not-run (the package did not build, the project has errors, or there are no tests).</param>
/// <param name="Tests">Each test's outcome.</param>
/// <param name="Diagnostics">The build's findings and each failed test, with its file.</param>
public sealed record WorkspaceTestRun(bool Ok, string Message, string Isolation, IReadOnlyList<WorkspaceTestLine> Tests, IReadOnlyList<WorkspaceDiagnostic> Diagnostics);

/// <summary>The input of <c>model columns</c>: the draft, a connection of its project, and the columns a query on it answered.</summary>
public sealed record ModelColumnsInput(
    [property: Description("The workspace (the git repository), as project list gives it.")] string Workspace,
    [property: Description("The draft's id, as draft list gives it.")] string Draft,
    [property: Description("The project of the workspace, by its name there.")] string Project,
    [property: Description("A connection of the Build project.")] string Connection,
    [property: Description("The columns the connection's query returns, with the engine's own type text.")] IReadOnlyList<BuildColumn> Columns);

/// <summary>The columns with the logical types a definition declares for them.</summary>
public sealed record ModelColumns(IReadOnlyList<BuildColumnType> Columns);

/// <summary>The input of <c>script test</c>: the draft, the script, and how many rows of generated input.</summary>
public sealed record WorkspaceScriptTestInput(
    [property: Description("The workspace (the git repository), as project list gives it.")] string Workspace,
    [property: Description("The draft's id, as draft list gives it.")] string Draft,
    [property: Description("The project of the workspace, by its name there.")] string Project,
    [property: Description("The script of config/scripts/ to test, by its name.")] string Name,
    [property: Description("How many rows of generated input, 1 to 50; 5 when left out.")] int? Rows = null);

/// <summary>One case of a script's test: what went in, what came out, and why when that is not obvious.</summary>
public sealed record WorkspaceScriptCase(string Input, string? Output, string? Note);

/// <summary>A Sync draft's script tested in the Workspace's sandbox against generated input.</summary>
/// <param name="Ok">True when the script compiled and ran.</param>
/// <param name="Message">What the test found, in a sentence, or why it did not run.</param>
/// <param name="Isolation">How it ran: sandboxed, unsandboxed-allowed, refused (no sandbox answered and sandbox.missing is refuse) or not-run.</param>
/// <param name="Name">The script, as its file under config/scripts/ is named.</param>
/// <param name="Kind">The script's slot.</param>
/// <param name="Source">Where its input came from.</param>
/// <param name="Cases">Each case.</param>
/// <param name="Log">The lines the script wrote to its log.</param>
/// <param name="Error">The compiler's or the script's words, when it did not run.</param>
public sealed record WorkspaceScriptTest(bool Ok, string Message, string Isolation, string Name, string Kind, string Source, IReadOnlyList<WorkspaceScriptCase> Cases, IReadOnlyList<string> Log, string? Error);

/// <summary>The input of <c>conversation run</c>.</summary>
public sealed record ConversationRunInput(
    [property: Description("The workspace (the git repository), as project list gives it.")] string Workspace,
    [property: Description("The draft's id, as draft list gives it.")] string Draft,
    [property: Description("The project of the workspace, by its name there.")] string Project,
    [property: Description("One conversation file (agents/<name>/tests/conversations/who.yml); every one of the draft when left out.")] string? Path = null);

/// <summary>A tool the scripted model called.</summary>
public sealed record ConversationCall(string Tool, string Arguments, string Result, bool IsError);

/// <summary>One check of a turn and whether it held.</summary>
public sealed record ConversationCheckResult(string Check, bool Passed, string Message);

/// <summary>One turn as it ran: what the person said, the calls, the answer, the knowledge and instructions the model was given, the checks, and why the turn failed beyond them.</summary>
public sealed record ConversationTurn(string User, IReadOnlyList<ConversationCall> Calls, string Answer, IReadOnlyList<string> Given, IReadOnlyList<ConversationCheckResult> Checks, bool Passed, string? Problem);

/// <summary>One scripted conversation as it ran.</summary>
public sealed record ConversationRun(string Agent, string File, string? Title, bool Passed, string? Problem, IReadOnlyList<ConversationTurn> Turns);

/// <summary>The scripted conversations of a draft, run with the model's replies written in each file, and what stopped any from being read.</summary>
public sealed record ConversationRuns(bool Ok, string Message, IReadOnlyList<ConversationRun> Conversations, IReadOnlyList<WorkspaceDiagnostic> Diagnostics);

/// <summary>The input of <c>knowledge preview</c>.</summary>
public sealed record KnowledgePreviewInput(
    [property: Description("The workspace (the git repository), as project list gives it.")] string Workspace,
    [property: Description("The draft's id, as draft list gives it.")] string Draft,
    [property: Description("The project of the workspace, by its name there.")] string Project,
    [property: Description("A knowledge file of the draft (knowledge/naming.md, or agents/<name>/knowledge/x.md).")] string Path,
    [property: Description("The file's text as typed, to preview before it is saved; the saved file when left out.")] string? Content = null);

/// <summary>Whether a knowledge item reaches an agent of the draft: given, in-play, search or none, and why.</summary>
public sealed record KnowledgeAgentReach(string Agent, string Reach, string Why);

/// <summary>What one knowledge file says it is about, and which agents of the draft it reaches.</summary>
/// <param name="Path">The file.</param>
/// <param name="Title">The item's title; null when the file does not read.</param>
/// <param name="Role">reference, instruction or guardrail.</param>
/// <param name="Subjects">What it is about, as keys (semantic-model:Sales); none means it is about nothing in particular.</param>
/// <param name="Agents">Each agent of the draft the file's knowledge can be given to.</param>
/// <param name="Diagnostics">What is wrong with the file.</param>
public sealed record KnowledgePreview(string Path, string? Title, string? Role, IReadOnlyList<string> Subjects, IReadOnlyList<KnowledgeAgentReach> Agents, IReadOnlyList<WorkspaceDiagnostic> Diagnostics);

/// <summary>One file of a draft.</summary>
public sealed record WorkspaceFileLine(string Path, long Size);

/// <summary>The files of a draft, as many as a list holds.</summary>
/// <param name="Files">The files, by path.</param>
/// <param name="Truncated">True when the draft has more files than a list holds.</param>
public sealed record WorkspaceFileList(IReadOnlyList<WorkspaceFileLine> Files, bool Truncated);

/// <summary>The input of an operation on one file of a draft.</summary>
public sealed record FileInput(
    [property: Description("The workspace (the git repository), as project list gives it.")] string Workspace,
    [property: Description("The draft's id, as draft list gives it.")] string Draft,
    [property: Description("The file's path, with '/' (models/orders.sql); never under .git.")] string Path,
    [property: Description("A project of the workspace, by its name there: the path is inside its folder. Left out: the path is the repository's.")] string? Project = null);

/// <summary>The input of <c>file list</c>.</summary>
public sealed record FileListInput(
    [property: Description("The workspace (the git repository), as project list gives it.")] string Workspace,
    [property: Description("The draft's id, as draft list gives it.")] string Draft,
    [property: Description("A project of the workspace, by its name there: the path is inside its folder. Left out: the path is the repository's.")] string? Project = null);

/// <summary>The text of one file of a draft.</summary>
public sealed record FileText(string Path, string Content);

/// <summary>The input of <c>file write</c>.</summary>
public sealed record FileWriteInput(
    [property: Description("The workspace (the git repository), as project list gives it.")] string Workspace,
    [property: Description("The draft's id, as draft list gives it.")] string Draft,
    [property: Description("The file's path, with '/'; folders are made as needed.")] string Path,
    [property: Description("The file's whole new text (at most 1 MiB).")] string Content,
    [property: Description("A project of the workspace, by its name there: the path is inside its folder. Left out: the path is the repository's.")] string? Project = null);

/// <summary>The input of <c>recording add</c>.</summary>
public sealed record RecordingAddInput(
    [property: Description("The workspace (the git repository), as project list gives it.")] string Workspace,
    [property: Description("The draft's id, as draft list gives it.")] string Draft,
    [property: Description("The project of the workspace, by its name there.")] string Project,
    [property: Description("The file's path inside the draft, under tests/ (tests/recordings/supplier.json).")] string Path,
    [property: Description("The recording: the text of an http-recording/1 file, such as a Runner's run page gives.")] string Content);

/// <summary>A file written: whether it is new, and its size in bytes.</summary>
public sealed record FileWritten(string Path, bool Created, long Size);

/// <summary>A file deleted from a draft.</summary>
public sealed record FileDeleted(string Path);

/// <summary>The input of <c>build show</c>.</summary>
public sealed record BuildInput(
    [property: Description("The workspace (the git repository), as project list gives it.")] string Workspace,
    [property: Description("The draft's id, as draft list gives it.")] string Draft,
    [property: Description("The project of the workspace, by its name there.")] string Project,
    [property: Description("The build's id, as build start gives it.")] string Build);

/// <summary>A build of a draft.</summary>
/// <param name="Workspace">The workspace.</param>
/// <param name="Draft">The draft it builds.</param>
/// <param name="Project">The project of the draft it builds.</param>
/// <param name="Id">The build's id.</param>
/// <param name="Status">queued, running, succeeded, failed or canceled.</param>
/// <param name="Commit">The draft's commit it was built from.</param>
/// <param name="Message">What it ended with, in words.</param>
/// <param name="Requested">When it was asked for.</param>
/// <param name="Finished">When it ended, once it has.</param>
/// <param name="Diagnostics">What the kind's validators found, once it ended.</param>
public sealed record BuildSummary(string Workspace, string Draft, string Project, string Id, string Status, string? Commit, string? Message, DateTimeOffset Requested, DateTimeOffset? Finished,
    IReadOnlyList<WorkspaceDiagnostic> Diagnostics);

/// <summary>
/// The Workspace's own operations: the life of a project from a draft to a build, as a person does it on the Workspace's screens and as an agent does it for them on the console's MCP endpoint
/// (<c>project list|create</c>; <c>draft list|create|abandon|changes|commit|merge|check</c>; <c>file list|read|write|delete</c>; <c>build start|show</c>; each kind's own, such as <c>conversation run</c> and <c>knowledge preview</c> for an agent project). They call the same code as the management
/// API's routes (<see cref="Workspaces"/>, <see cref="WorkspaceFiles"/>, <see cref="GitWorkspaceOperations"/>, <see cref="WorkspaceProjects"/>, <see cref="WorkspaceBuilds"/>) and tell the host what
/// happened to a draft the same way, so the state module records it. The pipeline checks each operation's needs; nothing here does. An operation that acts in a workspace needs its role on that
/// workspace (the person's roles on the server and the grant of kind <c>project</c> named by the workspace, <see cref="OperationRoles.Held"/>), and making a project needs <c>admin</c> on the
/// server. A draft is its owner's: changing its files, committing it and abandoning it are refused to anyone else, as on the screens.
/// Every input that acts in a workspace names it in the property <see cref="WorkspaceInputName"/>, first; one that acts in a project of a draft names the draft and the project after it.
/// Design: docs/agent-tools.md#the-consoles-mcp-endpoint
/// </summary>
/// <param name="store">The server's state: the projects and the builds.</param>
/// <param name="projects">The projects, made or found.</param>
/// <param name="workspaces">The drafts' folders and branches.</param>
/// <param name="builds">The builds of drafts.</param>
/// <param name="nameOf">The caller's name as people read it (a commit's author, a draft's owner), from the person's id; the id itself when the host knows no name.</param>
/// <param name="changed">Told what happened to a draft, as the screens' calls tell it (<see cref="WorkspaceManagement.Recorder"/>).</param>
/// <param name="ending">Told before a draft's folder goes, so a process that has it open lets go.</param>
/// <param name="mailDomain">The domain of the address a commit carries for the person.</param>
/// <param name="tests">Runs an integration draft's tests in the server's sandbox; null: this server runs none.</param>
/// <param name="scriptTests">Runs a Sync draft's script against generated input in the server's sandbox; null: this server runs none.</param>
/// <param name="outbound">The server's outbound list, which the push of a merge of a project that follows a remote goes through (operation <c>git.push</c>); null: no check.</param>
public sealed class WorkspaceOperations(WorkspaceStore store, WorkspaceProjects projects, Workspaces workspaces, WorkspaceBuilds builds, Func<OperationCaller, string>? nameOf = null,
    Action<WorkspaceChange>? changed = null, Action<string>? ending = null, string mailDomain = "dbdatakit-workspace.local", IntegrationTests? tests = null, SyncScriptTests? scriptTests = null,
    DbDataKit.Outbound.OutboundGate? outbound = null)
{
    /// <summary>The input property every operation in a workspace names it in.</summary>
    public const string WorkspaceInputName = "workspace";

    private string NameOf(OperationCaller caller) => nameOf?.Invoke(caller) ?? caller.Person;

    private GitAuthor AuthorOf(OperationCaller caller) => new(NameOf(caller), $"{caller.Person}@{mailDomain}");

    private void Told(string kind, Workspace workspace, OperationCaller caller, string? detail) =>
        changed?.Invoke(new WorkspaceChange(kind, workspace, caller.Person, NameOf(caller), detail));

    public Operation<ProjectListInput, ProjectList> ProjectList => new("project", "list", "Lists the projects this server hosts, with their kinds and how many drafts each has", EffectClass.OfflineOnly,
        (_, _, _) =>
        {
            var drafts = store.Workspaces().GroupBy(w => w.Project).ToDictionary(g => g.Key, g => g.Count());
            return Task.FromResult(new ProjectList([.. projects.Projects().Select(p => Summary(p, drafts.GetValueOrDefault(p.Workspace.Id)))]));
        })
    {
        Text = list => list.Projects.Count == 0 ? "This server hosts no project." : string.Join('\n', list.Projects.Select(p => $"{p.Id}  {p.Kind}")),
    };

    public Operation<ProjectCreateInput, ProjectSummary> ProjectCreate => new("project", "create", "Makes a new project of a kind, as a folder of a workspace (a git repository on this server) with the kind's starter, committed",
        EffectClass.RepoFilesOnly, (caller, input, _) =>
        {
            try
            {
                var made = projects.Create(input.Project, input.Kind ?? ProjectKindNames.App, input.Title, AuthorOf(caller), caller.Person, input.Template, input.Workspace, input.Path);
                var drafts = store.Workspaces().Count(w => w.Project == made.Id);
                return Task.FromResult(projects.FindHosted(made.Id, input.Project) is { } hosted ? Summary(hosted, drafts) : Summary(made, drafts));
            }
            catch (WorkspaceProjectException ex) { throw Failed(ex.Message, ex.Status, ex); }
        })
    {
        Needs = [Need.OnServer(OperationRoles.Admin)],
        TargetInput = [WorkspaceInputName, "project"],
        Text = made => $"Made the {made.Kind} project {made.Id} in the workspace {made.Workspace}.",
    };

    public Operation<WorkspaceInput, DraftList> DraftList => new("draft", "list", "Lists the drafts of a workspace that exist now, with their owners", EffectClass.OfflineOnly,
        (caller, input, _) =>
        {
            var hosted = WorkspaceOf(input.Workspace);
            return Task.FromResult(new DraftList([.. workspaces.List(hosted.Workspace).Select(w => Summary(w, caller))]));
        })
    {
        Needs = [Need.On("project", (WorkspaceInput i) => i.Workspace, role: OperationRoles.Viewer)],
        TargetInput = [WorkspaceInputName],
    };

    public Operation<DraftCreateInput, DraftSummary> DraftCreate => new("draft", "create", "Makes a draft of a workspace: the caller's own branch and folder, started from the workspace's current commit, for edits to any of its projects",
        EffectClass.RepoFilesOnly, (caller, input, _) =>
        {
            var hosted = WorkspaceOf(input.Workspace);
            Workspace made;
            try { made = workspaces.Create(hosted.Workspace, hosted.Root, caller.Person, NameOf(caller), input.Name); }
            catch (ArgumentException ex) { throw new OperationFailedException(ex.Message, ex); }
            catch (GitWorktreeException ex) { throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.Conflict }; }
            Told("created", made, caller, made.Branch);
            return Task.FromResult(Summary(made, caller));
        })
    {
        Needs = [Need.On("project", (DraftCreateInput i) => i.Workspace, role: OperationRoles.Author)],
        TargetInput = [WorkspaceInputName],
        Text = made => $"Made the draft {made.Id} of {made.Workspace} on the branch {made.Branch}.",
    };

    public Operation<DraftInput, DraftAbandoned> DraftAbandon => new("draft", "abandon", "Abandons the caller's own draft: its folder and branch go, with what was not merged",
        EffectClass.RepoFilesOnly, (caller, input, _) =>
        {
            var (hosted, workspace) = Owned(input.Workspace, input.Draft, null, caller, "A draft is abandoned by its owner.");
            ending?.Invoke(workspaces.RootOf(workspace));
            try { workspaces.Abandon(workspace, hosted.Root); }
            catch (GitWorktreeException ex) { throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.Conflict }; }
            Told("abandoned", workspace, caller, workspace.Branch);
            return Task.FromResult(new DraftAbandoned(hosted.Workspace, workspace.Id));
        })
    {
        Needs = [Need.On("project", (WorkspaceInput i) => i.Workspace, role: OperationRoles.Author)],
        Traits = TraitTable.For(EffectClass.RepoFilesOnly) | Traits.Deletes,
        TargetInput = ["draft"],
    };

    public Operation<DraftInput, DraftChanges> DraftChanges => new("draft", "changes", "Lists the files a draft changed since it started, and whether some are not committed yet",
        EffectClass.OfflineOnly, (_, input, _) =>
        {
            var (_, workspace) = InProject(input.Workspace, input.Draft, null);
            var root = workspaces.RootOf(workspace);
            try
            {
                return Task.FromResult(new DraftChanges([.. GitWorkspaceOperations.Changes(root, workspace.ChangesFrom).Select(c => new DraftChangeLine(c.Path, c.Status))],
                    GitWorkspaceOperations.HasUncommitted(root)));
            }
            catch (GitOperationException ex) { throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.Conflict }; }
        })
    {
        Needs = [Need.On("project", (WorkspaceInput i) => i.Workspace, role: OperationRoles.Viewer)],
        TargetInput = ["draft"],
    };

    public Operation<DraftCommitInput, DraftCommitted> DraftCommit => new("draft", "commit", "Commits every change of the caller's own draft, in their name", EffectClass.RepoFilesOnly,
        (caller, input, _) =>
        {
            var (_, workspace) = Owned(input.Workspace, input.Draft, null, caller, "A draft is its owner's.");
            if (string.IsNullOrWhiteSpace(input.Message)) throw new OperationFailedException("A commit needs a message.");
            try
            {
                var sha = GitWorkspaceOperations.Commit(workspaces.RootOf(workspace), input.Message, AuthorOf(caller), workspace.Conflicts);
                // a commit that ends an update moves where the draft's changes are counted from
                WorkspaceApi.AfterCommit(workspaces, workspace);
                if (sha is not null) Told("committed", workspace, caller, input.Message);
                return Task.FromResult(new DraftCommitted(sha is not null, sha));
            }
            catch (GitOperationException ex) { throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.Conflict }; }
        })
    {
        Needs = [Need.On("project", (DraftCommitInput i) => i.Workspace, role: OperationRoles.Author)],
        TargetInput = ["draft"],
        Text = done => done.Committed ? $"Committed {done.Sha}." : "There was nothing to commit.",
    };

    public Operation<DraftInput, DraftMerged> DraftMerge => new("draft", "merge", "Merges a draft's commits into its workspace, in the caller's name, and ends the draft; a conflict changes nothing. A workspace that follows a git remote is merged there: its draft's branch is pushed, with the link where the pull request is opened",
        EffectClass.RepoFilesOnly, (caller, input, _) =>
        {
            var (hosted, workspace) = InProject(input.Workspace, input.Draft, null);
            if (hosted.IsRemote)
            {
                // merged where the remote lives: the draft's branch is pushed there, and the answer says where the pull request is opened
                if (GitWorkspaceOperations.HasUncommitted(workspaces.RootOf(workspace)))
                    throw new OperationFailedException("The draft has changes that are not committed; commit them first, so the pull request holds them.") { Reason = OperationFailures.Conflict };
                try
                {
                    var (branch, link) = WorkspaceApi.PushDraft(projects, hosted, workspaces.RootOf(workspace), workspace.Branch, outbound);
                    Told("pushed", workspace, caller, branch);
                    return Task.FromResult(new DraftMerged(null, false) { Pushed = true, Branch = branch, PullRequestUrl = link });
                }
                catch (Exception ex) when (ex is GitOperationException or GitRemoteException or DbDataKit.Outbound.OutboundRefusedException)
                {
                    throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.Conflict };
                }
            }
            try
            {
                var merged = GitWorkspaceOperations.Merge(hosted.Root, workspace.Branch, AuthorOf(caller));
                if (!merged.Merged)
                    throw new OperationFailedException($"The draft conflicts with the workspace's branch in {string.Join(", ", merged.Conflicts)}; nothing was merged.") { Reason = OperationFailures.Conflict };
                ending?.Invoke(workspaces.RootOf(workspace));
                workspaces.Abandon(workspace, hosted.Root);
                Told("merged", workspace, caller, merged.Sha);
                return Task.FromResult(new DraftMerged(merged.Sha, merged.FastForward));
            }
            catch (GitOperationException ex) { throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.Conflict }; }
            catch (GitWorktreeException ex) { throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.Conflict }; }
        })
    {
        // merging changes what the scheduler and the deploys read, so it is an approver's, as on the screens
        Needs = [Need.On("project", (WorkspaceInput i) => i.Workspace, role: OperationRoles.Approver)],
        TargetInput = ["draft"],
        Text = done => done.Pushed
            ? $"Pushed {done.Branch} to the workspace's remote: open the pull request {(done.PullRequestUrl is { } link ? "at " + link : "where the remote lives")}."
            : $"Merged: the workspace is at {done.Sha}.",
    };

    public Operation<ProjectDraftInput, WorkspaceCheck> DraftCheck => new("draft", "check", "Checks one project of a draft with its kind's own validators: each finding with its file and line", EffectClass.OfflineOnly,
        async (_, input, cancellation) =>
        {
            var (hosted, workspace) = InProject(input.Workspace, input.Draft, input.Project);
            var kindName = hosted.Kind;
            var kind = projects.Kinds.Find(kindName)
                ?? throw new OperationFailedException($"The project '{hosted.Id}' is of a kind this server does not know ({kindName}).") { Reason = OperationFailures.Conflict };
            var found = await DbDataKit.Authoring.Server.DraftCheck.RunAsync(kind, hosted.FolderIn(workspaces.RootOf(workspace)), cancellation).ConfigureAwait(false);
            return new WorkspaceCheck(kind.Name, !found.Any(d => d.IsError), [.. found.Select(d => new WorkspaceDiagnostic(d.Severity, d.Code, d.Message, d.File, d.Line))]);
        })
    {
        Needs = [Need.On("project", (WorkspaceInput i) => i.Workspace, role: OperationRoles.Viewer)],
        TargetInput = ["draft"],
        Text = check => check.Ok ? $"The {check.Kind} draft checks with {check.Diagnostics.Count} finding(s), none an error." : string.Join('\n', check.Diagnostics.Select(d => $"{d.File}:{d.Line}: {d.Severity} {d.Code} {d.Message}")),
    };

    public Operation<ProjectDraftInput, WorkspaceTestRun> TestRun => new("test", "run",
        "Runs a draft's tests and answers each test's outcome and how the tests ran. An integration's tests run in the Workspace's sandbox (no network, no secrets, the slots bound to connection fakes). A Build project's tests (metadata and model tests) run on an in-memory DuckDB with no database, and a failing one answers the rows that violate it", EffectClass.OfflineOnly,
        async (caller, input, cancellation) =>
        {
            var (hosted, workspace) = InProject(input.Workspace, input.Draft, input.Project);
            var kindName = hosted.Kind;
            if (kindName == ProjectKindNames.Build)
            {
                var build = projects.Kinds.Find(kindName) as BuildProjectKind
                    ?? throw new OperationFailedException("This server runs no Build tests.") { Reason = OperationFailures.Conflict };
                try { return BuildTestReport.Of(await build.RunTestsAsync(hosted.FolderIn(workspaces.RootOf(workspace)), cancellation).ConfigureAwait(false)); }
                catch (ProjectKindUnavailableException ex) { throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.Conflict }; }
            }
            if (kindName != ProjectKindNames.Integration)
                throw new OperationFailedException($"The project '{hosted.Id}' is a {kindName} project; only a Build or an integration project's tests run here.") { Reason = OperationFailures.Conflict };
            if (tests is null) throw new OperationFailedException("This server runs no integration tests.") { Reason = OperationFailures.Conflict };
            var report = await tests.RunAsync(hosted.FolderIn(workspaces.RootOf(workspace)), hosted.Id, workspace.Id, caller.Person, cancellation).ConfigureAwait(false);
            return new WorkspaceTestRun(report.Ok, report.Message, report.Isolation,
                [.. report.Tests.Select(t => new WorkspaceTestLine(t.File, t.Passed, t.Message, (long)t.Elapsed.TotalMilliseconds))],
                [.. report.Diagnostics.Select(d => new WorkspaceDiagnostic(d.Severity, d.Code, d.Message, d.File, d.Line))]);
        })
    {
        Needs = [Need.On("project", (WorkspaceInput i) => i.Workspace, role: OperationRoles.Author)],
        TargetInput = ["draft"],
        Text = run => run.Message + string.Concat(run.Tests.Select(t => $"\n{(t.Status == "warn" ? "warned" : t.Passed ? "passed" : "FAILED")} {t.Name ?? t.File}{(t.Message is null ? "" : ": " + t.Message)}")) + $"\n({run.Isolation})",
    };

    public Operation<ConversationRunInput, ConversationRuns> ConversationRun => new("conversation", "run",
        "Runs the scripted test conversations of an agent project's draft, with the model's replies written in each file, so no model is called: each turn's calls, answer, the knowledge the model was given and whether its checks held", EffectClass.OfflineOnly,
        async (_, input, cancellation) =>
        {
            var (hosted, workspace) = AgentDraft(input.Workspace, input.Draft, input.Project);
            var project = AgentProject.Read(AgentProjectKind.ReadFiles(hosted.FolderIn(workspaces.RootOf(workspace))));
            var chosen = project.Conversations.Where(c => input.Path is null || c.File == input.Path).ToList();
            if (input.Path is not null && chosen.Count == 0) throw new OperationFailedException($"The draft has no conversation file '{input.Path}'.") { Reason = OperationFailures.NotFound };
            var runs = new List<ConversationRun>();
            foreach (var conversation in chosen)
            {
                var result = await ConversationRunner.RunAsync(project, conversation, cancellation).ConfigureAwait(false);
                runs.Add(new ConversationRun(result.Agent, result.File, result.Title, result.Passed, result.Problem,
                    [.. result.Turns.Select(t => new ConversationTurn(t.User, [.. t.Calls.Select(c => new ConversationCall(c.Tool, c.Arguments, c.Result, c.IsError))], t.Answer, t.Given,
                        [.. t.Checks.Select(c => new ConversationCheckResult(c.Check, c.Passed, c.Message))], t.Passed, t.Problem))]));
            }
            var diagnostics = project.Diagnostics.Select(AgentProjectKind.Say).Select(d => new WorkspaceDiagnostic(d.Severity, d.Code, d.Message, d.File, d.Line)).ToList();
            var passed = runs.Count(r => r.Passed);
            var message = runs.Count == 0 ? "The draft has no scripted conversation: add one in agents/<name>/tests/conversations/." : $"{passed} of {runs.Count} conversation(s) passed.";
            return new ConversationRuns(runs.Count > 0 && passed == runs.Count && !diagnostics.Any(d => d.Severity == "error"), message, runs, diagnostics);
        })
    {
        Needs = [Need.On("project", (ConversationRunInput i) => i.Workspace, role: OperationRoles.Viewer)],
        TargetInput = ["draft", "path"],
        Text = run => run.Message + string.Concat(run.Conversations.Select(c => $"\n{(c.Passed ? "passed" : "FAILED")} {c.File}" + string.Concat(c.Turns.SelectMany(t => t.Checks.Where(k => !k.Passed).Select(k => $"\n  {k.Check}: {k.Message}")))
            + string.Concat(c.Turns.Where(t => t.Problem is not null).Select(t => "\n  " + t.Problem)) + (c.Problem is null ? "" : "\n  " + c.Problem))),
    };

    public Operation<KnowledgePreviewInput, KnowledgePreview> KnowledgePreview => new("knowledge", "preview",
        "Says what a knowledge file of an agent project's draft is about and which of its agents it reaches: given from the start, given once the work touches its subject, found by search, or not at all", EffectClass.OfflineOnly,
        (_, input, _) =>
        {
            var (hosted, workspace) = AgentDraft(input.Workspace, input.Draft, input.Project);
            var files = new Dictionary<string, string>(AgentProjectKind.ReadFiles(hosted.FolderIn(workspaces.RootOf(workspace))), StringComparer.Ordinal);
            string path;
            try { path = WorkspaceFiles.Normalize(input.Path); }
            catch (WorkspaceFileException ex) { throw Failed(ex.Message, ex.Status, ex); }
            if (!AgentProject.IsKnowledgeFile(path)) throw new OperationFailedException($"'{path}' is not a knowledge file: an item is a .md file under knowledge/ or agents/<name>/knowledge/.");
            if (input.Content is { } typed) files[path] = typed;
            else if (!files.ContainsKey(path)) throw new OperationFailedException($"The draft has no file '{path}'.") { Reason = OperationFailures.NotFound };
            var project = AgentProject.Read(files);
            var diagnostics = project.Diagnostics.Where(d => d.Path == path).Select(AgentProjectKind.Say).Select(d => new WorkspaceDiagnostic(d.Severity, d.Code, d.Message, d.File, d.Line)).ToList();
            var parts = path.Split('/');
            var owner = parts[0] == AgentProject.AgentsFolder ? parts[1] : null;
            var folder = owner is null ? AgentProject.KnowledgeFolder : $"{AgentProject.AgentsFolder}/{owner}/{AgentProject.KnowledgeFolder}";
            var id = path[(folder.Length + 1)..];
            var item = (owner is null ? project.Knowledge : project.Agent(owner)?.OwnKnowledge)?.FirstOrDefault(i => i.Id == id);
            if (item is null) return Task.FromResult(new KnowledgePreview(path, null, null, [], [], diagnostics));
            var reaches = project.Agents.Where(a => a.Definition is not null && (owner is null || a.Name == owner))
                .Select(a => KnowledgeReach.Of(item, a.Definition!, owner is null ? AgentProject.ProjectSource : AgentProject.AgentSource))
                .Select(r => new KnowledgeAgentReach(r.Agent, r.Reach, r.Why)).ToList();
            return Task.FromResult(new KnowledgePreview(path, item.Title, item.Role.ToString().ToLowerInvariant(), [.. item.About.Select(s => s.Key)], reaches, diagnostics));
        })
    {
        Needs = [Need.On("project", (KnowledgePreviewInput i) => i.Workspace, role: OperationRoles.Viewer)],
        TargetInput = ["draft", "path"],
        Text = preview => preview.Title is null ? string.Join('\n', preview.Diagnostics.Select(d => d.Message))
            : $"{preview.Path} ({preview.Role}) is about {(preview.Subjects.Count == 0 ? "nothing in particular" : string.Join(", ", preview.Subjects))}." + string.Concat(preview.Agents.Select(a => $"\n{a.Agent}: {a.Reach}. {a.Why}")),
    };

    public Operation<ProjectDraftInput, BuildSupportMatrix> MatrixShow => new("matrix", "show",
        "Shows Build's support matrix for the engines of a Build project draft's connections: each construct of DuckDB's SQL and how each engine supports it", EffectClass.OfflineOnly,
        (_, input, _) =>
        {
            var (hosted, workspace) = InProject(input.Workspace, input.Draft, input.Project);
            var kindName = hosted.Kind;
            var build = projects.Kinds.Find(kindName) as BuildProjectKind
                ?? throw new OperationFailedException($"The project '{hosted.Id}' is a {kindName} project; the support matrix is a Build project's.") { Reason = OperationFailures.Conflict };
            try { return Task.FromResult(build.SupportMatrix(hosted.FolderIn(workspaces.RootOf(workspace)))); }
            catch (ProjectKindUnavailableException ex) { throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.Conflict }; }
        })
    {
        Needs = [Need.On("project", (WorkspaceInput i) => i.Workspace, role: OperationRoles.Viewer)],
        TargetInput = ["draft"],
        Text = matrix => matrix.Targets.Count == 0
            ? "The project has no connection of an engine Build builds on."
            : $"Matrix {matrix.Version} for {string.Join(", ", matrix.Targets)}:\n" + string.Join('\n', matrix.Constructs.Select(r => $"{r.Construct}: {string.Join(", ", r.Cells.Select((c, i) => $"{matrix.Targets[i]} {c.Status}"))}")),
    };

    public Operation<ModelColumnsInput, ModelColumns> ModelColumns => new("model", "columns",
        "Gives the logical type a Build model declares for each column a query on a connection returns (the Runner's describe answers the engine's types); a column with none is answered with the reason", EffectClass.OfflineOnly,
        (_, input, _) =>
        {
            var (hosted, workspace) = InProject(input.Workspace, input.Draft, input.Project);
            var kindName = hosted.Kind;
            var build = projects.Kinds.Find(kindName) as BuildProjectKind
                ?? throw new OperationFailedException($"The project '{hosted.Id}' is a {kindName} project; a model's columns are a Build project's.") { Reason = OperationFailures.Conflict };
            try { return Task.FromResult(new ModelColumns(build.ColumnTypes(hosted.FolderIn(workspaces.RootOf(workspace)), input.Connection, input.Columns))); }
            catch (ProjectKindUnavailableException ex) { throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.Conflict }; }
            catch (ArgumentException ex) { throw new OperationFailedException(ex.Message, ex) { Reason = OperationFailures.NotFound }; }
        })
    {
        Needs = [Need.On("project", (ModelColumnsInput i) => i.Workspace, role: OperationRoles.Viewer)],
        TargetInput = ["draft"],
        Text = answer => string.Join('\n', answer.Columns.Select(c => c.Type is { } t ? $"{c.Name}: {t}{(c.Nullable ? "" : " not null")}" : $"{c.Name}: no logical type ({c.Reason})")),
    };

    public Operation<WorkspaceScriptTestInput, WorkspaceScriptTest> ScriptTest => new("script", "test",
        "Tests a Sync draft's script in the Workspace's sandbox against generated input, with no connection: each case, the lines it logged, and how it ran", EffectClass.OfflineOnly,
        async (caller, input, cancellation) =>
        {
            var (hosted, workspace) = InProject(input.Workspace, input.Draft, input.Project);
            var kindName = hosted.Kind;
            if (kindName != ProjectKindNames.Sync)
                throw new OperationFailedException($"The project '{hosted.Id}' is a {kindName} project; only a sync project's scripts are tested here.") { Reason = OperationFailures.Conflict };
            if (scriptTests is null) throw new OperationFailedException("This server tests no Sync scripts.") { Reason = OperationFailures.Conflict };
            var report = await scriptTests.RunAsync(hosted.FolderIn(workspaces.RootOf(workspace)), input.Name, input.Rows ?? DbDataKit.Sync.Scripting.ScriptSampleTest.DefaultRows, hosted.Id, workspace.Id, caller.Person, cancellation).ConfigureAwait(false);
            var o = report.Outcome;
            return new WorkspaceScriptTest(report.Ok, report.Message, report.Isolation, input.Name, o?.Kind ?? "", o?.Source ?? "",
                [.. (o?.Cases ?? []).Select(c => new WorkspaceScriptCase(c.Input, c.Output, c.Note))], o?.Log ?? [], o?.Error);
        })
    {
        Needs = [Need.On("project", (WorkspaceScriptTestInput i) => i.Workspace, role: OperationRoles.Author)],
        TargetInput = ["draft", "name"],
        Text = run => run.Message + string.Concat(run.Cases.Select(c => $"\n{c.Input} -> {c.Output ?? "(nothing)"}{(c.Note is null ? "" : " (" + c.Note + ")")}")) + $"\n({run.Isolation})",
    };

    public Operation<FileListInput, WorkspaceFileList> FileList => new("file", "list", "Lists the files of a draft with their sizes", EffectClass.OfflineOnly,
        (_, input, _) =>
        {
            var (hosted, workspace) = InProject(input.Workspace, input.Draft, input.Project);
            var files = WorkspaceFiles.List(hosted.FolderIn(workspaces.RootOf(workspace)));
            return Task.FromResult(new WorkspaceFileList([.. files.Select(f => new WorkspaceFileLine(f.Path, f.Size))], files.Count >= WorkspaceFiles.MaxFiles));
        })
    {
        Needs = [Need.On("project", (WorkspaceInput i) => i.Workspace, role: OperationRoles.Viewer)],
        TargetInput = ["draft"],
    };

    public Operation<FileInput, FileText> FileRead => new("file", "read", "Reads the text of one file of a draft", EffectClass.OfflineOnly,
        (_, input, _) =>
        {
            var (hosted, workspace) = InProject(input.Workspace, input.Draft, input.Project);
            try { return Task.FromResult(new FileText(WorkspaceFiles.Normalize(input.Path), WorkspaceFiles.Read(hosted.FolderIn(workspaces.RootOf(workspace)), input.Path))); }
            catch (WorkspaceFileException ex) { throw Failed(ex.Message, ex.Status, ex); }
        })
    {
        Needs = [Need.On("project", (FileInput i) => i.Workspace, role: OperationRoles.Viewer)],
        TargetInput = ["path"],
    };

    public Operation<FileWriteInput, FileWritten> FileWrite => new("file", "write", "Writes the whole text of one file of the caller's own draft, making it when it is new; a save is not history, the commit is",
        EffectClass.RepoFilesOnly, (caller, input, _) =>
        {
            var (hosted, workspace) = Owned(input.Workspace, input.Draft, input.Project, caller, "A draft is its owner's.");
            try
            {
                var made = WorkspaceFiles.Write(hosted.FolderIn(workspaces.RootOf(workspace)), input.Path, input.Content);
                var path = WorkspaceFiles.Normalize(input.Path);
                Told("file-written", workspace, caller, path);
                return Task.FromResult(new FileWritten(path, made, System.Text.Encoding.UTF8.GetByteCount(input.Content)));
            }
            catch (WorkspaceFileException ex) { throw Failed(ex.Message, ex.Status, ex); }
        })
    {
        Needs = [Need.On("project", (FileWriteInput i) => i.Workspace, role: OperationRoles.Author)],
        TargetInput = ["path"],
        Text = written => $"{(written.Created ? "Made" : "Saved")} {written.Path} ({written.Size} bytes).",
    };

    /// <summary>The folder of a draft a recording is added under: the integration's tests read their fixtures there.</summary>
    public const string RecordingFolder = "tests/";

    /// <summary>
    /// Adds a recording of an outside API to a draft's tests: the text is read as an <c>http-recording/1</c> file first, so one that holds a credential or a cookie, or is not a recording at all, is refused naming the
    /// entry, and nothing is written. The file is written into the draft and not committed. The run's page of a Runner offers it once the person has reviewed every request and answer; an agent's call asks the
    /// person every time, whatever the install's prompting says, and the console's approval shows the recording the same way.
    /// Design: docs/integrations.md#recordings-of-a-run
    /// </summary>
    public Operation<RecordingAddInput, FileWritten> RecordingAdd => new("recording", "add", "Adds a recording of an outside API (an http-recording/1 file, such as a Runner's recorded run gives) to the tests of the caller's own draft",
        EffectClass.RepoFilesOnly, (caller, input, _) =>
        {
            var (hosted, workspace) = Owned(input.Workspace, input.Draft, input.Project, caller, "A draft is its owner's.");
            string path;
            try { path = WorkspaceFiles.Normalize(input.Path); }
            catch (WorkspaceFileException ex) { throw Failed(ex.Message, ex.Status, ex); }
            if (!path.StartsWith(RecordingFolder, StringComparison.Ordinal))
                throw new OperationFailedException($"A recording is added under {RecordingFolder}, where the tests read it; '{path}' is not.");
            try { DbDataKit.Jobs.Testing.HttpRecording.Parse(input.Content, path); }
            catch (DbDataKit.Jobs.Testing.RecordingException ex) { throw new OperationFailedException(ex.Message + " Nothing was written.", ex); }
            try
            {
                var made = WorkspaceFiles.Write(hosted.FolderIn(workspaces.RootOf(workspace)), path, input.Content);
                Told("file-written", workspace, caller, path);
                return Task.FromResult(new FileWritten(path, made, System.Text.Encoding.UTF8.GetByteCount(input.Content)));
            }
            catch (WorkspaceFileException ex) { throw Failed(ex.Message, ex.Status, ex); }
        })
    {
        Needs = [Need.On("project", (RecordingAddInput i) => i.Workspace, role: OperationRoles.Author)],
        TargetInput = ["path"],
        // the person reads what an agent's add puts into the draft before it runs, as they do on the Runner's review
        AsksEveryTime = true,
        Text = written => $"{(written.Created ? "Added" : "Replaced")} the recording {written.Path} ({written.Size} bytes).",
    };

    public Operation<FileInput, FileDeleted> FileDelete => new("file", "delete", "Deletes one file of the caller's own draft", EffectClass.RepoFilesOnly,
        (caller, input, _) =>
        {
            var (hosted, workspace) = Owned(input.Workspace, input.Draft, input.Project, caller, "A draft is its owner's.");
            try
            {
                WorkspaceFiles.Delete(hosted.FolderIn(workspaces.RootOf(workspace)), input.Path);
                var path = WorkspaceFiles.Normalize(input.Path);
                Told("file-deleted", workspace, caller, path);
                return Task.FromResult(new FileDeleted(path));
            }
            catch (WorkspaceFileException ex) { throw Failed(ex.Message, ex.Status, ex); }
        })
    {
        Needs = [Need.On("project", (FileInput i) => i.Workspace, role: OperationRoles.Author)],
        // a change that was not committed is lost with the file
        Traits = TraitTable.For(EffectClass.RepoFilesOnly) | Traits.Deletes,
        TargetInput = ["path"],
    };

    public Operation<ProjectDraftInput, BuildSummary> BuildStart => new("build", "start", "Starts a build of a draft: the kind's check, then what the project publishes (an app, a package, models); it runs in the background, and build show tells how it ended",
        EffectClass.RepoFilesOnly, (caller, input, _) =>
        {
            var (hosted, workspace) = InProject(input.Workspace, input.Draft, input.Project);
            try { return Task.FromResult(Summary(builds.Request(hosted, hosted.Kind, workspace, caller.Person), null)); }
            catch (WorkspaceBuildException ex) { throw Failed(ex.Message, ex.Status, ex); }
        })
    {
        Needs = [Need.On("project", (WorkspaceInput i) => i.Workspace, role: OperationRoles.Author)],
        TargetInput = ["draft"],
        Text = build => $"Build {build.Id} of {build.Workspace}/{build.Project} in the draft {build.Draft} is {build.Status}.",
    };

    public Operation<BuildInput, BuildSummary> BuildShow => new("build", "show", "Shows a build of a draft: its status and, once it ended, what the kind's validators found", EffectClass.OfflineOnly,
        (_, input, _) =>
        {
            var (hosted, workspace) = InProject(input.Workspace, input.Draft, input.Project);
            if (!Guid.TryParse(input.Build, out var id) || builds.Find(hosted.Key, workspace.Id, id) is not { } found)
                throw new OperationFailedException($"The draft {workspace.Id} of {hosted.Workspace} has no build '{input.Build}'.") { Reason = OperationFailures.NotFound };
            return Task.FromResult(Summary(found.Row, found.Result));
        })
    {
        Needs = [Need.On("project", (BuildInput i) => i.Workspace, role: OperationRoles.Viewer)],
        TargetInput = ["build"],
        Text = build => $"Build {build.Id} is {build.Status}{(build.Message is { Length: > 0 } m ? ": " + m : ".")}",
    };

    /// <summary>Every operation of the Workspace, in the order of its golden list.</summary>
    public IReadOnlyList<Operation> All =>
    [
        ProjectList, ProjectCreate,
        DraftList, DraftCreate, DraftAbandon, DraftChanges, DraftCommit, DraftMerge, DraftCheck, TestRun, ConversationRun, KnowledgePreview, MatrixShow, ModelColumns, ScriptTest,
        FileList, FileRead, FileWrite, FileDelete, RecordingAdd,
        BuildStart, BuildShow,
    ];

    private (AuthoringProject Project, Workspace Workspace) AgentDraft(string workspace, string draft, string project)
    {
        var (hosted, found) = InProject(workspace, draft, project);
        var kind = hosted.Kind;
        return kind == AgentProjectKind.KindName ? (hosted, found)
            : throw new OperationFailedException($"The project '{hosted.Id}' is a {kind} project; this is an agent project's.") { Reason = OperationFailures.Conflict };
    }

    private AuthoringProject WorkspaceOf(string workspace) =>
        projects.FindWorkspace(workspace) ?? throw new OperationFailedException($"This server hosts no workspace '{workspace}'.") { Reason = OperationFailures.NotFound };

    /// <summary>The draft, with the project it names (null: the whole workspace, whose paths are the repository's).</summary>
    private (AuthoringProject Project, Workspace Workspace) InProject(string workspace, string draft, string? project)
    {
        var hosted = project is null ? WorkspaceOf(workspace)
            : projects.Find(workspace, project) ?? throw new OperationFailedException($"The workspace '{workspace}' has no project '{project}'.") { Reason = OperationFailures.NotFound };
        var found = workspaces.Find(hosted.Workspace, draft) ?? throw new OperationFailedException($"The workspace {hosted.Workspace} has no draft '{draft}'.") { Reason = OperationFailures.NotFound };
        return (hosted, found);
    }

    // a draft is its owner's: this compares the person, never a role
    private (AuthoringProject Project, Workspace Workspace) Owned(string workspace, string draft, string? project, OperationCaller caller, string refusal)
    {
        var (hosted, found) = InProject(workspace, draft, project);
        return found.Owner == caller.Person ? (hosted, found) : throw new OperationFailedException(refusal) { Reason = OperationFailures.Forbidden };
    }

    private static OperationFailedException Failed(string message, int status, Exception inner) => new(message, inner)
    {
        Reason = status switch { 403 => OperationFailures.Forbidden, 404 => OperationFailures.NotFound, 409 => OperationFailures.Conflict, 413 => OperationFailures.TooLarge, _ => null },
    };

    private static ProjectSummary Summary(WorkspaceProjectRow p, int drafts) => new(p.Id, p.Kind, p.Title, drafts, p.CreatedAt) { Workspace = p.Id };

    private static ProjectSummary Summary(HostedProject p, int drafts) =>
        new(p.Project.Name, p.Project.Kind, p.Workspace.Id == p.Project.Name ? p.Workspace.Title : null, drafts, p.Workspace.CreatedAt) { Workspace = p.Workspace.Id, Path = p.Project.Path };

    private static DraftSummary Summary(Workspace w, OperationCaller caller) => new(w.Project, w.Id, w.Name, w.OwnerName, w.Owner == caller.Person, w.Branch, w.Base, w.Created);

    private static BuildSummary Summary(WorkspaceBuildRow b, JsonObject? result) => new(b.Project[..Math.Max(0, b.Project.IndexOf('/'))], b.WorkspaceId, WorkspaceBuilds.NameOf(b.Project), b.Id.ToString("D"), b.Status, b.CommitSha, b.Message, b.RequestedAt, b.FinishedAt,
        [.. (result?["diagnostics"] as JsonArray ?? []).OfType<JsonObject>().Select(d => new WorkspaceDiagnostic(
            Text(d, "severity") ?? "error", Text(d, "code"), Text(d, "message") ?? Text(d, "title") ?? "", Text(d, "file"), d["line"] is JsonValue line && line.TryGetValue<int>(out var n) ? n : null))]);

    private static string? Text(JsonObject node, string name) => node[name] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}
