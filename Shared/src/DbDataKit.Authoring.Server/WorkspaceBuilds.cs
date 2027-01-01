using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbDataKit.Apps;
using DbDataKit.Apps.Bundling;
using DbDataKit.Authoring;
using DbDataKit.Files;
using DbDataKit.Sandbox;
using DbDataKit.State;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Authoring.Server;

/// <summary>A build or a preview could not be started or read; <see cref="Status"/> is the HTTP status the route answers with.</summary>
public sealed class WorkspaceBuildException(string message, int status) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>
/// The builds of a draft (plan 22a GP35, part 1): a build of an app project runs <see cref="AppSourceBuilder"/> on the draft's folder with the vendored package store, the administrator's allow-list and the isolation the settings say
/// (<see cref="WorkspaceAppSettings"/>), with the views generated from the manifest, and keeps the result in <c>builds/&lt;project&gt;/&lt;id&gt;</c> of the server's directory: <c>app/</c> is the built folder (what a preview serves and a
/// publish sends) and <c>result.json</c> says what happened, with the bundler's diagnostics split into file, line and reason. Each build is a row of the <c>build</c> table (queued, running, succeeded or failed) and runs in the background with a
/// time limit; the bundler is a child process of the server (Bun, in a network namespace with a cleared environment: the "child process per build"), and the server's own process runs no app code. At most two builds run at once.
/// </summary>
public sealed partial class WorkspaceBuilds : IDisposable
{
    private readonly string directory;
    private readonly WorkspaceStore store;
    private readonly Workspaces workspaces;
    private readonly Func<WorkspaceAppSettings> settings;
    private readonly Action<string> log;
    private readonly ProjectKinds kinds;
    private readonly SandboxServiceSettings? sandbox;
    private readonly SemaphoreSlim slots = new(2);
    private readonly CancellationTokenSource stopping = new();
    private readonly List<Task> running = [];

    // settings is read for each build, so a changed server.yaml applies to the next one. sandbox is the server's sandbox: section: with it, an app's
    // bundler runs in a container of the sandbox launcher, and sandbox.missing decides when none answers; without it (a test that builds alone),
    // the bundler is a child process of this one.
    public WorkspaceBuilds(string directory, WorkspaceStore store, Workspaces workspaces, Func<WorkspaceAppSettings> settings, Action<string> log, ProjectKinds? kinds = null,
        SandboxServiceSettings? sandbox = null)
    {
        this.kinds = kinds ?? StandardProjectKinds.Create();
        this.sandbox = sandbox;
        this.directory = directory;
        this.store = store;
        this.workspaces = workspaces;
        this.settings = settings;
        this.log = log;
        Objects = new ContentFolder(Path.Combine(directory, DbDataKit.Recovery.RecoveryFiles.WorkspaceBuildsFolder, ObjectsFolder));
        // a build that was queued or running when the server stopped will not finish: say so, instead of leaving it running for ever
        foreach (var build in store.BusyBuilds())
            store.SetBuildStatus(build.Id, WorkspaceBuildStatus.Failed, "The server stopped while this build was waiting or running. Build again.");
    }

    /// <summary>
    /// Where the server keeps the detail of a build that could not be run (the exception, its stack), which an administrator reads by the id the build's record names; null keeps none.
    /// Design: docs/error-handling.md#who-reads-a-failures-detail
    /// </summary>
    public DbDataKit.Failures.IFailureDetails? Failures { get; init; }

    /// <summary>The server's log, where a build that could not be run writes its failure's entry with the whole exception; null writes none.</summary>
    public Microsoft.Extensions.Logging.ILogger? FailureLog { get; init; }

    // the edge of a build job: a build that could not be run goes through the one failure path, and its record says why in the words of the server's own code (a file's or the
    // system's text only to an administrator) with the id of the detail kept
    [DbDataKit.Failures.FailureEdge("a Workspace build that could not run")]
    private void CouldNotRun(WorkspaceBuildRow row, Exception ex)
    {
        var detail = DbDataKit.Failures.FailureLog.Fail(FailureLog ?? Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance, ex, $"the build {row.Id} of {row.Project}", Failures);
        var told = Failures is null ? ex.Message : $"{detail.ToldOf(ex)} (failure {detail.Id})";
        Safely(() => store.SetBuildStatus(row.Id, WorkspaceBuildStatus.Failed, $"The build could not be run: {told}"));
        log($"Build {row.Id} of {row.Project}/{row.WorkspaceId} could not be run: {told}");
    }

