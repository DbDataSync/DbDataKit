using DbDataKit.Build.Commands;
using DbDataKit.Build.Models;
using DbDataKit.Authoring.Server;
using DbDataKit.Config.Yaml;

namespace DbDataWorkspace.Server;

/// <summary>
/// Build's engine in this process, for the <c>build</c> kind: each call runs Build's own command on the draft's folder (<see cref="ProjectCommands"/>). It is wired here, not in the Workspace's engine library, because Build's
/// engine opens databases and that library is reached by the serving modules; these calls read no variable of the environment, so no login is at hand and none of them opens a connection.
/// </summary>
internal sealed class InProcessBuildEngine : IBuildEngine
{
    private static BuildAnswer Of(CommandOutcome result) => new(result.Exit, result.Document);

    /// <summary>
    /// Runs one of Build's commands on the project at <paramref name="root"/> with the replication mappings its models refer to resolved in the Sync projects of the workspace that holds it (<see cref="WorkspaceMappings"/>).
    /// A folder in no workspace runs as it is, and a call inside <see cref="InWorkspace"/> keeps that workspace's resolver.
    /// </summary>
    private static BuildAnswer In(string root, Func<CommandOutcome> run)
    {
        if (WorkspaceReplications.WorkspaceRootOf(root) is not { } workspace) return Of(run());
        using var scope = ReplicationReferences.Use(new WorkspaceMappings(workspace));
        return Of(run());
    }

    public BuildAnswer InWorkspace(string workspaceRoot, Func<BuildAnswer> call)
    {
        using var scope = ReplicationReferences.Use(new WorkspaceMappings(workspaceRoot));
        return call();
    }

    public BuildAnswer Create(string template, string folder, CancellationToken cancellationToken) => Of(ProjectCommands.Create(template, folder, cancellationToken));
    public BuildAnswer Check(string root, CancellationToken cancellationToken) => In(root, () => ProjectCommands.Check(root, cancellationToken));
    public BuildAnswer Compile(string root, CancellationToken cancellationToken) => In(root, () => ProjectCommands.Compile(root, cancellationToken));
    public BuildAnswer Lower(string root, string model, CancellationToken cancellationToken) => In(root, () => ProjectCommands.Lower(root, model, cancellationToken));
    public BuildAnswer Sample(string root, IReadOnlyList<string> models, int rows, int seed, int limit, CancellationToken cancellationToken) => In(root, () => ProjectCommands.Sample(root, models, rows, seed, limit, cancellationToken));
    public BuildAnswer Lineage(string root, string? column, CancellationToken cancellationToken) => In(root, () => ProjectCommands.Lineage(root, column, cancellationToken));
    public BuildAnswer Import(string root, string connection, IReadOnlyList<string> tables, string cache, CancellationToken cancellationToken) => In(root, () => ProjectCommands.Import(root, connection, tables, cache, cancellationToken));
    public BuildAnswer PackageForRunner(string root, string folder, string package, CancellationToken cancellationToken) => In(root, () => ProjectCommands.PackageForRunner(root, folder, package, cancellationToken));
    public BuildAnswer OperationsPackageForRunner(string root, string folder, string package, CancellationToken cancellationToken) => In(root, () => ProjectCommands.OperationsPackageForRunner(root, folder, package, cancellationToken));
    public BuildAnswer ModelsForGateway(string root, string folder, CancellationToken cancellationToken) => In(root, () => ProjectCommands.ModelsForGateway(root, folder, cancellationToken));
    public BuildAnswer CreateModel(string root, string name, string kind, IReadOnlyList<string> connections, CancellationToken cancellationToken) => In(root, () => ProjectCommands.CreateModel(root, name, kind, connections, cancellationToken));
    public BuildAnswer UpdateModels(string root, IReadOnlyList<string> paths, string? answers, bool acceptInferred, bool check, string? cache, CancellationToken cancellationToken) => In(root, () => ProjectCommands.UpdateModels(root, paths, answers, acceptInferred, check, cache, cancellationToken));
    public BuildAnswer UpdateProject(string root, IReadOnlyList<string> selectors, string? answers, bool acceptInferred, bool check, string? cache, CancellationToken cancellationToken) => In(root, () => ProjectCommands.UpdateProject(root, selectors, answers, acceptInferred, check, cache, cancellationToken));
    public BuildAnswer ListTests(string root, string? kind, IReadOnlyList<string> tags, CancellationToken cancellationToken) => In(root, () => ProjectCommands.ListTests(root, kind, tags, cancellationToken));
    public BuildAnswer RunTests(string root, IReadOnlyList<string> names, IReadOnlyList<string> tags, string? kind, int? limit, bool strict, CancellationToken cancellationToken) => In(root, () => ProjectCommands.RunTests(root, names, tags, kind, limit, strict, cancellationToken));
    public BuildSupportMatrix SupportMatrix(string root)
    {
        var (matrix, others) = ProjectCommands.SupportFor(root);
        return new(matrix.Version, matrix.Targets, [.. matrix.Constructs.Select(r => new BuildSupportRow(r.Construct, [.. r.Cells.Select(c => new BuildSupportCell(c.Status, c.Note))]))],
            [.. others.Select(o => new BuildSupportConnection(o.Name, o.Engine))]);
    }

