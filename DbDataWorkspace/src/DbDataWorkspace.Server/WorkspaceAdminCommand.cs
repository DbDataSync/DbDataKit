using DbDataKit.Authoring;
using DbDataKit.Authoring.Server;
using DbDataKit.Cli;
using DbDataKit.Config.Git;
using DbDataKit.State;

namespace DbDataWorkspace.Server;

/// <summary>
/// <c>dbdatakit-workspace project add|create|list</c> and <c>workspace list</c> on the server's directory, with the server stopped or running: the operator's way to give a new server its first project without a console (the management API
/// does the same for a console, with a token). The rules are the API's: a project's name is checked, a taken name is refused, and a project is a git repository.
/// </summary>
public static class WorkspaceAdminCommand
{
    private const string Where = "[--repo <server directory>]";

    /// <summary>The kinds <c>--kind</c> takes, from the registry of kinds.</summary>
    private static readonly string KindChoices = string.Join('|', StandardProjectKinds.Names);

    private static readonly string ProjectRow = DataSchemas.Object([("id", DataSchemas.String), ("kind", DataSchemas.String), ("title", DataSchemas.String), ("path", DataSchemas.String)], "id", "kind");

    public static Noun Project(Func<string, string?>? environment) => new("project", "The projects this server hosts",
    [
        new Verb("create", "Make a new project: a git repository in the server's directory with a first commit", EffectClass.RepoFilesOnly, $"<id> [--title <text>] [--kind {KindChoices}] [--template <name>] {Where}",
            (args, context) => CreateAsync(args, context, environment), DataSchemas.Object([("id", DataSchemas.String), ("kind", DataSchemas.String)], "id", "kind")),
        new Verb("add", "Host a git repository that is already on this machine, in place (merges land in that folder)", EffectClass.RepoFilesOnly, $"<id> --path <repository folder> [--title <text>] [--kind {KindChoices}] [--template <name>] {Where}",
            (args, context) => AddAsync(args, context, environment), DataSchemas.Object([("id", DataSchemas.String), ("kind", DataSchemas.String), ("path", DataSchemas.String)], "id", "kind", "path")),
        new Verb("list", "The projects this server hosts", EffectClass.OfflineOnly, Where,
            (args, context) => ListAsync(args, context, environment), DataSchemas.Object([("projects", DataSchemas.ListOf(ProjectRow))], "projects")),
    ]);

    public static Noun Workspace(Func<string, string?>? environment) => new("workspace", "The drafts people are working on",
    [
        new Verb("list", "The workspaces that exist now, with their owners (a project's with --project)", EffectClass.OfflineOnly, $"[--project <id>] {Where}",
            (args, context) => ListWorkspacesAsync(args, context, environment),
            DataSchemas.Object([("workspaces", DataSchemas.ListOf(DataSchemas.Object([("project", DataSchemas.String), ("id", DataSchemas.String), ("owner", DataSchemas.String), ("branch", DataSchemas.String)], "project", "id", "owner", "branch")))], "workspaces")),
    ]);

    private static string Operator => "local:" + Environment.UserName;

    private static string DirectoryOf(CliArgs parsed, Func<string, string?>? environment) =>
        Path.GetFullPath(parsed.Get("repo") is { Length: > 0 } repo ? repo : WorkspaceSettings.DefaultDirectory(environment));

    private static (WorkspaceStore Store, WorkspaceProjects Projects) Open(string directory, Func<string, string?>? environment)
    {
        var store = new WorkspaceStore(WorkspaceState.Open(directory, environment: environment));
        return (store, new WorkspaceProjects(WorkspaceSettings.VolumeOf(directory, environment), store));
    }