    /// <summary>The folder of the build store's objects under <c>builds/</c>; a project's id never starts with a dot, so no project's builds are there.</summary>
    public const string ObjectsFolder = ".objects";

    /// <summary>
    /// The files of every build's <c>artifact/</c>, each content once: a build's files are hard links to these objects, so a native library that every build of every project carries takes its
    /// space once. Design: docs/integrations.md#native-libraries
    /// </summary>
    public ContentFolder Objects { get; }

    public string FolderOf(string project, Guid id) => Path.Combine(directory, DbDataKit.Recovery.RecoveryFiles.WorkspaceBuildsFolder, project.Replace('/', Path.DirectorySeparatorChar), id.ToString("D"));

    /// <summary>The project's name in its workspace, from the key a build's row names it by (<see cref="AuthoringProject.Key"/>, <c>sales/models</c>).</summary>
    public static string NameOf(string key) => key[(key.IndexOf('/') + 1)..];

    public string AppFolderOf(string project, Guid id) => Path.Combine(FolderOf(project, id), "app");

    /// <summary>What a kind that produces something to publish wrote for a build (plan 33 SC20d, SC21b, SC22b): <c>package.yaml</c> and <c>files/</c>, or <c>models/</c>.</summary>
    public string ArtifactFolderOf(string project, Guid id) => Path.Combine(FolderOf(project, id), "artifact");

    /// <summary>What a build needs and whether this machine has it.</summary>
    public WorkspaceBuildReadiness Readiness()
    {
        try { return settings().Check(sandbox); }
        catch (InvalidOperationException ex) { return new WorkspaceBuildReadiness([ex.Message], null, null, null, "required", false); }     // a server.yaml that is not valid says where
    }

    /// <summary>
    /// Asks for a build of a draft and returns at once with the queued row; the build runs in the background. Refused (409) when the server cannot build (no store, no Bun, no isolation: the sentences say what to set), when the project is not an
    /// app project, or when the draft has no manifest.
    /// </summary>
    public WorkspaceBuildRow Request(AuthoringProject project, string kind, Workspace workspace, string requestedBy)
    {
        if (kind != ProjectKindNames.App) return RequestArtifact(project, kind, workspace, requestedBy);
        var readiness = Readiness();
        if (!readiness.Ready) throw new WorkspaceBuildException(string.Join(" ", readiness.Problems), 409);
        var root = project.FolderIn(workspaces.RootOf(workspace));
        if (!File.Exists(Path.Combine(root, "app.yaml"))) throw new WorkspaceBuildException("This draft has no app.yaml, so there is nothing to build. An app project has its manifest, app.yaml, at the top.", 409);

        var current = settings();
        var (commit, dirty) = Head(workspaces.RootOf(workspace));
        var row = store.RequestBuild(project.Key, workspace.Id, requestedBy, commit);
        lock (running)
        {
            running.RemoveAll(t => t.IsCompleted);
            running.Add(Task.Run(() => RunAsync(row, root, current, readiness.Store!, dirty)));
        }
        return row;
    }

    /// <summary>
    /// A build of a project that is not an app (plan 33): the kind checks the draft (its validators, in a child process where the product has a program), and when that finds no error it makes what it publishes into <c>artifact/</c> of the build's folder
    /// (<see cref="IProjectKind.ProduceAsync"/>). The findings are the build record, with file and line. Refused (409) for a kind that makes nothing to publish.
    /// </summary>
    private WorkspaceBuildRow RequestArtifact(AuthoringProject project, string kind, Workspace workspace, string requestedBy)
    {
        var projectKind = kinds.Find(kind) ?? throw new WorkspaceBuildException($"This server does not know the kind '{kind}' ({string.Join(", ", kinds.Names)}).", 409);
        if (!projectKind.Produces) throw new WorkspaceBuildException($"A {kind} project is not built here: it is checked, and has nothing to publish.", 409);
        var root = project.FolderIn(workspaces.RootOf(workspace));
        var (commit, dirty) = Head(workspaces.RootOf(workspace));
        var row = store.RequestBuild(project.Key, workspace.Id, requestedBy, commit);
        lock (running)
        {
            running.RemoveAll(t => t.IsCompleted);
            running.Add(Task.Run(() => RunKindAsync(row, projectKind, root, dirty)));
        }
        return row;
    }

