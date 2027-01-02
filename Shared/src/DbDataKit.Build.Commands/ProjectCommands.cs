using DbDataKit.Build.Commands.Runner;
using DbDataKit.Build.Models;
using DbDataKit.Build.State;
using DbDataKit.Catalog;

namespace DbDataKit.Build.Commands;

/// <summary>What one of Build's commands came to when a host ran it in process: its exit code (<see cref="CommandExit"/>) and its JSON document (<c>dbdatabuild.output/1</c>: <c>data</c>, <c>diagnostics</c>, <c>messages</c>, <c>errors</c>).</summary>
public sealed record CommandOutcome(int Exit, string Document);

/// <summary>
/// Build's offline commands on a project folder, for a host that runs them in its own process (the Workspace checks, compiles, samples and packages a draft this way). Each runs the command the
/// command line runs, with the same JSON document, and reads no variable of the host's environment: a connection's login is never at hand, so nothing here reaches a database.
/// The folder is the caller's; a command that writes (create, compile, import, package) writes only into the folders it is given.
/// </summary>
public static class ProjectCommands
{
    // An exception a command throws is not caught here: the host records it as its own failure, with the exception (the command line's guard prints only its type).

    /// <summary>No variable of the host reaches a command: a project's connections resolve no login, and a state reference no secret.</summary>
    private static readonly Func<string, string?> NoEnvironment = _ => null;

    /// <summary>
    /// Runs one command into its document. <paramref name="stop"/> is checked before the command starts and at each of its steps (<see cref="CommandReport.Stop"/>): once it is cancelled the command ends at its next step
    /// with <see cref="OperationCanceledException"/>, and the host says the call took too long. A step that runs long without reporting anything is not cut short; the host stops waiting for it.
    /// </summary>
    private static CommandOutcome Run(CancellationToken stop, string command, Func<CommandSpec, TextWriter, TextWriter, int> body)
    {
        stop.ThrowIfCancellationRequested();
        var spec = CommandSpecs.All.Single(s => s.Name == command);
        using var output = new StringWriter { NewLine = "\n" };
        var report = CommandReport.Create(json: true, spec.Name, output, TextWriter.Null, stop);
        var exit = report.Finish(body(spec, report.Output, report.Error));
        return new(exit, output.ToString());
    }

