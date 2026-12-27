using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Authoring.Server;

namespace DbDataWorkspace.Tests;

/// <summary>
/// A stand-in for Build's engine that answers each call with what a stand-in script (<c>FakeBuild</c>) prints for the command line's arguments of the same command, so the tests of the Workspace's mechanics (what is
/// refused, what is copied, what is passed back) keep their stand-in. What the script says on its error output becomes the document's <c>errors</c>, as Build's own commands report it in process.
/// </summary>
public sealed class ScriptBuildEngine(string script) : IBuildEngine
{
    /// <summary>What a missing stand-in says: the words of a host without Build's engine, which the tests of that case read.</summary>
    public const string Missing = BuildProjectKind.Missing;

    private readonly ChildProgram program = new("dbdatabuild", script, null, Missing, ["--format", "json"]);

    private BuildAnswer Run(CancellationToken cancellationToken, string folder, params IEnumerable<string> arguments)
    {
        var (exit, output, error) = program.RunAsync([.. arguments], folder, cancellationToken).GetAwaiter().GetResult();
        JsonObject document;
        try { document = JsonNode.Parse(output) as JsonObject ?? []; }
        catch (JsonException) { document = new JsonObject { ["messages"] = new JsonArray(output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => (JsonNode?)l).ToArray()) }; }
        var said = error.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (said.Length > 0)
        {
            var errors = document["errors"] as JsonArray ?? [];
            foreach (var line in said) errors.Add(line);
            document["errors"] = errors;
        }
        return new(exit, document.ToJsonString());
    }

    public BuildAnswer Create(string template, string folder, CancellationToken cancellationToken) => Run(cancellationToken, Path.GetTempPath(), "project", "create", template, folder);
    public BuildAnswer Check(string root, CancellationToken cancellationToken) => Run(cancellationToken, root, "project", "show", "metadata");
    public BuildAnswer Compile(string root, CancellationToken cancellationToken) => Run(cancellationToken, root, "project", "compile", "--project", root);
    public BuildAnswer Lower(string root, string model, CancellationToken cancellationToken) => Run(cancellationToken, root, "project", "compile", model, "--project", root, "--content");
    public BuildAnswer Sample(string root, IReadOnlyList<string> models, int rows, int seed, int limit, CancellationToken cancellationToken) =>
        Run(cancellationToken, root, ["project", "sample", .. models, "--project", root, "--rows", $"{rows}", "--seed", $"{seed}", "--limit", $"{limit}"]);
    public BuildAnswer Lineage(string root, string? column, CancellationToken cancellationToken) => Run(cancellationToken, root, ["project", "show", "graph", "--columns", "--project", root, .. column is null ? Array.Empty<string>() : ["--column", column]]);
    public BuildAnswer Import(string root, string connection, IReadOnlyList<string> tables, string cache, CancellationToken cancellationToken) =>
        Run(cancellationToken, root, ["project", "import", connection, .. tables, "--from-cache", Path.GetFileName(cache), "--write", "--project", root]);
    public BuildAnswer PackageForRunner(string root, string folder, string package, CancellationToken cancellationToken) => Run(cancellationToken, root, "project", "publish", "--to", "runner", "--out", folder, "--package", package, "--project", root);
    public BuildAnswer OperationsPackageForRunner(string root, string folder, string package, CancellationToken cancellationToken) => Run(cancellationToken, root, "project", "publish", "--to", "runner", "--operations", "--out", folder, "--package", package + "-ops", "--project", root);
    public BuildAnswer ModelsForGateway(string root, string folder, CancellationToken cancellationToken) => Run(cancellationToken, root, "project", "publish", "--to", "gateway", "--out", folder, "--project", root);

    public BuildAnswer CreateModel(string root, string name, string kind, IReadOnlyList<string> connections, CancellationToken cancellationToken) =>
        Run(cancellationToken, root, ["project", "model", "create", name, "--kind", kind, .. connections.SelectMany(c => new[] { "--connection", c }), "--project", root]);
    // the command line reads mapped models only from a connection, so a catalog cache is Build's engine's alone (InProcessBuildEngine)
    public BuildAnswer UpdateModels(string root, IReadOnlyList<string> paths, string? answers, bool acceptInferred, bool check, string? cache, CancellationToken cancellationToken) => cache is not null ? throw new NotSupportedException() :
        Run(cancellationToken, root, ["project", "model", "update", .. paths, "--offline", check ? "--check" : "--write", .. Updating(answers, acceptInferred), "--project", root]);
    public BuildAnswer UpdateProject(string root, IReadOnlyList<string> selectors, string? answers, bool acceptInferred, bool check, string? cache, CancellationToken cancellationToken) => cache is not null ? throw new NotSupportedException() :
        Run(cancellationToken, root, ["project", "update", .. selectors, "--offline", .. check ? new[] { "--check" } : [], .. Updating(answers, acceptInferred), "--project", root]);
    public BuildAnswer ListTests(string root, string? kind, IReadOnlyList<string> tags, CancellationToken cancellationToken) =>
        Run(cancellationToken, root, ["project", "tests", "list", .. Kind(kind), .. tags.SelectMany(t => new[] { "--tag", t }), "--project", root]);
    public BuildAnswer RunTests(string root, IReadOnlyList<string> names, IReadOnlyList<string> tags, string? kind, int? limit, bool strict, CancellationToken cancellationToken) =>
        Run(cancellationToken, root, ["project", "tests", "run", .. names, .. Kind(kind), .. tags.SelectMany(t => new[] { "--tag", t }), "--limit", $"{limit}", .. strict ? new[] { "--strict" } : [], "--project", root]);
    public BuildSupportMatrix SupportMatrix(string root) => new("0", [], [], []);
    public IReadOnlyList<BuildColumnType> ColumnTypes(string root, string connection, IReadOnlyList<BuildColumn> columns) => [];
    public BuildAnswer ShowLoads(string root, CancellationToken cancellationToken) => Run(cancellationToken, root, "project", "show", "loads", "--project", root);
    public BuildAnswer ShowSemantic(string root, IReadOnlyList<string> names, CancellationToken cancellationToken) => Run(cancellationToken, root, ["project", "show", "semantic", .. names, "--project", root]);
    public BuildAnswer ShowRefresh(string root, string? plan, string? connection, bool resolve, CancellationToken cancellationToken) =>
        Run(cancellationToken, root, ["project", "show", "refresh", .. plan is null ? Array.Empty<string>() : [plan], .. connection is null ? Array.Empty<string>() : ["--connection", connection], .. resolve ? new[] { "--resolve" } : [], "--project", root]);
    public BuildAnswer ShowPlan(string root, string? plan, string? connection, CancellationToken cancellationToken) =>
        Run(cancellationToken, root, ["project", "show", "plan", .. plan is null ? Array.Empty<string>() : [plan], .. connection is null ? Array.Empty<string>() : ["--connection", connection], "--project", root]);
    public BuildAnswer NewView(string view, string root, string name, string? title, CancellationToken cancellationToken) =>
        Run(cancellationToken, root, [view, "new", name, .. title is null ? Array.Empty<string>() : ["--title", title], "--project", root]);
    public BuildAnswer ValidateViews(string view, string root, IReadOnlyList<string> files, CancellationToken cancellationToken) => Run(cancellationToken, root, [view, "validate", .. files, "--project", root]);
    public BuildAnswer Seed(string root, string scratch, int seed, int? scale, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(scratch);
        return Run(cancellationToken, root, ["project", "sample-data", "--seed", $"{seed}", .. scale is null ? Array.Empty<string>() : ["--scale", $"{scale}"], "--out", Path.Combine(scratch, IBuildEngine.SampleDataFile), "--project", root]);
    }

    private static string[] Kind(string? kind) => kind is null ? [] : ["--kind", kind];
    private static string[] Updating(string? answers, bool acceptInferred) => [.. answers is null ? Array.Empty<string>() : ["--answers", answers], .. acceptInferred ? new[] { "--accept-inferred" } : []];

    /// <summary>The engine for a harness: the stand-in at <paramref name="script"/>, or none (Build's own engine) when no script is given.</summary>
    public static IBuildEngine? Of(string? script) => script is null ? null : new ScriptBuildEngine(script);
}