    private async Task RunKindAsync(WorkspaceBuildRow row, IProjectKind projectKind, string root, bool dirty)
    {
        var folder = FolderOf(row.Project, row.Id);
        try { await slots.WaitAsync(stopping.Token); }
        catch (OperationCanceledException)
        {
            Safely(() => store.SetBuildStatus(row.Id, WorkspaceBuildStatus.Canceled, "The server stopped before this build started."));
            return;
        }
        try
        {
            Safely(() => store.SetBuildStatus(row.Id, WorkspaceBuildStatus.Running));
            Directory.CreateDirectory(folder);
            var started = DateTimeOffset.UtcNow;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            limit.CancelAfter(TimeSpan.FromMinutes(10));
            ProjectArtifact artifact;
            try
            {
                var findings = await DraftCheck.RunAsync(projectKind, root, limit.Token);
                if (findings.Any(d => d.IsError)) artifact = new(false, findings.First(d => d.IsError).Message, findings);
                else
                {
                    var made = await projectKind.ProduceAsync(root, NameOf(row.Project), ArtifactFolderOf(row.Project, row.Id), limit.Token);
                    artifact = made with { Diagnostics = [.. findings, .. made.Diagnostics] };
                    if (made.Succeeded) KeepOnce(row);
                }
            }
            catch (OperationCanceledException)
            {
                var why = stopping.IsCancellationRequested ? "The server stopped while this build ran." : "The build took longer than ten minutes and was stopped.";
                Safely(() => store.SetBuildStatus(row.Id, stopping.IsCancellationRequested ? WorkspaceBuildStatus.Canceled : WorkspaceBuildStatus.Failed, why));
                return;
            }
            catch (ProjectKindUnavailableException ex) { artifact = new(false, ex.Message, [new("error", "DBD-WS-UNAVAILABLE", ex.Message)]); }
            var result = new JsonObject
            {
                ["status"] = artifact.Succeeded ? WorkspaceBuildStatus.Succeeded : WorkspaceBuildStatus.Failed,
                ["message"] = artifact.Message,
                ["kind"] = projectKind.Name,
                ["diagnostics"] = new JsonArray([.. artifact.Diagnostics.Select(d => (JsonNode?)new JsonObject { ["severity"] = d.Severity, ["code"] = d.Code, ["message"] = d.Message, ["file"] = d.File, ["line"] = d.Line })]),
                ["info"] = new JsonObject((artifact.Info ?? new Dictionary<string, string>()).Select(i => KeyValuePair.Create(i.Key, (JsonNode?)JsonValue.Create(i.Value)))),
                ["uncommitted_changes"] = dirty,
                ["commit"] = row.CommitSha,
                ["seconds"] = Math.Round((DateTimeOffset.UtcNow - started).TotalSeconds, 1),
            };
            File.WriteAllText(Path.Combine(folder, "result.json"), result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            Safely(() => store.SetBuildStatus(row.Id, artifact.Succeeded ? WorkspaceBuildStatus.Succeeded : WorkspaceBuildStatus.Failed, artifact.Message));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            CouldNotRun(row, ex);
        }
        finally
        {
            slots.Release();
        }
    }

    // the build's files become links to the store's objects; a file the system will not link stays a copy, and a build whose files could not be kept once is still the build it was
    private void KeepOnce(WorkspaceBuildRow row)
    {
        try
        {
            var kept = Objects.Keep(ArtifactFolderOf(row.Project, row.Id));
            if (kept.SavedBytes > 0) log($"Build {row.Id} of {row.Project}: {kept.Linked} of {kept.Files} file(s) are links to the build store's objects; {kept.SavedBytes} bytes were kept by an earlier build.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // recovery: the build stays the build it was, its files copies
            FailureLog?.LogWarning(ex, "The files of build {Build} of {Project} could not be linked to the build store's objects; they stay copies.", row.Id, row.Project);
            log($"Build {row.Id} of {row.Project}: its files stay copies, since they could not be linked to the build store's objects: {ex.Message}");
        }
    }

    /// <summary>Waits for the builds in flight (tests, and a server that stops).</summary>
    public async Task WhenIdleAsync()
    {
        Task[] pending;
        lock (running) pending = [.. running];
        await Task.WhenAll(pending);
    }

    private static (string? Commit, bool Dirty) Head(string root)
    {
        try
        {
            using var repository = new LibGit2Sharp.Repository(root);
            return (repository.Head.Tip?.Sha, repository.RetrieveStatus(new LibGit2Sharp.StatusOptions { IncludeUntracked = true }).IsDirty);
        }
        catch (LibGit2Sharp.LibGit2SharpException) { return (null, false); }
    }

    private async Task RunAsync(WorkspaceBuildRow row, string root, WorkspaceAppSettings current, VendoredPackageStore packages, bool dirty)
    {
        var folder = FolderOf(row.Project, row.Id);
        try
        {
            await slots.WaitAsync(stopping.Token);
        }
        catch (OperationCanceledException)
        {
            Safely(() => store.SetBuildStatus(row.Id, WorkspaceBuildStatus.Canceled, "The server stopped before this build started."));
            return;
        }
        try
        {
            Safely(() => store.SetBuildStatus(row.Id, WorkspaceBuildStatus.Running));
            Directory.CreateDirectory(folder);
            var timeout = TimeSpan.FromSeconds(current.BuildTimeoutSeconds);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(stopping.Token);
            limit.CancelAfter(timeout + TimeSpan.FromSeconds(15));      // the bundler stops itself at the timeout; this is the cap on everything around it
            var started = DateTimeOffset.UtcNow;
            AppBuildOutcome outcome;
            // any Bun, wherever it was found, runs only when it is the pinned program
            var bun = current.FindBun();
            try
            {
                outcome = await AppSourceBuilder.BuildAsync(
                    new AppBuildOptions(root, Path.Combine(folder, "app"), Timeout: timeout, Store: packages, Allowed: current.Allowed, Isolation: current.Isolation),
                    _ => bun.Usable ? new AppBundlerChoice(new BunAppBundler(bun.Location.Path!) { Sandbox = Sandbox(current) }) : new AppBundlerChoice(null, bun.Problem), limit.Token);
            }
            catch (OperationCanceledException)
            {
                var why = stopping.IsCancellationRequested ? "The server stopped while this build ran." : $"The build took longer than {current.BuildTimeoutSeconds} seconds and was stopped (apps.buildTimeoutSeconds in server.yaml).";
                Finish(row, folder, started, dirty, current, null, stopping.IsCancellationRequested ? WorkspaceBuildStatus.Canceled : WorkspaceBuildStatus.Failed, why, bun);
                return;
            }
            // the app's node of the dependency graph, a file of its package (docs/lineage.md, "Nodes of what a Gateway serves")
            if (outcome.Succeeded) DbDataKit.Deploy.GatewayBuildNodes.WriteApp(Path.Combine(folder, "app"), PackageArtifacts.NameOf(NameOf(row.Project)), outcome.Manifest!);
            var summary = outcome.Succeeded
                ? $"Built {outcome.Manifest!.Name} {outcome.Manifest.Version}: {outcome.Files} files."
                : outcome.Errors.FirstOrDefault(e => !e.StartsWith("The build failed", StringComparison.Ordinal))?.Trim() ?? "The build failed.";
            Finish(row, folder, started, dirty, current, outcome, outcome.Succeeded ? WorkspaceBuildStatus.Succeeded : WorkspaceBuildStatus.Failed, summary, bun);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            CouldNotRun(row, ex);
        }
        finally
        {
            slots.Release();
        }
    }

    private AppBuildSandbox? Sandbox(WorkspaceAppSettings current) => sandbox is null ? null
        : new AppBuildSandbox(sandbox.Client(), sandbox.Missing, current.BuildMemoryMb, current.BuildCpus, current.BuildProcesses, WorkspaceService);

    /// <summary>This server's name in a refusal of a build that has no sandbox ("This Workspace has no container platform for its sandbox ...").</summary>
    public const string WorkspaceService = "Workspace";

    private void Finish(WorkspaceBuildRow row, string folder, DateTimeOffset started, bool dirty, WorkspaceAppSettings current, AppBuildOutcome? outcome, string status, string message, BunCheck? bun = null)
    {
        var notes = outcome?.Notes.ToList() ?? [];
        // which Bun the build used, so an administrator can tell it from the build's record: its path, its version from bun.pin and its
        // SHA-256; a refused program ran nothing, and the refusal is the build's message
        var identity = bun is { Usable: true } ? bun.Identity : null;
        if (identity is not null) notes.Insert(0, bun!.Describe());
        // what the bundler said when it failed (a file, a line, a reason), else the build's own errors (a manifest that is not valid)
        var diagnostics = new JsonArray();
        foreach (var line in outcome is null ? [] : outcome.Bundler.Count > 0 ? outcome.Bundler : outcome.Errors.ToList()) diagnostics.Add(Diagnostic(line));
        var sandboxed = notes.Contains(BunAppBundler.SandboxedNote);
        var unsandboxed = notes.Any(n => n.StartsWith(BunAppBundler.UnsandboxedNote, StringComparison.Ordinal));
        var isolated = sandboxed || notes.Any(n => n.Contains("network namespace with no route", StringComparison.Ordinal));
        var result = new JsonObject
        {
            ["status"] = status,
            ["message"] = message,
            ["app"] = outcome?.Manifest?.Name,
            ["version"] = outcome?.Manifest?.Version,
            ["entry"] = outcome?.Entry,
            ["files"] = outcome?.Files ?? 0,
            ["bundled"] = new JsonArray([.. (outcome?.Bundled ?? []).Select(f => (JsonNode?)JsonValue.Create(f))]),
            ["notes"] = new JsonArray([.. notes.Select(n => (JsonNode?)JsonValue.Create(n))]),
            ["diagnostics"] = diagnostics,
            ["isolated"] = isolated,
            // how the bundler ran: in the sandbox launcher's container, or without it because none answered and sandbox.missing is allow
            ["sandbox"] = sandboxed ? "sandboxed" : unsandboxed ? "unsandboxed-allowed" : null,
            ["bun"] = identity is null ? null : new JsonObject
            {
                ["path"] = identity.Path, ["version"] = identity.Version, ["sha256"] = identity.Sha256, ["pin"] = identity.Pin,
            },
            ["isolation_setting"] = current.Isolation == NetworkIsolation.Required ? "required" : "auto",
            ["uncommitted_changes"] = dirty,
            ["commit"] = row.CommitSha,
            ["seconds"] = Math.Round((DateTimeOffset.UtcNow - started).TotalSeconds, 1),
        };
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "result.json"), result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        Safely(() => store.SetBuildStatus(row.Id, status, message));
    }

    [GeneratedRegex(@"^\s*(?<file>[^\s:'""]+\.[A-Za-z0-9]+):(?<line>\d+)(?::(?<column>\d+))?:?\s*(?<message>.*)$")]
    private static partial Regex Located();

    /// <summary>A line of the bundler's words as a file, a line and a reason when it names a place (<c>src/main.ts:3: imports 'lodash', which is not...</c>), else only the reason.</summary>
    public static JsonObject Diagnostic(string text)
    {
        var line = text.Trim();
        if (Located().Match(text) is { Success: true } m)
            return new JsonObject { ["file"] = m.Groups["file"].Value, ["line"] = int.Parse(m.Groups["line"].Value), ["message"] = m.Groups["message"].Value.Trim() };
        return new JsonObject { ["message"] = line };
    }

    private void Safely(Action action)
    {
        try { action(); }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            FailureLog?.LogWarning(ex, "A build's record could not be written.");
            log($"A build's record could not be written: {ex.Message}");
        }
    }

    /// <summary>The build's record and what it wrote down, or null when this project has no such build.</summary>
    public (WorkspaceBuildRow Row, JsonObject? Result)? Find(string project, string workspaceId, Guid id)
    {
        if (store.Builds(project, workspaceId, 200).FirstOrDefault(b => b.Id == id) is not { } row) return null;
        var file = Path.Combine(FolderOf(project, id), "result.json");
        try { return (row, File.Exists(file) ? JsonNode.Parse(File.ReadAllText(file)) as JsonObject : null); }
        catch (Exception ex) when (ex is IOException or JsonException) { return (row, null); }
    }

    public void Dispose()
    {
        stopping.Cancel();
        try { WhenIdleAsync().Wait(TimeSpan.FromSeconds(20)); }
        catch (AggregateException) { /* a build that fails is already recorded */ }
        stopping.Dispose();
    }
}
