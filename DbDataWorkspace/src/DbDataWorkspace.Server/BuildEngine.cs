using DbDataBuild.Cli;
using DbDataKit.Authoring.Server;

namespace DbDataWorkspace.Server;

/// <summary>
/// Build's engine in this process, for the <c>build</c> kind: each call runs Build's own command on the draft's folder (<see cref="ProjectCommands"/>). It is wired here, not in the Workspace's engine library, because Build's
/// engine opens databases and that library is reached by the serving modules; these calls read no variable of the environment, so no login is at hand and none of them opens a connection.
/// </summary>
internal sealed class InProcessBuildEngine : IBuildEngine
{
    private static BuildAnswer Of(CommandResult result) => new(result.Exit, result.Document);

    public BuildAnswer Create(string template, string folder) => Of(ProjectCommands.Create(template, folder));
    public BuildAnswer Check(string root) => Of(ProjectCommands.Check(root));
    public BuildAnswer Compile(string root) => Of(ProjectCommands.Compile(root));
    public BuildAnswer Lower(string root, string model) => Of(ProjectCommands.Lower(root, model));
    public BuildAnswer Sample(string root, IReadOnlyList<string> models, int rows, int seed, int limit) => Of(ProjectCommands.Sample(root, models, rows, seed, limit));
    public BuildAnswer Lineage(string root, string? column) => Of(ProjectCommands.Lineage(root, column));
    public BuildAnswer Import(string root, string connection, IReadOnlyList<string> tables, string cache) => Of(ProjectCommands.Import(root, connection, tables, cache));
    public BuildAnswer PackageForRunner(string root, string folder, string package) => Of(ProjectCommands.PackageForRunner(root, folder, package));
    public BuildAnswer ModelsForGateway(string root, string folder) => Of(ProjectCommands.ModelsForGateway(root, folder));
}
