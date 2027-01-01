using DbDataKit.DataModel.Runner;
using DbDataKit.Deploy;
using DbDataKit.Catalog;
using DbDataKit.Sync.Provisioning;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Authoring;
using DbDataKit.Config.Git;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace DbDataKit.Authoring.Server;

/// <summary>
/// Makes the sample rows of a store draft per entity, in the host's process: <c>{ok, error, seed, scale, entities}</c>, each entity with its table, the file that made its rows (null: the
/// generator), its columns, its row count and its first rows as text. The host gives it to <see cref="WorkspaceManagement.Map"/>; this library does not run DuckDB, because serving modules reference it.
/// </summary>
public delegate JsonObject StoreSampleRunner(string root, int seed, int scale, int limit);

/// <summary>
/// Runs the seeds of a build or store draft (<paramref name="kind"/>) in the host's process, writing nothing: <c>{kind, ok, errors, warnings, tables, seeds}</c>, the tables of the draft's model a seed can
/// fill and, for each seed that ran, its table, file, row count, columns, key, delete guard and first <paramref name="limit"/> rows as text. The host gives it to <see cref="WorkspaceManagement.Map"/>; this library does not run
/// DuckDB, because serving modules reference it.
/// Design: DbDataWorkspace/README.md#a-projects-seeds
/// </summary>
public delegate JsonObject SeedPreviewRunner(string root, string kind, int limit);