    private static async Task<int> CreateAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "title", "kind", "repo", "template" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count != 1)
        {
            await context.Error.WriteLineAsync($"Usage: project create <id> [--title <text>] [--kind {KindChoices}] [--template <name>] {Where}");
            return CliExit.Usage;
        }
        var directory = DirectoryOf(parsed, environment);
        try
        {
            var (_, projects) = Open(directory, environment);
            var made = projects.Create(parsed.Words[0], parsed.Get("kind") ?? ProjectKindNames.App, parsed.Get("title"), new GitAuthor(Environment.UserName, $"{Environment.UserName}@dbdatakit-workspace.local"), Operator, parsed.Get("template"));
            await context.Out.WriteLineAsync($"Made the {made.Kind} project {made.Id} in {projects.RootOf(made)}.");
            context.Data["id"] = made.Id;
            context.Data["kind"] = made.Kind;
            return CliExit.Ok;
        }
        catch (WorkspaceProjectException ex)
        {
            await context.Error.WriteLineAsync(ex.Message);
            return ex.Status == 400 ? CliExit.Usage : CliExit.Failure;
        }
    }

    private static async Task<int> AddAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "path", "title", "kind", "repo" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count != 1 || parsed.Get("path") is not { Length: > 0 } path)
        {
            await context.Error.WriteLineAsync($"Usage: project add <id> --path <repository folder> [--title <text>] [--kind {KindChoices}] [--template <name>] {Where}");
            return CliExit.Usage;
        }
        try
        {
            var (_, projects) = Open(DirectoryOf(parsed, environment), environment);
            var added = projects.Add(parsed.Words[0], parsed.Get("kind") ?? ProjectKindNames.App, parsed.Get("title"), path, Operator);
            await context.Out.WriteLineAsync($"Hosting {added.Path} as the {added.Kind} project {added.Id}.");
            context.Data["id"] = added.Id;
            context.Data["kind"] = added.Kind;
            context.Data["path"] = added.Path ?? "";
            return CliExit.Ok;
        }
        catch (WorkspaceProjectException ex)
        {
            await context.Error.WriteLineAsync(ex.Message);
            return ex.Status == 400 ? CliExit.Usage : CliExit.Failure;
        }
    }

    private static async Task<int> ListAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "repo" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 0) { await context.Error.WriteLineAsync($"Usage: project list {Where}"); return CliExit.Usage; }
        var (_, projects) = Open(DirectoryOf(parsed, environment), environment);
        // each project of each workspace, with the folder that holds its files; a workspace whose workspace.yaml does not read is named with why
        var problems = new Dictionary<string, string>(StringComparer.Ordinal);
        var all = projects.Projects(problems);
        foreach (var p in all) await context.Out.WriteLineAsync($"{p.Project.Name}  {p.Project.Kind}  {p.Served.FolderIn(p.Served.Root)}");
        foreach (var (workspace, problem) in problems) await context.Out.WriteLineAsync($"{workspace}: {problem}");
        if (all.Count == 0 && problems.Count == 0) await context.Out.WriteLineAsync("This server hosts no project. Make one with: project create <id>");
        context.Data["projects"] = all.Select(p => new Dictionary<string, object?>
        {
            ["id"] = p.Project.Name, ["kind"] = p.Project.Kind, ["title"] = p.Workspace.Id == p.Project.Name ? p.Workspace.Title ?? "" : "", ["path"] = p.Served.FolderIn(p.Served.Root), ["workspace"] = p.Workspace.Id,
        }).ToList();
        return CliExit.Ok;
    }

    private static async Task<int> ListWorkspacesAsync(string[] args, CliContext context, Func<string, string?>? environment)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "project", "repo" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 0) { await context.Error.WriteLineAsync($"Usage: workspace list [--project <id>] {Where}"); return CliExit.Usage; }
        var (store, _) = Open(DirectoryOf(parsed, environment), environment);
        var all = store.Workspaces(parsed.Get("project"));
        foreach (var w in all) await context.Out.WriteLineAsync($"{w.Project}/{w.Id}  {w.OwnerName}  {w.Branch}");
        if (all.Count == 0) await context.Out.WriteLineAsync("There is no workspace.");
        context.Data["workspaces"] = all.Select(w => new Dictionary<string, object?> { ["project"] = w.Project, ["id"] = w.Id, ["owner"] = w.OwnerName, ["branch"] = w.Branch }).ToList();
        return CliExit.Ok;
    }
}