    public IReadOnlyList<BuildColumnType> ColumnTypes(string root, string connection, IReadOnlyList<BuildColumn> columns) =>
        [.. ProjectCommands.ColumnTypes(root, connection, [.. columns.Select(c => (c.Name, c.Type, c.Nullable))]).Select(c => new BuildColumnType(c.Name, c.Type.LogicalType, c.Nullable, c.Type.Reason))];

    public BuildAnswer ShowLoads(string root, CancellationToken cancellationToken) => In(root, () => ProjectCommands.ShowLoads(root, cancellationToken));
    public BuildAnswer ShowSemantic(string root, IReadOnlyList<string> names, CancellationToken cancellationToken) => In(root, () => ProjectCommands.ShowSemantic(root, names, cancellationToken));
    public BuildAnswer ShowRefresh(string root, string? plan, string? connection, bool resolve, CancellationToken cancellationToken) => In(root, () => ProjectCommands.ShowRefresh(root, plan, connection, resolve, cancellationToken));
    public BuildAnswer ShowPlan(string root, string? plan, string? connection, CancellationToken cancellationToken) => In(root, () => ProjectCommands.ShowPlan(root, plan, connection, cancellationToken));
    public BuildAnswer NewView(string view, string root, string name, string? title, CancellationToken cancellationToken) => In(root, () => ProjectCommands.NewView(ViewKindOf(view), root, name, title, cancellationToken));
    public BuildAnswer ValidateViews(string view, string root, IReadOnlyList<string> files, CancellationToken cancellationToken) => In(root, () => ProjectCommands.ValidateViews(ViewKindOf(view), root, files, cancellationToken));
    public BuildAnswer Seed(string root, string scratch, int seed, int? scale, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(scratch);
        return In(root, () => ProjectCommands.Seed(root, seed, scale, Path.Combine(scratch, IBuildEngine.SampleDataFile), cancellationToken));
    }

    /// <summary>The line of <c>server.yaml</c> that sets how long one call of Build's engine may run: a whole number of seconds from 5 to 3600.</summary>
    public const string TimeLimitKey = "build_time_limit_seconds";

    /// <summary>
    /// How long one call of Build's engine may run (<see cref="TimeLimitKey"/> in <paramref name="path"/>); <see cref="BuildProjectKind.DefaultTimeLimit"/> when the file or the line is absent. A value that is not a whole number
    /// of seconds from 5 to 3600 fails naming the file and the line, so the start stops on it.
    /// </summary>
    public static TimeSpan ReadTimeLimit(string path)
    {
        if (!File.Exists(path)) return BuildProjectKind.DefaultTimeLimit;
        var diagnostics = new List<ConfigDiagnostic>();
        var root = StrictYamlReader.Read(File.ReadAllText(path), path, diagnostics) as YamlMapping;
        if (diagnostics.FirstOrDefault(d => d.Severity == ConfigSeverity.Error) is { } error)
            throw new InvalidOperationException($"{path}: the file is not valid YAML ({error.Message}, line {error.Line}).");
        if (root?.Entries.FirstOrDefault(e => e.Key.Value == TimeLimitKey) is not { } entry) return BuildProjectKind.DefaultTimeLimit;
        if (entry.Value is YamlScalar { Quoted: false } scalar && int.TryParse(scalar.Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds is >= 5 and <= 3600)
            return TimeSpan.FromSeconds(seconds);
        throw new InvalidOperationException($"{path}: `{TimeLimitKey}` (line {entry.Key.Line}) is a whole number of seconds from 5 to 3600, like `{TimeLimitKey}: 120`.");
    }

    private static DbDataKit.Views.ViewKind ViewKindOf(string view) =>
        DbDataKit.Views.PageKinds.Parse(view) ?? throw new ArgumentException($"'{view}' is not a kind of page: {string.Join(" or ", DbDataKit.Views.PageKinds.All)}.", nameof(view));
}