/// <summary>
/// The management API of the Workspace server (plan 22a GP31). Every call needs a token a paired console issued, and the role the call says:
/// <list type="bullet">
/// <item><c>GET /api/v1/info</c>: who the server is (any role).</item>
/// <item><c>GET /api/v1/workspaces</c> (viewer): the workspaces hosted and their projects. <c>POST /api/v1/workspaces</c> (admin, <c>{"id", "remote"}</c> or <c>{"id", "kind"?, "title"?, "template"?}</c>):
/// a workspace cloned from a git remote, or made with its first project of that name at its root; <c>POST /api/v1/workspaces/{workspace}/projects</c> (admin, <c>{"id", "title"?, "kind"?,
/// "template"?, "path"?}</c>): a new project, in a new workspace or a new folder of one; <c>DELETE .../{workspace}/projects/{project}</c> (admin): the project's line and folder taken out. <c>PUT .../{workspace}/remote</c>
/// (admin) and <c>POST .../{workspace}/fetch</c> (viewer): its remote. <c>GET /api/v1/workspaces/{workspace}/projects/{project}</c> (viewer of the workspace): one project and the package it
/// becomes on a Runner (<c>package</c>, null for a kind that makes none).</item>
/// <item>the calls of a draft, the same as every kind of project has: those the Workspace's operations cover run them (<see cref="WorkspaceScreenRoutes"/>: list, create, abandon, the files of a draft:
/// list, read, write, delete; commit; a project's check), the rest are <see cref="DbDataKit.Authoring.WorkspaceApi"/>'s (move, changes, history, push, merge); and
/// <c>GET /api/v1/workspaces/{workspace}/drafts/{draft}/events</c> (viewer): what happened to a draft, from the state module.</item>
/// <item><c>GET /api/v1/app-build</c> (viewer): whether this server can build an app, and what it lacks. <c>POST .../drafts/{draft}/projects/{project}/builds</c> (author) asks for a build of a project of a draft; <c>GET .../builds</c>, <c>.../builds/{build}</c> and <c>.../builds/{build}/preview[/{path}]</c> (viewer) read them and show the built app, read only
/// (<see cref="WorkspaceBuilds"/>, <see cref="WorkspacePreview"/>). This server sends a build nowhere: the console reads it and deploys it.</item>
/// <item><c>GET .../builds/{build}/contents</c> and <c>.../builds/{build}/files/{sha256}</c> (viewer): what a build holds to send and its record (<see cref="BuildContents"/>, <see cref="BuildRecord"/>), and each file by hash, which the control service reads to deploy the build.</item>
/// </list>
/// What happens to a draft is recorded in the state module as it happens; a record that cannot be written is logged and never turns a finished git operation into an error.
/// </summary>
public static class WorkspaceManagement
{
    /// <summary>
    /// What the server does when something happens to a draft, on a screen or through an operation: it records it in the state module. A save is not history (the commit that takes it is), and a record
    /// that cannot be written is logged and never turns a finished git operation into an error.
    /// </summary>
    public static Action<WorkspaceChange> Recorder(WorkspaceStore store, Action<string> log) => change =>
    {
        try
        {
            switch (change.Kind)
            {
                case "created":
                    store.RecordCreated(new WorkspaceRow(change.Workspace.Project, change.Workspace.Id, change.Workspace.Owner, change.Workspace.OwnerName, change.Workspace.Name, change.Workspace.Branch, change.Workspace.Base, change.Workspace.Created));
                    break;
                case "merged" or "abandoned":
                    store.RecordEnded(change.Workspace.Project, change.Workspace.Id, change.Kind, change.ActorId, change.ActorName, change.Detail);
                    break;
                case "file-written" or "file-moved" or "file-deleted":
                    break;      // a save is not history: the commit that takes it is (the module's kinds are the git ones)
                default:
                    store.RecordEvent(change.Workspace.Project, change.Workspace.Id, change.Kind, change.ActorId, change.ActorName, change.Detail);
                    break;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log($"The record of '{change.Kind}' on workspace {change.Workspace.Project}/{change.Workspace.Id} could not be written: {ex.Message}");
        }
    };

    /// <summary>
    /// Maps the management API. <paramref name="operations"/> are the Workspace's operations, which answer the screens' calls they cover (<see cref="WorkspaceScreenRoutes"/>) through
    /// <paramref name="pipeline"/>, the server's pipeline.
    /// </summary>
    public static void Map(IEndpointRouteBuilder app, string instanceId, string product, string version, WorkspaceStore store, WorkspaceProjects projects, IAuditLog audit, Action<string> log, Workspaces workspaces, WorkspaceBuilds builds,
        WorkspaceOperations operations, DbDataKit.Operations.OperationPipeline pipeline, DbDataKit.Outbound.OutboundGate? outbound = null, StoreSampleRunner? storeSample = null, SeedPreviewRunner? seedPreview = null, SyncSampleRunner? syncSample = null)
    {
        app.MapGet("/api/v1/info", () => Results.Json(new JsonObject
        {
            ["product"] = product,
            ["version"] = version,
            ["instance_id"] = instanceId,
        }));

        static IResult Refused(AuthorizationDecision decision) => DbDataKit.Authoring.WorkspaceApi.Refused(decision);
        static string Actor(ValidatedToken token) => token.SubjectName ?? token.SubjectId;
        void Audit(ValidatedToken token, string command, string? target, string outcome) =>
            audit.Append(new AuditEntry(TimeProvider.System.GetUtcNow(), token.Client.Id, token.Client.Name, token.SubjectId, token.SubjectName, token.IsConsole, command, target, outcome, token.TokenId));
        static async Task<JsonObject?> Body(HttpContext context)
        {
            try { return await JsonSerializer.DeserializeAsync<JsonObject>(context.Request.Body, cancellationToken: context.RequestAborted); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { return null; }
        }

        // ---- projects ----

        app.MapGet("/api/v1/workspaces", (HttpContext context) =>
        {
            var token = context.ManagementToken();
            // a token with no role on the server and none on any project reads nothing; one scoped to some projects lists those and no others
            if (ManagementAuthorization.Authorize(token, ServerRole.Viewer) is { Allowed: false } refused && !token.Projects.Keys.Any(p => ManagementAuthorization.Authorize(token, ServerRole.Viewer, p).Allowed)) return Refused(refused);
            var drafts = store.Workspaces().GroupBy(w => w.Project).ToDictionary(g => g.Key, g => g.Count());
            // the right to read is a workspace's: a token scoped to some workspaces sees their projects and no others. A workspace whose file does not read is named under
            // `workspaces` with the sentence that says why
            var problems = new Dictionary<string, string>(StringComparer.Ordinal);
            var served = projects.Projects(problems);
            return Results.Json(new
            {
                projects = served.Where(p => ManagementAuthorization.Authorize(token, ServerRole.Viewer, p.Workspace.Id).Allowed)
                    .Select(p => new
                    {
                        id = p.Project.Name, kind = p.Project.Kind, title = p.Workspace.Id == p.Project.Name ? p.Workspace.Title : null, drafts = drafts.GetValueOrDefault(p.Workspace.Id), created = p.Workspace.CreatedAt,
                        remote = RemoteOf(p.Workspace, projects.FetchState(p.Workspace.Id, fetch: false)), workspace = p.Workspace.Id, path = p.Project.Path,
                    }),
                workspaces = store.Projects().Where(w => ManagementAuthorization.Authorize(token, ServerRole.Viewer, w.Id).Allowed)
                    .Select(w => new
                    {
                        id = w.Id, title = w.Title, projects = served.Where(p => p.Workspace.Id == w.Id).Select(p => p.Project.Name), drafts = drafts.GetValueOrDefault(w.Id),
                        remote = RemoteOf(w, projects.FetchState(w.Id, fetch: false)), problem = problems.GetValueOrDefault(w.Id),
                    }),
            });
        });

        // a project's git remote as the screens show it: the address (never a login), the branch, the reference to its login, and the last fetch
        static JsonObject? RemoteOf(WorkspaceProjectRow row, WorkspaceRemoteFetch? fetch) => row.Remote is not { } remote ? null : new JsonObject
        {
            ["url"] = GitRemote.Redact(remote.Url), ["branch"] = remote.Branch, ["credential"] = remote.Credential,
            ["fetched_at"] = fetch?.At, ["head"] = fetch?.Head, ["moved"] = fetch?.Moved ?? false, ["failure"] = fetch?.Failure,
        };

        static (WorkspaceProjectRemote? Remote, string? Problem) RemoteIn(JsonObject? body)
        {
            if (body?["remote"] is not JsonObject remote) return (null, null);
            try
            {
                var url = remote["url"]?.GetValue<string>();
                return string.IsNullOrWhiteSpace(url)
                    ? (null, "The remote needs a \"url\".")
                    : (new WorkspaceProjectRemote(url, remote["branch"]?.GetValue<string>(), remote["credential"]?.GetValue<string>()), null);
            }
            // recovery: a remote that is not text is answered with what the body should hold
            catch (InvalidOperationException) { return (null, "The remote is an object with a \"url\" and, optionally, a \"branch\" and a \"credential\" (a vault reference)."); }
        }

        // a new project in a workspace (made when the server does not host it yet); on /api/v1/workspaces, a new workspace: cloned from a git remote, or made with its first project at its root
        async Task<IResult> CreateAsync(HttpContext context, string? workspace)
        {
            var token = context.ManagementToken();
            if (ManagementAuthorization.Authorize(token, ServerRole.Admin) is { Allowed: false } refused) return Refused(refused);
            var body = await Body(context);
            string? id, title, kind, template, path;
            try
            {
                (id, title, kind, template) = (body?["id"]?.GetValue<string>(), body?["title"]?.GetValue<string>(), body?["kind"]?.GetValue<string>() ?? ProjectKindNames.App, body?["template"]?.GetValue<string>());
                path = body?["path"]?.GetValue<string>();
            }
            catch (InvalidOperationException) { id = title = kind = template = path = null; }
            var (remote, problem) = RemoteIn(body);
            if (problem is not null) return Results.Json(new { error = problem }, statusCode: StatusCodes.Status400BadRequest);
            if (id is null || kind is null)
                return Results.Json(new { error = workspace is null
                    ? "The body is a JSON object with the new workspace's \"id\" and either the \"remote\" to clone it from or its first project's \"kind\" (app by default), \"title\" and \"template\"; the project is named as the workspace and is at its root."
                    : "The body is a JSON object with the project's \"id\" (and optionally a \"title\", a \"kind\", app by default, a \"template\" of that kind and the \"path\" of its folder)." }, statusCode: StatusCodes.Status400BadRequest);
            if (remote is not null && workspace is not null) return Results.Json(new { error = "A workspace is cloned from a git remote with POST /api/v1/workspaces; a project is added to a workspace that follows one in a draft." }, statusCode: StatusCodes.Status400BadRequest);
            if (remote is not null && template is not null) return Results.Json(new { error = "A workspace made from a git remote starts as the remote's branch, so it takes no template." }, statusCode: StatusCodes.Status400BadRequest);
            if (remote is not null && path is not null) return Results.Json(new { error = "A workspace made from a git remote lists its projects in its own workspace.yaml, so it takes no \"path\"." }, statusCode: StatusCodes.Status400BadRequest);
            var target = workspace ?? id;
            try
            {
                // from a remote: cloned through the outbound list as the remote's login; else the kind's starter in a new repository or a new folder of the workspace
                var made = remote is not null
                    ? projects.CreateFromRemote(id, kind, title, remote, token.SubjectId)
                    : projects.Create(id, kind, title, new GitAuthor(Actor(token), $"{token.SubjectId}@dbdatakit-workspace.local"), token.SubjectId, template, workspace, path);
                Audit(token, "project.create", workspace is null ? id : $"{target}/{id}", "ok");
                var hosted = projects.FindHosted(made.Id, id);
                return Results.Json(new
                {
                    id, kind = hosted?.Project.Kind ?? made.Kind, title = made.Title, drafts = store.Workspaces().Count(w => w.Project == made.Id), created = made.CreatedAt,
                    remote = RemoteOf(made, projects.FetchState(made.Id, fetch: false)), workspace = made.Id, path = hosted?.Project.Path,
                }, statusCode: StatusCodes.Status201Created);
            }
            catch (WorkspaceProjectException ex)
            {
                Audit(token, "project.create", workspace is null ? id : $"{target}/{id}", "refused: " + ex.Message);
                return Results.Json(new { error = ex.Message }, statusCode: ex.Status);
            }
        }

        app.MapPost("/api/v1/workspaces", (Func<HttpContext, Task<IResult>>)(context => CreateAsync(context, null)));
        app.MapPost("/api/v1/workspaces/{workspace}/projects", (string workspace, HttpContext context) => CreateAsync(context, workspace));

        // a project taken out of a workspace (an administrator's): its line in the workspace file and its folder, in one commit on the workspace's branch
        app.MapDelete("/api/v1/workspaces/{workspace}/projects/{project}", (string workspace, string project, HttpContext context) =>
        {
            var token = context.ManagementToken();
            if (ManagementAuthorization.Authorize(token, ServerRole.Admin) is { Allowed: false } refused) return Refused(refused);
            try
            {
                projects.Remove(workspace, project, new GitAuthor(Actor(token), $"{token.SubjectId}@dbdatakit-workspace.local"));
                Audit(token, "project.remove", $"{workspace}/{project}", "ok");
                return Results.NoContent();
            }
            // recovery: the administrator is answered with why the project was not removed, and the workspace is as it was
            catch (WorkspaceProjectException ex)
            {
                Audit(token, "project.remove", $"{workspace}/{project}", "refused: " + ex.Message);
                return Results.Json(new { error = ex.Message }, statusCode: ex.Status);
            }
        });

        // ---- workspaces: the shared calls, and the history this server keeps ----

        // the calls the operations cover run them; the shared calls answer the rest (moving a file, the history, push and merge)
        WorkspaceScreenRoutes.Map(app, operations, pipeline);
        DbDataKit.Authoring.WorkspaceApi.Map(app, projects, workspaces, new WorkspaceApiOptions("dbdatakit-workspace.local", Outbound: outbound ?? projects.Outbound, Changed: Recorder(store, log)));

        app.MapGet(WorkspaceApi.DraftRoute + "/events", (string workspace, string draft, HttpContext context) =>
        {
            if (projects.FindWorkspace(workspace) is not { } hosted) return Results.NotFound();
            var decision = ManagementAuthorization.Authorize(context.ManagementToken(), ServerRole.Viewer, hosted.Workspace);
            if (!decision.Allowed) return Refused(decision);
            return Results.Json(new { events = store.Events(hosted.Workspace, draft).Select(e => new { kind = e.Kind, actor = e.ActorName, detail = e.Detail, at = e.OccurredAt }) });
        });

        // ---- builds, previews and publishing (plan 22a GP35) ----

        app.MapGet("/api/v1/app-build", (HttpContext context) =>
        {
            if (ManagementAuthorization.Authorize(context.ManagementToken(), ServerRole.Viewer) is { Allowed: false } refused && !context.ManagementToken().Projects.Keys.Any(p => ManagementAuthorization.Authorize(context.ManagementToken(), ServerRole.Viewer, p).Allowed)) return Refused(refused);
            var readiness = builds.Readiness();
            return Results.Json(new JsonObject
            {
                ["ready"] = readiness.Ready,
                ["problems"] = new JsonArray([.. readiness.Problems.Select(x => (JsonNode?)x)]),
                ["package_store"] = readiness.Store is { } packages
                    ? new JsonObject { ["folder"] = packages.Folder, ["packages"] = packages.Packages.Count, ["files"] = packages.FileCount, ["digest"] = packages.Digest, ["library"] = new JsonArray([.. packages.Library.Select(x => (JsonNode?)x)]) }
                    : null,
                ["bun"] = readiness.BunPath is null ? null : new JsonObject
                {
                    ["path"] = readiness.BunPath, ["source"] = readiness.BunSource, ["sha256"] = readiness.Bun?.Identity?.Sha256, ["version"] = readiness.Bun?.Identity?.Version,
                },
                ["isolation"] = new JsonObject { ["setting"] = readiness.Isolation, ["available"] = readiness.CanIsolate },
                ["sandbox"] = readiness.Sandbox is { } sandbox ? new JsonObject { ["missing"] = sandbox.Missing, ["socket"] = sandbox.Socket, ["launcher"] = sandbox.Launcher } : null,
            });
        });

        object DescribeBuild(WorkspaceBuildRow b) => new { id = b.Id, draft = b.WorkspaceId, status = b.Status, commit = b.CommitSha, requested_by = b.RequestedBy, message = b.Message, requested = b.RequestedAt, started = b.StartedAt, finished = b.FinishedAt };

        // the project of a build route, and whether this caller may do this in it; the failure is the answer
        IResult? InProject(string workspace, string project, HttpContext context, ServerRole needed, out AuthoringProject hosted)
        {
            hosted = null!;
            if (projects.Find(workspace, project) is not { } found) return Results.NotFound();
            hosted = found;
            var decision = ManagementAuthorization.Authorize(context.ManagementToken(), needed, found.Workspace);
            return decision.Allowed ? null : Refused(decision);
        }

        // a workspace's git remote: given, changed or taken away by an administrator; the workspace is brought together with it, or nothing changes and the answer says why
        app.MapPut("/api/v1/workspaces/{workspace}/remote", async (string workspace, HttpContext context) =>
        {
            var token = context.ManagementToken();
            if (ManagementAuthorization.Authorize(token, ServerRole.Admin) is { Allowed: false } refused) return Refused(refused);
            var body = await Body(context);
            var (remote, problem) = RemoteIn(body);
            if (problem is not null || body is null || !body.ContainsKey("remote") || (remote is null && body["remote"] is not null))
                return Results.Json(new { error = problem ?? "The body is {\"remote\": {\"url\", \"branch\", \"credential\"}}, or {\"remote\": null} to take the remote away." }, statusCode: StatusCodes.Status400BadRequest);
            try
            {
                var (row, outcome) = projects.SetRemote(workspace, remote);
                Audit(token, "workspace.remote", workspace, "ok");
                return Results.Json(new JsonObject
                {
                    ["id"] = row.Id, ["remote"] = RemoteOf(row, projects.FetchState(row.Id, fetch: false)),
                    ["outcome"] = outcome switch { GitAttachOutcome.Pushed => "pushed", GitAttachOutcome.Updated => "updated", GitAttachOutcome.Same => "same", _ => null },
                });
            }
            // recovery: the administrator is answered with why the project was not given the remote, and the project is as it was
            catch (WorkspaceProjectException ex)
            {
                Audit(token, "workspace.remote", workspace, "refused: " + ex.Message);
                return Results.Json(new { error = ex.Message }, statusCode: ex.Status);
            }
        });

        // a fetch of a workspace's remote, for anyone who reads the workspace: the screen asks when it opens, and a fetch within the last half minute is answered from memory
        app.MapPost("/api/v1/workspaces/{workspace}/fetch", (string workspace, HttpContext context) =>
        {
            if (store.FindProject(workspace) is not { } row) return Results.NotFound();
            var decision = ManagementAuthorization.Authorize(context.ManagementToken(), ServerRole.Viewer, row.Id);
            if (!decision.Allowed) return Refused(decision);
            if (row.Remote is null) return Results.Json(new { error = "This workspace follows no git remote." }, statusCode: StatusCodes.Status409Conflict);
            return Results.Json(new JsonObject { ["id"] = row.Id, ["remote"] = RemoteOf(row, projects.FetchState(row.Id, fetch: true)) });
        });

        // one project, for a person who may read it: what the console asks before it starts a read of a database for the project (it learns the package the project becomes on a Runner, and that the person has access).
        // `package` is null for a kind that makes no one package of tasks (an app; a Store project makes one package per model).
        app.MapGet("/api/v1/workspaces/{workspace}/projects/{project}", (string workspace, string project, HttpContext context) =>
        {
            if (InProject(workspace, project, context, ServerRole.Viewer, out var hosted) is { } refused) return refused;
            if (store.FindProject(hosted.Workspace) is not { } row) return Results.NotFound();
            var package = projects.Kinds.Find(hosted.Kind)?.Publishes.Any(r => r is { Product: "runner", What: "package" }) == true ? PackageArtifacts.NameOf(hosted.Id) : null;
            return Results.Json(new JsonObject
            {
                ["id"] = hosted.Id, ["kind"] = hosted.Kind, ["title"] = row.Id == hosted.Id ? row.Title : null, ["created"] = row.CreatedAt,
                ["drafts"] = store.Workspaces().Count(w => w.Project == row.Id), ["package"] = package, ["remote"] = RemoteOf(row, projects.FetchState(row.Id, fetch: false)),
                ["workspace"] = row.Id, ["path"] = hosted.Folder,
            });
        });

        // ---- the kinds of project and the check of a draft (plan 33 SC20a) ----

        // what a screen offers when a project is made, and what each kind publishes as and to which product; any role that reads anything may ask
        app.MapGet("/api/v1/project-kinds", (HttpContext context) =>
        {
            var token = context.ManagementToken();
            if (ManagementAuthorization.Authorize(token, ServerRole.Viewer) is { Allowed: false } refused && !token.Projects.Keys.Any(p => ManagementAuthorization.Authorize(token, ServerRole.Viewer, p).Allowed)) return Refused(refused);
            return Results.Json(new JsonObject
            {
                ["kinds"] = new JsonArray([.. projects.Kinds.All.Select(k => (JsonNode?)new JsonObject
                {
                    ["name"] = k.Name,
                    ["title"] = k.Title,
                    ["description"] = k.Description,
                    ["buildable"] = k.Buildable,
                    ["produces"] = k.Produces,
                    ["templates"] = new JsonArray([.. k.Templates.Select(t => (JsonNode?)new JsonObject { ["name"] = t.Name, ["title"] = t.Title, ["description"] = t.Description })]),
                    ["publishes"] = new JsonArray([.. k.Publishes.Select(r => (JsonNode?)new JsonObject { ["product"] = r.Product, ["what"] = r.What, ["description"] = r.Description, ["definition"] = r.Definition })]),
                    // the forms of the kind's files: which files, and the schemas they are made from (Design: DbDataWorkspace/README.md#adding-a-kind-of-project)
                    ["files"] = new JsonArray([.. k.FileSchemas.Select(f => (JsonNode?)new JsonObject { ["pattern"] = f.Pattern, ["schema"] = f.Schema, ["kind"] = f.Kind })]),
                    // which of the kind's files are knowledge items, for the screen to offer the preview on: a regular expression over a file's path
                    ["knowledge_files"] = k.KnowledgeFilePattern,
                    ["schemas"] = new JsonObject(k.Schemas.Select(p => KeyValuePair.Create(p.Key, JsonNode.Parse(p.Value)))),
                })]),
            });
        });

        // the draft checked by its kind's own validators is the operation workspace check (WorkspaceScreenRoutes); a finding is a diagnostic, never an error status

        // compile, lowered text and the offline sample of a draft (plan 33 SC20l): the product's own program on a copy or read only, offline, the draft untouched; an author writes what a compile made through the file routes
        static JsonArray DiagnosticsJson(IEnumerable<ProjectDiagnostic> found) => new([.. found.Select(d => (JsonNode?)new JsonObject { ["severity"] = d.Severity, ["code"] = d.Code, ["message"] = d.Message, ["file"] = d.File, ["line"] = d.Line })]);
        IResult? CompilerOf(string workspace, string project, string draft, HttpContext context, out IDraftCompiler compiler, out string root)
        {
            (compiler, root) = (null!, null!);
            if (InProject(workspace, project, context, ServerRole.Viewer, out var hosted) is { } refused) return refused;
            if (workspaces.Find(hosted.Workspace, draft) is not { } draftRow) return Results.NotFound();
            var kindName = hosted.Kind;
            if (projects.Kinds.Find(kindName) is not IDraftCompiler found) return Results.Json(new { error = $"A project of the kind '{kindName}' has nothing to compile." }, statusCode: StatusCodes.Status409Conflict);
            (compiler, root) = (found, hosted.FolderIn(workspaces.RootOf(draftRow)));
            return null;
        }

        app.MapPost(WorkspaceApi.ProjectRoute + "/compile", async (string workspace, string draft, string project, HttpContext context) =>
        {
            if (CompilerOf(workspace, project, draft, context, out var compiler, out var root) is { } refused) return refused;
            try
            {
                var result = await compiler.CompileAsync(root, context.RequestAborted);
                return Results.Json(new JsonObject
                {
                    ["ok"] = result.Ok,
                    ["message"] = result.Message,
                    ["diagnostics"] = DiagnosticsJson(result.Diagnostics),
                    ["files"] = new JsonArray([.. result.Files.Select(f => (JsonNode?)new JsonObject { ["path"] = f.Path, ["status"] = f.Status, ["content"] = f.Content, ["truncated"] = f.Truncated })]),
                });
            }
            catch (ProjectKindUnavailableException ex) { return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status409Conflict); }
        });

        app.MapPost(WorkspaceApi.ProjectRoute + "/lowered", async (string workspace, string draft, string project, HttpContext context) =>
        {
            if (CompilerOf(workspace, project, draft, context, out var compiler, out var root) is { } refused) return refused;
            var body = await Body(context);
            string? path;
            try { path = body?["path"]?.GetValue<string>(); } catch (InvalidOperationException) { path = null; }
            if (!BuildProjectKind.IsModelPath(path)) return Results.Json(new { error = "The body is a JSON object with the \"path\" of a model file of the project (under models/, .sql or .yml)." }, statusCode: StatusCodes.Status400BadRequest);
            try
            {
                var result = await compiler.LowerAsync(root, path!, context.RequestAborted);
                return Results.Json(new JsonObject
                {
                    ["ok"] = result.Ok,
                    ["diagnostics"] = DiagnosticsJson(result.Diagnostics),
                    ["files"] = new JsonArray([.. result.Files.Select(f => (JsonNode?)new JsonObject { ["path"] = f.Path, ["content"] = f.Content })]),
                });
            }
            catch (ProjectKindUnavailableException ex) { return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status409Conflict); }
        });

        // the lineage of a Build draft, column by column (plan 33 SC20h): `project show graph --columns` on the draft, offline and read only
        app.MapPost(WorkspaceApi.ProjectRoute + "/lineage", async (string workspace, string draft, string project, HttpContext context) =>
        {
            if (CompilerOf(workspace, project, draft, context, out var compiler, out var root) is { } refused) return refused;
            var body = await Body(context);
            const string Shape = "The body is a JSON object with an optional \"column\" (model.column) to follow up and down.";
            string? column;
            try { column = body?["column"]?.GetValue<string>(); }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException) { return Results.Json(new { error = Shape }, statusCode: StatusCodes.Status400BadRequest); }
            if (column is not null && !BuildProjectKind.IsColumnRef(column)) return Results.Json(new { error = Shape }, statusCode: StatusCodes.Status400BadRequest);
            try { return Results.Json(ToolJson(await compiler.LineageAsync(root, column, context.RequestAborted))); }
            catch (ProjectKindUnavailableException ex) { return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status409Conflict); }
        });

        // the mapped models the draft's catalog cache would make (plan 33 SC20k): `project import --from-cache` on a copy; the author writes the ones they choose through the file routes
        app.MapPost(WorkspaceApi.ProjectRoute + "/import-preview", async (string workspace, string draft, string project, HttpContext context) =>
        {
            if (CompilerOf(workspace, project, draft, context, out var compiler, out var root) is { } refused) return refused;
            var body = await Body(context);
            const string Shape = "The body is a JSON object with the \"connection\" of the project and optional \"tables\" (up to 50 schema.table patterns; none refreshes the descriptors the project has).";
            string? connection;
            var tables = new List<string>();
            try
            {
                connection = body?["connection"]?.GetValue<string>();
                if (body?["tables"] is { } asked) foreach (var t in asked.AsArray()) tables.Add(t!.GetValue<string>());
            }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException) { return Results.Json(new { error = Shape }, statusCode: StatusCodes.Status400BadRequest); }
            if (!BuildProjectKind.IsConnectionName(connection) || tables.Count > 50 || tables.Any(t => !BuildProjectKind.IsTablePattern(t))) return Results.Json(new { error = Shape }, statusCode: StatusCodes.Status400BadRequest);
            try { return Results.Json(ToolJson(await compiler.ImportAsync(root, connection!, tables, context.RequestAborted))); }
            catch (ProjectKindUnavailableException ex) { return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status409Conflict); }
        });

        // a store project's sample rows per entity: its samples/ queries and table files, the generator for the rest, run in process by the host's StoreSampleRunner (DuckDB runs in the host, never in this library), the draft untouched
        app.MapPost(WorkspaceApi.ProjectRoute + "/store-sample", async (string workspace, string draft, string project, HttpContext context) =>
        {
            if (InProject(workspace, project, context, ServerRole.Viewer, out var hosted) is { } refused) return refused;
            if (workspaces.Find(hosted.Workspace, draft) is not { } draftRow) return Results.NotFound();
            if (hosted.Kind != ProjectKindNames.Store) return Results.Json(new { error = "Sample rows per entity are for a store project." }, statusCode: StatusCodes.Status409Conflict);
            if (storeSample is null) return Results.Json(new { error = "This server does not make the sample rows of a store project." }, statusCode: StatusCodes.Status409Conflict);
            var body = await Body(context);
            const string Shape = "The body is a JSON object with optional \"seed\" (default 1), \"scale\" (1 to 10000, default 100) and \"limit\" (1 to 500, default 50).";
            int seed, scale, limit;
            try { (seed, scale, limit) = (body?["seed"]?.GetValue<int>() ?? 1, body?["scale"]?.GetValue<int>() ?? 100, body?["limit"]?.GetValue<int>() ?? 50); }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException) { return Results.Json(new { error = Shape }, statusCode: StatusCodes.Status400BadRequest); }
            if (scale is < 1 or > 10000 || limit is < 1 or > 500) return Results.Json(new { error = Shape }, statusCode: StatusCodes.Status400BadRequest);
            var root = hosted.FolderIn(workspaces.RootOf(draftRow));
            return Results.Json(await Task.Run(() => storeSample(root, seed, scale, limit), context.RequestAborted));
        });

        // a replication's sample source tables: each table its mappings read, typed by the draft's catalog cache and filled from samples/ or by the generator, and the replication run on them, in process by the host's SyncSampleRunner (DuckDB runs in the host, never in this library), the draft untouched
        app.MapPost(WorkspaceApi.ProjectRoute + "/sync-sample", async (string workspace, string draft, string project, HttpContext context) =>
        {
            if (InProject(workspace, project, context, ServerRole.Viewer, out var hosted) is { } refused) return refused;
            if (workspaces.Find(hosted.Workspace, draft) is not { } draftRow) return Results.NotFound();
            if (hosted.Kind != ProjectKindNames.Sync) return Results.Json(new { error = "Sample source tables are for a sync project." }, statusCode: StatusCodes.Status409Conflict);
            if (syncSample is null) return Results.Json(new { error = "This server does not make the sample source tables of a sync project." }, statusCode: StatusCodes.Status409Conflict);
            var body = await Body(context);
            const string Shape = "The body is a JSON object with \"replication\" (the folder name under config/replications/) and optional \"seed\" (default 1), \"scale\" (1 to 10000, default 100) and \"limit\" (1 to 500, default 50).";
            string? replication;
            int seed, scale, limit;
            try { (replication, seed, scale, limit) = (body?["replication"]?.GetValue<string>(), body?["seed"]?.GetValue<int>() ?? 1, body?["scale"]?.GetValue<int>() ?? 100, body?["limit"]?.GetValue<int>() ?? 50); }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException) { return Results.Json(new { error = Shape }, statusCode: StatusCodes.Status400BadRequest); }
            if (!SyncSampleSources.IsReplicationName(replication) || scale is < 1 or > 10000 || limit is < 1 or > 500) return Results.Json(new { error = Shape }, statusCode: StatusCodes.Status400BadRequest);
            var root = hosted.FolderIn(workspaces.RootOf(draftRow));
            return Results.Json(await Task.Run(() => syncSample(root, replication!, seed, scale, limit, context.RequestAborted), context.RequestAborted));
        });

        // a build or store draft's seeds run as a deploy would run them, in process by the host's SeedPreviewRunner (DuckDB runs in the host, never in this library), the draft untouched and no target opened
        app.MapPost(WorkspaceApi.ProjectRoute + "/seeds", async (string workspace, string draft, string project, HttpContext context) =>
        {
            if (InProject(workspace, project, context, ServerRole.Viewer, out var hosted) is { } refused) return refused;
            if (workspaces.Find(hosted.Workspace, draft) is not { } draftRow) return Results.NotFound();
            var kind = hosted.Kind;
            if (kind is not (ProjectKindNames.Build or ProjectKindNames.Store)) return Results.Json(new { error = "Seeds are for a build or store project." }, statusCode: StatusCodes.Status409Conflict);
            if (seedPreview is null) return Results.Json(new { error = "This server does not run the seeds of a draft." }, statusCode: StatusCodes.Status409Conflict);
            var body = await Body(context);
            const string Shape = "The body is a JSON object with an optional \"limit\" (1 to 500, default 50): the rows shown of each seed.";
            int limit;
            try { limit = body?["limit"]?.GetValue<int>() ?? 50; }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException) { return Results.Json(new { error = Shape }, statusCode: StatusCodes.Status400BadRequest); }
            if (limit is < 1 or > 500) return Results.Json(new { error = Shape }, statusCode: StatusCodes.Status400BadRequest);
            var root = hosted.FolderIn(workspaces.RootOf(draftRow));
            return Results.Json(await Task.Run(() => seedPreview(root, kind, limit), context.RequestAborted));
        });

        app.MapPost(WorkspaceApi.ProjectRoute + "/sample", async (string workspace, string draft, string project, HttpContext context) =>
        {
            if (CompilerOf(workspace, project, draft, context, out var compiler, out var root) is { } refused) return refused;
            var body = await Body(context);
            const string Shape = "The body is a JSON object with optional \"models\" (up to 20 model files of the project), \"rows\" (1 to 1000, default 50), \"seed\" and \"limit\" (1 to 200, default 20).";
            var models = new List<string>();
            int rows, seed, limit;
            try
            {
                if (body?["models"] is { } asked) foreach (var m in asked.AsArray()) models.Add(m!.GetValue<string>());
                (rows, seed, limit) = (body?["rows"]?.GetValue<int>() ?? 50, body?["seed"]?.GetValue<int>() ?? 1, body?["limit"]?.GetValue<int>() ?? 20);
            }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException) { return Results.Json(new { error = Shape }, statusCode: StatusCodes.Status400BadRequest); }
            if (models.Count > 20 || models.Any(m => !BuildProjectKind.IsModelPath(m)) || rows is < 1 or > 1000 || limit is < 1 or > 200) return Results.Json(new { error = Shape }, statusCode: StatusCodes.Status400BadRequest);
            try
            {
                var result = await compiler.SampleAsync(root, models, rows, seed, limit, context.RequestAborted);
                return Results.Json(new JsonObject { ["ok"] = result.Ok, ["diagnostics"] = DiagnosticsJson(result.Diagnostics), ["data"] = result.Data });
            }
            catch (ProjectKindUnavailableException ex) { return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status409Conflict); }
        });

        // a Sync draft's scripts (plan 33 SC22k): the product's own program on a copy, offline, the draft untouched; listing only reads the manifests
        IResult? SyncToolsOf(string workspace, string project, string draft, HttpContext context, ServerRole needed, out ISyncDraftTools tools, out string root)
        {
            (tools, root) = (null!, null!);
            if (InProject(workspace, project, context, needed, out var hosted) is { } refused) return refused;
            if (workspaces.Find(hosted.Workspace, draft) is not { } draftRow) return Results.NotFound();
            var kindName = hosted.Kind;
            if (projects.Kinds.Find(kindName) is not ISyncDraftTools found) return Results.Json(new { error = $"A project of the kind '{kindName}' has no Sync scripts to run." }, statusCode: StatusCodes.Status409Conflict);
            (tools, root) = (found, hosted.FolderIn(workspaces.RootOf(draftRow)));
            return null;
        }

        static JsonObject ToolJson(DraftToolResult result) => new() { ["ok"] = result.Ok, ["diagnostics"] = DiagnosticsJson(result.Diagnostics), ["data"] = result.Data };

        app.MapGet(WorkspaceApi.ProjectRoute + "/scripts", async (string workspace, string draft, string project, HttpContext context) =>
        {
            if (SyncToolsOf(workspace, project, draft, context, ServerRole.Viewer, out var tools, out var root) is { } refused) return refused;
            try { return Results.Json(ToolJson(await tools.ScriptsAsync(root, context.RequestAborted))); }
            catch (ProjectKindUnavailableException ex) { return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status409Conflict); }
        });

        // the person's unsaved edits a question carries ("unsaved": path to text, null for a file deleted), so the answer reads the draft as they see it
        static Dictionary<string, string?> UnsavedOf(JsonObject? body)
        {
            var unsaved = new Dictionary<string, string?>(StringComparer.Ordinal);
            if (body?["unsaved"] is JsonObject edits) foreach (var (path, text) in edits) unsaved[path] = text?.GetValue<string>();
            else if (body?["unsaved"] is not null) throw new SyncDesignerRefusal("\"unsaved\" is an object of paths and texts.", 400);
            return unsaved;
        }

        // what a Runner's facts read of the source connections, carried by the question: names and settings only, used to answer and kept nowhere
        static Dictionary<string, CachedProvisioningPlan.SourceSettings>? SourceSettingsOf(JsonObject? body)
        {
            if (body?["facts"] is not { } given) return null;
            if (given is not JsonObject connections) throw new SyncDesignerRefusal("\"facts\" is an object by connection name.", 400);
            var sources = new Dictionary<string, CachedProvisioningPlan.SourceSettings>(StringComparer.Ordinal);
            foreach (var (name, value) in connections)
                sources[name] = new((string?)value?["database"], (value?["settings"] as JsonObject ?? []).ToDictionary(p => p.Key, p => p.Value?.GetValue<string>() ?? "", StringComparer.Ordinal));
            return sources;
        }

        // the plan of a Sync draft's provisioning from its catalog cache: offline, read only, the draft untouched; applying is the set's task provision on a Runner.
        // It reads the draft with the unsaved edits the question carries, as the sync Designer's questions do.
        app.MapPost(WorkspaceApi.ProjectRoute + "/provisioning-plan", async (string workspace, string draft, string project, HttpContext context) =>
        {
            if (SyncToolsOf(workspace, project, draft, context, ServerRole.Viewer, out var tools, out var root) is { } refused) return refused;
            var body = await Body(context);
            const string Shape = "The body is a JSON object with the \"replication\" of the project to plan, optional \"unsaved\" edits and optional \"facts\" (by connection: \"database\" and \"settings\").";
            string? replication;
            try { replication = body?["replication"]?.GetValue<string>(); }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException) { return Results.Json(new { error = Shape }, statusCode: StatusCodes.Status400BadRequest); }
            if (!SyncProjectKind.IsName(replication)) return Results.Json(new { error = Shape }, statusCode: StatusCodes.Status400BadRequest);
            try
            {
                using var view = SyncDesigner.DraftView.Open(root, UnsavedOf(body));
                return Results.Json(ToolJson(await tools.ProvisioningPlanAsync(view.Root, replication!, SourceSettingsOf(body), context.RequestAborted)));
            }
            catch (ProjectKindUnavailableException ex) { return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status409Conflict); }
            catch (SyncDesignerRefusal ex) { return Results.Json(new { error = ex.Message }, statusCode: ex.Status); }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException) { return Results.Json(new { error = Shape }, statusCode: StatusCodes.Status400BadRequest); }
        });

        // the sync Designer's questions, answered in this process by Sync's libraries over the draft's files and catalog cache (SyncDesigner): no database, no child
        // process; a question may carry the person's unsaved edits, so the answer reads the draft as they see it. Create mappings answers files and writes none.
        app.MapGet(WorkspaceApi.ProjectRoute + "/sync/script-slots", (string workspace, string draft, string project, HttpContext context) =>
            SyncToolsOf(workspace, project, draft, context, ServerRole.Viewer, out _, out _) is { } refused ? refused : Results.Json(SyncDesigner.ScriptSlotsAnswer()));

        async Task<IResult> SyncDesignerAsync(string workspace, string project, string draft, HttpContext context, ServerRole needed, Func<string, JsonObject, Task<JsonNode>> answer)
        {
            if (SyncToolsOf(workspace, project, draft, context, needed, out _, out var root) is { } refused) return refused;
            var body = await Body(context);
            if (body is null) return Results.Json(new { error = "The body is a JSON object." }, statusCode: StatusCodes.Status400BadRequest);
            try
            {
                using var view = SyncDesigner.DraftView.Open(root, UnsavedOf(body));
                return Results.Json(await answer(view.Root, body));
            }
            catch (SyncDesignerRefusal ex) { return Results.Json(new { error = ex.Message }, statusCode: ex.Status); }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException) { return Results.Json(new { error = "A value of the body is not of the right type: " + ex.Message }, statusCode: StatusCodes.Status400BadRequest); }
        }

        static string? Text(JsonObject body, string key) => body[key]?.GetValue<string>();

        app.MapPost(WorkspaceApi.ProjectRoute + "/sync/capabilities", (string workspace, string draft, string project, HttpContext context) =>
            SyncDesignerAsync(workspace, project, draft, context, ServerRole.Viewer, (root, body) => Task.FromResult(SyncDesigner.CapabilitiesAnswer(root, Text(body, "connection")))));

        app.MapPost(WorkspaceApi.ProjectRoute + "/sync/inferred-columns", (string workspace, string draft, string project, HttpContext context) =>
            SyncDesignerAsync(workspace, project, draft, context, ServerRole.Viewer, (root, body) => SyncDesigner.InferredAnswerAsync(root, Text(body, "replication"), Text(body, "mapping"), context.RequestAborted)));

        // making mappings is the author's, though the answer is only texts: a viewer cannot save them
        app.MapPost(WorkspaceApi.ProjectRoute + "/sync/bulk-create", (string workspace, string draft, string project, HttpContext context) =>
            SyncDesignerAsync(workspace, project, draft, context, ServerRole.Author, (root, body) =>
            {
                var tables = (body["tables"] as JsonArray ?? throw new SyncDesignerRefusal("\"tables\" is a list of {\"schema\", \"table\"}.", 400))
                    .Select(t => t is JsonObject o && Text(o, "table") is { Length: > 0 } table
                        ? new SyncDesigner.TableToMap(Text(o, "schema") ?? "", table)
                        : throw new SyncDesignerRefusal("\"tables\" is a list of {\"schema\", \"table\"}.", 400))
                    .ToList();
                return SyncDesigner.BulkCreateAnswerAsync(root, Text(body, "replication"), tables, context.RequestAborted);
            }));

        // a Sync draft's libraries, drivers and lineage, done in this process by Sync's own code (ISyncRepositoryTools): installing restores packages into the
        // draft and loads none; checking a library against a real connection is the set's task library-validate on a Runner, never this server's
        IResult? SyncRepositoryOf(string workspace, string project, string draft, HttpContext context, ServerRole needed, out ISyncRepositoryTools tools, out string root)
        {
            (tools, root) = (null!, null!);
            if (SyncToolsOf(workspace, project, draft, context, needed, out var draftTools, out root) is { } refused) return refused;
            if (draftTools is not ISyncRepositoryTools found) return Results.Json(new { error = "This project's kind has no Sync libraries or drivers." }, statusCode: StatusCodes.Status409Conflict);
            tools = found;
            return null;
        }

        async Task<IResult> SyncRepositoryAsync(string workspace, string project, string draft, HttpContext context, ServerRole needed, string? audit, Func<ISyncRepositoryTools, string, JsonObject, Task<DraftToolResult>> run)
        {
            if (SyncRepositoryOf(workspace, project, draft, context, needed, out var tools, out var root) is { } refused) return refused;
            var body = HttpMethods.IsGet(context.Request.Method) ? new JsonObject() : await Body(context) ?? new JsonObject();
            DraftToolResult result;
            try { result = await run(tools, root, body); }
            catch (SyncDesignerRefusal ex) { return Results.Json(new { error = ex.Message }, statusCode: ex.Status); }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException) { return Results.Json(new { error = "A value of the body is not of the right type: " + ex.Message }, statusCode: StatusCodes.Status400BadRequest); }
            if (audit is not null) Audit(context.ManagementToken(), audit, $"{workspace}/{project}/{draft}", result.Ok ? "ok" : "refused: " + string.Join(" ", result.Diagnostics.Select(d => d.Message)));
            return Results.Json(ToolJson(result));
        }

        static string Required(JsonObject body, string key) => Text(body, key) is { Length: > 0 } value ? value : throw new SyncDesignerRefusal($"The body needs \"{key}\".", 400);

        app.MapGet(WorkspaceApi.ProjectRoute + "/sync/libraries", (string workspace, string draft, string project, HttpContext context) =>
            SyncRepositoryAsync(workspace, project, draft, context, ServerRole.Viewer, null, (tools, root, _) => tools.LibrariesAsync(root, context.RequestAborted)));

        app.MapPost(WorkspaceApi.ProjectRoute + "/sync/libraries/install", (string workspace, string draft, string project, HttpContext context) =>
            SyncRepositoryAsync(workspace, project, draft, context, ServerRole.Author, "sync.library.install", (tools, root, body) =>
            {
                var packages = (body["packages"] as JsonArray ?? throw new SyncDesignerRefusal("\"packages\" is a list of package ids (or one catalog id).", 400))
                    .Select(p => p?.GetValue<string>() is { Length: > 0 } package ? package : throw new SyncDesignerRefusal("\"packages\" is a list of package ids (or one catalog id).", 400)).ToList();
                return tools.InstallLibraryAsync(root, new SyncLibraryInstall(packages, Required(body, "version"), Text(body, "id"), Text(body, "factory_type")), context.RequestAborted);
            }));

        app.MapPost(WorkspaceApi.ProjectRoute + "/sync/libraries/sync", (string workspace, string draft, string project, HttpContext context) =>
            SyncRepositoryAsync(workspace, project, draft, context, ServerRole.Author, "sync.library.sync", (tools, root, body) => tools.SyncLibrariesAsync(root, Text(body, "id"), context.RequestAborted)));

        app.MapPost(WorkspaceApi.ProjectRoute + "/sync/libraries/uninstall", (string workspace, string draft, string project, HttpContext context) =>
            SyncRepositoryAsync(workspace, project, draft, context, ServerRole.Author, "sync.library.uninstall", (tools, root, body) => tools.UninstallLibraryAsync(root, Required(body, "id"), context.RequestAborted)));

        app.MapGet(WorkspaceApi.ProjectRoute + "/sync/drivers", (string workspace, string draft, string project, HttpContext context) =>
            SyncRepositoryAsync(workspace, project, draft, context, ServerRole.Viewer, null, (tools, root, _) => tools.DriversAsync(root, context.RequestAborted)));

        app.MapPost(WorkspaceApi.ProjectRoute + "/sync/drivers/install", (string workspace, string draft, string project, HttpContext context) =>
            SyncRepositoryAsync(workspace, project, draft, context, ServerRole.Author, "sync.driver.install", (tools, root, body) =>
                tools.InstallDriverAsync(root, new SyncDriverInstall(Required(body, "id"), Required(body, "version"), Text(body, "library"), Text(body, "template"), Text(body, "display_name"),
                    Text(body, "factory_type"), Text(body, "package"), Text(body, "driver_type")), context.RequestAborted)));

        app.MapPost(WorkspaceApi.ProjectRoute + "/sync/drivers/uninstall", (string workspace, string draft, string project, HttpContext context) =>
            SyncRepositoryAsync(workspace, project, draft, context, ServerRole.Author, "sync.driver.uninstall", (tools, root, body) => tools.UninstallDriverAsync(root, Required(body, "id"), context.RequestAborted)));

        // graph, impact or provenance of the draft's replications, as `dbdatasync lineage` answers them, offline and read only
        app.MapPost(WorkspaceApi.ProjectRoute + "/sync/lineage", (string workspace, string draft, string project, HttpContext context) =>
            SyncRepositoryAsync(workspace, project, draft, context, ServerRole.Viewer, null, (tools, root, body) =>
                tools.LineageAsync(root, new SyncLineageQuestion(Required(body, "verb"), Text(body, "node"), Text(body, "kind"), body["depth"]?.GetValue<int>()), context.RequestAborted)));

        app.MapPost(WorkspaceApi.ProjectRoute + "/builds", (string workspace, string draft, string project, HttpContext context) =>
        {
            if (InProject(workspace, project, context, ServerRole.Author, out var hosted) is { } refused) return refused;
            if (workspaces.Find(hosted.Workspace, draft) is not { } draftRow) return Results.NotFound();
            var token = context.ManagementToken();
            try
            {
                var row = builds.Request(hosted, hosted.Kind, draftRow, token.SubjectId);
                Audit(token, "build.request", $"{hosted.Key}/{draft}/{row.Id}", "ok");
                return Results.Json(DescribeBuild(row), statusCode: StatusCodes.Status202Accepted);
            }
            catch (WorkspaceBuildException ex)
            {
                Audit(token, "build.request", $"{hosted.Key}/{draft}", "refused: " + ex.Message);
                return Results.Json(new { error = ex.Message }, statusCode: ex.Status);
            }
        });

        app.MapGet(WorkspaceApi.ProjectRoute + "/builds", (string workspace, string draft, string project, HttpContext context) =>
        {
            if (InProject(workspace, project, context, ServerRole.Viewer, out var hosted) is { } refused) return refused;
            return Results.Json(new { builds = store.Builds(hosted.Key, draft).Select(DescribeBuild) });
        });

        app.MapGet(WorkspaceApi.ProjectRoute + "/builds/{build}", (string workspace, string draft, string project, string build, HttpContext context) =>
        {
            if (InProject(workspace, project, context, ServerRole.Viewer, out var hosted) is { } refused) return refused;
            if (!Guid.TryParse(build, out var buildId) || builds.Find(hosted.Key, draft, buildId) is not { } found) return Results.NotFound();
            return Results.Json(new JsonObject
            {
                ["build"] = JsonSerializer.SerializeToNode(DescribeBuild(found.Row)),
                ["result"] = found.Result,
            });
        });

        // what a build holds to send, for the control service that deploys it: the build's record (where and from which commit it was built, what the kind's validators found) and each item its kind's routes made, with its files
        // by SHA-256; the files themselves are read one by one, by hash. Read only: this server sends nothing anywhere.
        // Design: docs/publishing.md#deploying-a-build-from-the-control-service
        app.MapGet(WorkspaceApi.ProjectRoute + "/builds/{build}/contents", (string workspace, string draft, string project, string build, HttpContext context) =>
        {
            if (InProject(workspace, project, context, ServerRole.Viewer, out var hosted) is { } refused) return refused;
            if (!Guid.TryParse(build, out var buildId) || builds.Find(hosted.Key, draft, buildId) is not { } found) return Results.NotFound();
            var kind = hosted.Kind;
            var items = found.Row.Status == WorkspaceBuildStatus.Succeeded && projects.Kinds.Find(kind) is { } projectKind ? BuildContents.Of(projectKind.Publishes, builds.FolderOf(hosted.Key, buildId)) : [];
            return Results.Json(new JsonObject
            {
                ["record"] = BuildRecord.Describe(instanceId, hosted.Workspace, draft, hosted.Id, kind, buildId, found.Row.Status, found.Row.CommitSha, found.Result),
                ["items"] = new JsonArray([.. items.Select(i => (JsonNode)i.ToJson())]),
            });
        });

        app.MapGet(WorkspaceApi.ProjectRoute + "/builds/{build}/files/{sha256}", (string workspace, string draft, string project, string build, string sha256, HttpContext context) =>
        {
            if (InProject(workspace, project, context, ServerRole.Viewer, out var hosted) is { } refused) return refused;
            if (!Guid.TryParse(build, out var buildId) || builds.Find(hosted.Key, draft, buildId) is not { Row.Status: WorkspaceBuildStatus.Succeeded } || projects.Kinds.Find(hosted.Kind) is not { } projectKind) return Results.NotFound();
            var folder = builds.FolderOf(hosted.Key, buildId);
            var file = BuildContents.Of(projectKind.Publishes, folder).SelectMany(i => i.Files).FirstOrDefault(f => f.Sha256 == sha256.ToLowerInvariant());
            return file is null ? Results.NotFound() : Results.File(Path.Combine(folder, file.Path.Replace('/', Path.DirectorySeparatorChar)), "application/octet-stream");
        });

        // the built app, for a preview: read only, from this server, nothing else (see WorkspacePreview)
        foreach (var route in new[] { WorkspaceApi.ProjectRoute + "/builds/{build}/preview", WorkspaceApi.ProjectRoute + "/builds/{build}/preview/{**path}" })
            app.MapGet(route, (string workspace, string draft, string project, string build, string? path, HttpContext context) =>
            {
                if (InProject(workspace, project, context, ServerRole.Viewer, out var hosted) is { } refused) return refused;
                if (!Guid.TryParse(build, out var buildId) || builds.Find(hosted.Key, draft, buildId) is not { } found) return Results.NotFound();
                return WorkspacePreview.Serve(found.Row, builds.AppFolderOf(hosted.Key, buildId), path);
            });

        // the calls that sent a build to a Runner or a Gateway, ran its tasks there, read a Gateway's catalog or kept a publisher key: this server calls no other
        // service and holds no key, so each answers with the sentence naming the console's call that does it as the person (Design: docs/publishing.md#deploying-a-build-from-the-control-service)
    }
}
