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

    private BuildAnswer Run(string folder, params IEnumerable<string> arguments)
    {
        var (exit, output, error) = program.RunAsync([.. arguments], folder, CancellationToken.None).GetAwaiter().GetResult();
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

    public BuildAnswer Create(string template, string folder) => Run(Path.GetTempPath(), "project", "create", template, folder);
    public BuildAnswer Check(string root) => Run(root, "project", "show", "metadata");
    public BuildAnswer Compile(string root) => Run(root, "project", "compile", "--project", root);
    public BuildAnswer Lower(string root, string model) => Run(root, "project", "compile", model, "--project", root, "--content");
    public BuildAnswer Sample(string root, IReadOnlyList<string> models, int rows, int seed, int limit) =>
        Run(root, ["project", "sample", .. models, "--project", root, "--rows", $"{rows}", "--seed", $"{seed}", "--limit", $"{limit}"]);
    public BuildAnswer Lineage(string root, string? column) => Run(root, ["project", "show", "graph", "--columns", "--project", root, .. column is null ? Array.Empty<string>() : ["--column", column]]);
    public BuildAnswer Import(string root, string connection, IReadOnlyList<string> tables, string cache) =>
        Run(root, ["project", "import", connection, .. tables, "--from-cache", Path.GetFileName(cache), "--write", "--project", root]);
    public BuildAnswer PackageForRunner(string root, string folder, string package) => Run(root, "project", "publish", "--to", "runner", "--out", folder, "--package", package, "--project", root);
    public BuildAnswer ModelsForGateway(string root, string folder) => Run(root, "project", "publish", "--to", "gateway", "--out", folder, "--project", root);

    /// <summary>The engine for a harness: the stand-in at <paramref name="script"/>, or none (Build's own engine) when no script is given.</summary>
    public static IBuildEngine? Of(string? script) => script is null ? null : new ScriptBuildEngine(script);
}