    /// <summary><c>project create &lt;template&gt; &lt;folder&gt;</c>: writes the template's files into <paramref name="folder"/>, which must not hold a project.</summary>
    public static CommandOutcome Create(string template, string folder, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project create", (spec, o, e) => NewCommand.Run(spec, template, folder, o, e));

    /// <summary><c>project show metadata</c>: loads and validates the whole project and writes nothing; the findings are the document's diagnostics.</summary>
    public static CommandOutcome Check(string root, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project show metadata", (spec, o, e) => MetadataCommand.Run(spec, root, [], o, e));

    /// <summary><c>project compile</c>: validates the project, then writes what is compiled from it under <c>rendered/</c> of <paramref name="root"/>.</summary>
    public static CommandOutcome Compile(string root, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project compile", (spec, o, e) => CompileCommand.Run(spec, root, [], [], check: false, content: false, o, e));

    /// <summary><c>project compile &lt;model&gt; --content</c>: the text of each file compiled from one model, written nowhere.</summary>
    public static CommandOutcome Lower(string root, string model, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project compile", (spec, o, e) => CompileCommand.Run(spec, root, [model], [], check: false, content: true, o, e));

    /// <summary><c>project sample</c>: runs the models on generated rows in an in-memory DuckDB.</summary>
    public static CommandOutcome Sample(string root, IReadOnlyList<string> models, int rows, int seed, int limit, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project sample", (spec, o, e) => SampleCommand.Run(spec, root, [.. models], rows, seed, limit, scale: null, dataDir: null, showDeclared: false, o, e));

    /// <summary>The logical type of each column a connection's query returns, as <c>project import</c> writes it in a definition (<see cref="ImportedTypes"/>, in the connection's engine and dialect): null for a type with none,
    /// with the reason. Throws <see cref="ArgumentException"/> for a connection the project does not have.</summary>
    public static IReadOnlyList<(string Name, ImportedType Type, bool Nullable)> ColumnTypes(string root, string connection, IReadOnlyList<(string Name, string Type, bool Nullable)> columns)
    {
        var config = ProjectConfigLoader.LoadFromProject(root, []);
        if (!config.Connections.TryGetValue(connection, out var configured)) throw new ArgumentException($"The project has no connection '{connection}'.", nameof(connection));
        var engine = configured.Kind.Driver;
        var dialect = config.DialectOf(connection);
        return [.. columns.Select(c => (c.Name, ImportedTypes.From(engine, CachedImportCatalog.Shape(engine, new CacheColumn(c.Name, c.Type, c.Nullable, Key: false)), dialect), c.Nullable))];
    }

    /// <summary>
    /// The logical type of each column of a table on an <paramref name="engine"/> (<c>sqlserver</c>, <c>postgres</c>), its types as that engine writes them: the types a model declares for the table, as
    /// <c>project import</c> writes them (<see cref="ImportedTypes"/>). A type with no logical type answers null, with the reason. No project is read: the table is described by what writes it (a replication mapping).
    /// </summary>
    public static IReadOnlyList<(string Name, ImportedType Type, bool Nullable)> LogicalTypes(string engine, IReadOnlyList<(string Name, string Type, bool Nullable)> columns) =>
        [.. columns.Select(c => (c.Name, ImportedTypes.From(engine, CachedImportCatalog.Shape(engine, new CacheColumn(c.Name, c.Type, c.Nullable, Key: false))), c.Nullable))];

    /// <summary>The support matrix (<see cref="ReferencePages.MatrixFor"/>) for the engines of the project's connections, and the connections whose engine Build builds nothing for.</summary>
    public static (SupportRows Matrix, IReadOnlyList<(string Name, string Engine)> Others) SupportFor(string root)
    {
        var connections = ProjectConfigLoader.LoadFromProject(root, []).Connections.Values.OrderBy(c => c.Name, StringComparer.Ordinal).ToList();
        return (ReferencePages.MatrixFor([.. connections.Where(c => c.Kind.IsBuildTarget).Select(c => c.Kind.Driver)]),
            [.. connections.Where(c => !c.Kind.IsBuildTarget).Select(c => (c.Name, c.Kind.Driver))]);
    }

    /// <summary><c>project show graph --columns [--column model.column]</c>: the models, their edges and the lineage of each column.</summary>
    public static CommandOutcome Lineage(string root, string? column, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project show graph", (spec, o, e) => GraphCommand.Run(spec, root, [], columns: true, column, diagram: null, o, e));

    /// <summary><c>project import &lt;connection&gt; [tables] --from-cache &lt;cache&gt; --write</c>: writes the mapped models the catalog cache describes into <paramref name="root"/>.</summary>
    public static CommandOutcome Import(string root, string connection, IReadOnlyList<string> tables, string cache, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project import", (spec, o, e) => ImportCommand.Run(spec, root, connection, [.. tables], write: true, check: false, o, e, NoEnvironment, cache));

    /// <summary><c>project publish --to runner --out</c>: the committed files of the project as a definition package in <paramref name="folder"/>.</summary>
    public static CommandOutcome PackageForRunner(string root, string folder, string package, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project publish", (spec, o, e) => ProjectPublishCommand.Run(spec, root, new PublishOptions("runner", package, null, folder), o, e, NoEnvironment));

    /// <summary>
    /// <c>project publish --to runner --operations --out</c>: the package of the project's person-driven writes (apply a plan, acknowledge, sample data, seeds, init, publish, key map repair), named after the refresh package
    /// <paramref name="package"/> (<see cref="Runner.BuildOperations.PackageOf"/>), in <paramref name="folder"/>.
    /// </summary>
    public static CommandOutcome OperationsPackageForRunner(string root, string folder, string package, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project publish", (spec, o, e) => ProjectPublishCommand.Run(spec, root, new PublishOptions("runner", Runner.BuildOperations.PackageOf(package), null, folder, Operations: true), o, e, NoEnvironment));

    /// <summary><c>project publish --to gateway --out</c>: the compiled semantic models and the data sources they name, in <paramref name="folder"/> with its <c>gateway.json</c>.</summary>
    public static CommandOutcome ModelsForGateway(string root, string folder, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project publish", (spec, o, e) => ProjectPublishCommand.Run(spec, root, new PublishOptions("gateway", null, null, folder), o, e, NoEnvironment));

    /// <summary><c>project model create &lt;name&gt; --kind --connection</c>: a new model (<c>schema.object</c>) of <paramref name="kind"/>, its query and its definition, built on <paramref name="connections"/> (none: the project's default ones).</summary>
    public static CommandOutcome CreateModel(string root, string name, string kind, IReadOnlyList<string> connections, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project model create", (spec, o, e) => ModelCreateCommand.Run(spec, root, name, kind, [.. connections], o, e));

    /// <summary><c>project model update [paths] --write|--check</c>: the definitions of the models brought in line with their queries, read from no connection. Nothing is asked: an open question needs
    /// <paramref name="answers"/> (an answers file) or <paramref name="acceptInferred"/>, or the command stops on it. With <paramref name="check"/> nothing is written and a difference is a finding. With <paramref name="cache"/>
    /// (a catalog cache, the way <see cref="Import"/> reads it) the mapped models in scope are compared with the tables it describes and written when they differ; without it they are left alone. No connection is opened either way.</summary>
    public static CommandOutcome UpdateModels(string root, IReadOnlyList<string> paths, string? answers, bool acceptInferred, bool check, string? cache = null, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project model update", (spec, o, e) => ModelUpdateCommand.Run(spec, root, [.. paths], answers is null ? null : new FileInfo(answers), write: !check, check, acceptInferred, offline: true, o, e,
            TextReader.Null, interactive: false, NoEnvironment, fromCache: cache));

    /// <summary><c>project update [selectors] [--check]</c>: the definitions of the selected models updated from their queries, and with <paramref name="cache"/> the mapped models compared with the tables the catalog cache
    /// describes. No connection is opened, so no dialect is asked.</summary>
    public static CommandOutcome UpdateProject(string root, IReadOnlyList<string> selectors, string? answers, bool acceptInferred, bool check, string? cache = null, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project update", (spec, o, e) => ProjectUpdateCommand.Run(spec, root, [.. selectors], offline: true, check, answers is null ? null : new FileInfo(answers), acceptInferred, o, e, NoEnvironment, fromCache: cache));

    /// <summary><c>project tests list [--kind] [--tag]</c>: the project's tests, their kind, tags and files.</summary>
    public static CommandOutcome ListTests(string root, string? kind, IReadOnlyList<string> tags, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project tests list", (spec, o, e) => TestListCommand.Run(spec, root, kind, [.. tags], o, e));

    /// <summary><c>project tests run [tests] [--tag] [--kind] --limit [--strict]</c>: runs the metadata and model tests offline; a failing test is a finding, with up to <paramref name="limit"/> violating rows each (null: the command's default).</summary>
    public static CommandOutcome RunTests(string root, IReadOnlyList<string> names, IReadOnlyList<string> tags, string? kind, int? limit, bool strict, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project tests run", (spec, o, e) => TestCommand.Run(spec, root, [.. names], [.. tags], kind, limit ?? TestCommand.DefaultLimit, strict, o, e));

    /// <summary><c>project show loads</c>: how each model is loaded into each connection it is built on.</summary>
    public static CommandOutcome ShowLoads(string root, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project show loads", (spec, o, e) => RenderCommand.Loads(spec, root, o, e));

    /// <summary><c>project show semantic [models]</c>: the semantic models as they compile, with the connections they read.</summary>
    public static CommandOutcome ShowSemantic(string root, IReadOnlyList<string> names, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project show semantic", (spec, o, e) => SemanticShowCommand.Run(spec, root, [.. names], o, e));

    /// <summary><c>project show refresh [plan] [--connection] [--resolve]</c>: the refresh plans, or one plan; <paramref name="resolve"/> evaluates its <c>expression</c> resolvers now (a resolver that reads a database is not run).</summary>
    public static CommandOutcome ShowRefresh(string root, string? plan, string? connection, bool resolve, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project show refresh", (spec, o, e) => RefreshViews.Show(spec, root, plan, connection, o, e, resolve));

    /// <summary><c>project show plan [plan] [--connection]</c>: the plan files of the project, or one plan's steps.</summary>
    public static CommandOutcome ShowPlan(string root, string? plan, string? connection, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project show plan", (spec, o, e) => ReviewCommand.Run(spec, root, plan, connection, o, e));

    /// <summary><c>dashboard new</c> or <c>report new &lt;name&gt; [--title]</c>: a starting document in <c>dashboards/</c> or <c>reports/</c>.</summary>
    public static CommandOutcome NewView(DbDataKit.Views.ViewKind kind, string root, string name, string? title, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, ViewVerb(kind, "new"), (spec, o, e) => ViewNewCommand.Run(spec, kind, root, name, title, o, e));

    /// <summary><c>dashboard validate</c> or <c>report validate [files]</c>: the documents checked against the project's catalog.</summary>
    public static CommandOutcome ValidateViews(DbDataKit.Views.ViewKind kind, string root, IReadOnlyList<string> files, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, ViewVerb(kind, "validate"), (spec, o, e) => ViewValidateCommand.Run(spec, kind, root, [.. files], o, e));

    /// <summary><c>project sample-data --seed [--scale] [--out]</c>: the project's sample queries run into a DuckDB file (<paramref name="file"/>, default <c>.dbdatabuild/sample-data.duckdb</c> under the root); no connection is opened.</summary>
    public static CommandOutcome Seed(string root, int seed, int? scale, string? file, CancellationToken cancellationToken = default) =>
        Run(cancellationToken, "project sample-data", (spec, o, e) => SampleDataCommand.Run(spec, root, seed, scale, file, o, e));

    private static string ViewVerb(DbDataKit.Views.ViewKind kind, string verb) => (kind == DbDataKit.Views.ViewKind.Report ? "report " : "dashboard ") + verb;
}
