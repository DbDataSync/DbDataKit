using DbDataBuild.Cli;
using DbDataKit.Authoring.Server;

namespace DbDataWorkspace.Server;

/// <summary>
/// Build's engine in this process, for the <c>build</c> kind: each call runs Build's own command on the draft's folder (<see cref="ProjectCommands"/>). It is wired here, not in the Workspace's engine library, because Build's
/// engine opens databases and that library is reached by the serving modules; these calls read no variable of the environment, so no login is at hand and none of them opens a connection.
/// </summary>
public sealed class InProcessBuildEngine : IBuildEngine
{
    private static BuildAnswer Of(CommandOutcome result) => new(result.Exit, result.Document);

    public BuildAnswer Create(string template, string folder) => Of(ProjectCommands.Create(template, folder));
    public BuildAnswer Check(string root) => Of(ProjectCommands.Check(root));
    public BuildAnswer Compile(string root) => Of(ProjectCommands.Compile(root));
    public BuildAnswer Lower(string root, string model) => Of(ProjectCommands.Lower(root, model));
    public BuildAnswer Sample(string root, IReadOnlyList<string> models, int rows, int seed, int limit) => Of(ProjectCommands.Sample(root, models, rows, seed, limit));
    public BuildAnswer Lineage(string root, string? column) => Of(ProjectCommands.Lineage(root, column));
    public BuildAnswer Import(string root, string connection, IReadOnlyList<string> tables, string cache) => Of(ProjectCommands.Import(root, connection, tables, cache));
    public BuildAnswer PackageForRunner(string root, string folder, string package) => Of(ProjectCommands.PackageForRunner(root, folder, package));
    public BuildAnswer ModelsForGateway(string root, string folder) => Of(ProjectCommands.ModelsForGateway(root, folder));
    public BuildAnswer CreateModel(string root, string name, string kind, IReadOnlyList<string> connections) => Of(ProjectCommands.CreateModel(root, name, kind, connections));
    public BuildAnswer UpdateModels(string root, IReadOnlyList<string> paths, string? answers, bool acceptInferred, bool check) => Of(ProjectCommands.UpdateModels(root, paths, answers, acceptInferred, check));
    public BuildAnswer UpdateProject(string root, IReadOnlyList<string> selectors, string? answers, bool acceptInferred, bool check) => Of(ProjectCommands.UpdateProject(root, selectors, answers, acceptInferred, check));
    public BuildAnswer ListTests(string root, string? kind, IReadOnlyList<string> tags) => Of(ProjectCommands.ListTests(root, kind, tags));
    public BuildAnswer RunTests(string root, IReadOnlyList<string> names, IReadOnlyList<string> tags, string? kind, int limit, bool strict) => Of(ProjectCommands.RunTests(root, names, tags, kind, limit, strict));
    public BuildAnswer ShowLoads(string root) => Of(ProjectCommands.ShowLoads(root));
    public BuildAnswer ShowSemantic(string root, IReadOnlyList<string> names) => Of(ProjectCommands.ShowSemantic(root, names));
    public BuildAnswer ShowRefresh(string root, string? plan, string? connection, bool resolve) => Of(ProjectCommands.ShowRefresh(root, plan, connection, resolve));
    public BuildAnswer ShowPlan(string root, string? plan, string? connection) => Of(ProjectCommands.ShowPlan(root, plan, connection));
    public BuildAnswer NewView(string view, string root, string name, string? title) => Of(ProjectCommands.NewView(ViewKindOf(view), root, name, title));
    public BuildAnswer ValidateViews(string view, string root, IReadOnlyList<string> files) => Of(ProjectCommands.ValidateViews(ViewKindOf(view), root, files));
    public BuildAnswer Seed(string root, int seed, int? scale, string? file) => Of(ProjectCommands.Seed(root, seed, scale, file));

    private static DbDataKit.Views.ViewKind ViewKindOf(string view) => view switch
    {
        "dashboard" => DbDataKit.Views.ViewKind.Dashboard,
        "report" => DbDataKit.Views.ViewKind.Report,
        _ => throw new ArgumentException($"'{view}' is not a kind of view: dashboard or report.", nameof(view)),
    };
}
