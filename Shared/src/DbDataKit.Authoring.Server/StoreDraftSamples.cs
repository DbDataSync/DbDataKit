using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Authoring;

namespace DbDataKit.Authoring.Server;

/// <summary>The program of the Store product the Workspace runs as a child process (<see cref="ChildProgram"/>): <c>dbdatastore</c>, which prints one JSON document with <c>--format json</c>.</summary>
public sealed class StoreTool(string? executable = null, TimeSpan? timeout = null) : ChildProgram("dbdatastore", executable, timeout, Missing, ["--format", "json"])
{
    public const string Missing = "This server cannot make the sample rows of a Store project: the program dbdatastore is not beside it or on its PATH. Install Store (the suite package has it) and restart the Workspace server.";
}

/// <summary>
/// The sample rows of a store draft, per entity: <c>dbdatastore project sample</c> on a copy of the draft, in a child process with a cleared environment and a time limit, so the DuckDB engine that runs the draft's sample
/// queries runs in the Store's program and not in this server. The draft is untouched. The program's <c>data</c> is passed through (<c>seed</c>, <c>scale</c>, <c>entities</c>: each entity's table, the file that made its rows,
/// its columns with their types, its row count and first rows as text).
/// Design: Shared/src/DbDataKit.SampleData/README.md#store-models
/// </summary>
public sealed partial class StoreProjectKind
{
    public async Task<DraftToolResult> SampleAsync(string root, int seed, int scale, int limit, CancellationToken cancellationToken)
    {
        if (tool.Find() is null) throw new ProjectKindUnavailableException(StoreTool.Missing);
        var copy = Path.Combine(Path.GetTempPath(), "ddw-store-" + Guid.NewGuid().ToString("N"));
        try
        {
            BuildProjectKind.CopyDraft(root, copy);
            List<string> arguments = ["project", "sample", "--seed", Number(seed), "--scale", Number(scale), "--limit", Number(limit)];
            var result = await tool.RunAsync(arguments, copy, cancellationToken);
            var output = result.Output.Replace(copy, ".", StringComparison.Ordinal);   // the copy's own path is no business of a screen
            JsonNode? document = null;
            try { document = JsonNode.Parse(output); }
            catch (JsonException) { /* the program did not print a document: its error output is the finding */ }
            if (document is JsonObject { } found && found["data"] is JsonObject data)
            {
                var errors = (found["errors"] as JsonArray)?.Select(e => (string?)e).Where(e => e is { Length: > 0 }).ToList() ?? [];
                return result.Exit == 0
                    ? new(true, [], data.DeepClone())
                    : new(false, [Failed(result.Exit, errors.Count > 0 ? string.Join("\n", errors) : result.Error)], data.DeepClone());
            }
            return new(false, [Failed(result.Exit, (result.Error.Length > 0 ? result.Error : result.Output).Replace(copy, ".", StringComparison.Ordinal))], null);
        }
        finally
        {
            try { if (Directory.Exists(copy)) Directory.Delete(copy, true); } catch (IOException) { }
        }
    }

    private static string Number(int value) => value.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static ProjectDiagnostic Failed(int exit, string error) =>
        new("error", "DBD-WS-STORE-SAMPLE", exit == 1 ? error.Trim() : $"dbdatastore stopped with exit code {exit}: {error.Trim()}");
}
