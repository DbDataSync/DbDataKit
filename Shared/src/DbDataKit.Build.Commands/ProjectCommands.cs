using DbDataBuild.Cli.Runner;

namespace DbDataBuild.Cli;

/// <summary>What one of Build's commands came to when a host ran it in process: its exit code (<see cref="CommandExit"/>) and its JSON document (<c>dbdatabuild.output/1</c>: <c>data</c>, <c>diagnostics</c>, <c>messages</c>, <c>errors</c>).</summary>
public sealed record CommandResult(int Exit, string Document);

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

    private static CommandResult Run(string command, Func<CommandSpec, TextWriter, TextWriter, int> body)
    {
        var spec = CommandSpecs.All.Single(s => s.Name == command);
        using var output = new StringWriter { NewLine = "\n" };
        var report = CommandReport.Create(json: true, spec.Name, output, TextWriter.Null);
        var exit = report.Finish(body(spec, report.Output, report.Error));
        return new(exit, output.ToString());
    }

    /// <summary><c>project create &lt;template&gt; &lt;folder&gt;</c>: writes the template's files into <paramref name="folder"/>, which must not hold a project.</summary>
    public static CommandResult Create(string template, string folder) =>
        Run("project create", (spec, o, e) => NewCommand.Run(spec, template, folder, o, e));

    /// <summary><c>project show metadata</c>: loads and validates the whole project and writes nothing; the findings are the document's diagnostics.</summary>
    public static CommandResult Check(string root) =>
        Run("project show metadata", (spec, o, e) => MetadataCommand.Run(spec, root, [], o, e));

    /// <summary><c>project compile</c>: validates the project, then writes what is compiled from it under <c>rendered/</c> of <paramref name="root"/>.</summary>
    public static CommandResult Compile(string root) =>
        Run("project compile", (spec, o, e) => CompileCommand.Run(spec, root, [], [], check: false, content: false, o, e));

    /// <summary><c>project compile &lt;model&gt; --content</c>: the text of each file compiled from one model, written nowhere.</summary>
    public static CommandResult Lower(string root, string model) =>
        Run("project compile", (spec, o, e) => CompileCommand.Run(spec, root, [model], [], check: false, content: true, o, e));

    /// <summary><c>project sample</c>: runs the models on generated rows in an in-memory DuckDB.</summary>
    public static CommandResult Sample(string root, IReadOnlyList<string> models, int rows, int seed, int limit) =>
        Run("project sample", (spec, o, e) => SampleCommand.Run(spec, root, [.. models], rows, seed, limit, scale: null, dataDir: null, showDeclared: false, o, e));

    /// <summary><c>project show graph --columns [--column model.column]</c>: the models, their edges and the lineage of each column.</summary>
    public static CommandResult Lineage(string root, string? column) =>
        Run("project show graph", (spec, o, e) => GraphCommand.Run(spec, root, [], columns: true, column, diagram: null, o, e));

    /// <summary><c>project import &lt;connection&gt; [tables] --from-cache &lt;cache&gt; --write</c>: writes the mapped models the catalog cache describes into <paramref name="root"/>.</summary>
    public static CommandResult Import(string root, string connection, IReadOnlyList<string> tables, string cache) =>
        Run("project import", (spec, o, e) => ImportCommand.Run(spec, root, connection, [.. tables], write: true, check: false, o, e, NoEnvironment, cache));

    /// <summary><c>project publish --to runner --out</c>: the committed files of the project as a definition package in <paramref name="folder"/>.</summary>
    public static CommandResult PackageForRunner(string root, string folder, string package) =>
        Run("project publish", (spec, o, e) => ProjectPublishCommand.Run(spec, root, new PublishOptions("runner", package, null, folder), o, e, NoEnvironment));

    /// <summary><c>project publish --to gateway --out</c>: the compiled semantic models and the data sources they name, in <paramref name="folder"/> with its <c>gateway.json</c>.</summary>
    public static CommandResult ModelsForGateway(string root, string folder) =>
        Run("project publish", (spec, o, e) => ProjectPublishCommand.Run(spec, root, new PublishOptions("gateway", null, null, folder), o, e, NoEnvironment));
}
