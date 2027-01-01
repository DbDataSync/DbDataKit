using System.Data.Common;
using System.Text.Json.Nodes;
using DbDataKit.Authoring.Server;
using Microsoft.Data.Sqlite;
using DbDataKit.SampleData;
using DbDataKit.Sync.Core.Config;

namespace DbDataWorkspace.Server;

/// <summary>
/// The sample source tables of a replication in a sync draft, made in this process with <see cref="ModelSamples"/> (DuckDB, reading only the draft's
/// <c>samples/</c>, into a file of a temporary folder) and then replicated by <see cref="WorkspaceSyncRun"/>, answered as the Sample tab reads them. Nothing in the draft changes. The tables and their types are <see cref="SyncSampleSources"/>'s (the draft's catalog cache).
/// The route is <see cref="WorkspaceManagement"/>'s; the run is here, because the library that maps the route is referenced by serving modules, which may not reach DuckDB.
/// Design: Shared/src/DbDataKit.SampleData/README.md#sync-projects
/// </summary>
public static class WorkspaceSyncSamples
{
    public static readonly SyncSampleRunner Runner = RunAsync;

    public static async Task<JsonObject> RunAsync(string root, string replication, int seed, int scale, int limit, CancellationToken cancellationToken = default)
    {
        var read = SyncSampleSources.Of(root, replication);
        var answer = new JsonObject
        {
            ["seed"] = seed,
            ["scale"] = scale,
            ["replication"] = replication,
            ["skipped"] = new JsonArray([.. read.Skipped.Select(s => (JsonNode?)s)]),
            ["targets"] = new JsonArray(),
            ["runError"] = null,
        };
        if (read.Problems.Count > 0)
        {
            answer["ok"] = false;
            answer["error"] = string.Join(" ", read.Problems);
            answer["tables"] = new JsonArray();
            return answer;
        }
        // every replication's source tables are declared, so a sample file of another replication's table is not refused; only this one's run
        var declared = new Dictionary<string, TableShape>(StringComparer.OrdinalIgnoreCase);
        var replications = Path.Combine(root, "config", "replications");
        foreach (var other in Directory.EnumerateDirectories(replications).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal))
            foreach (var source in (other == replication ? read : SyncSampleSources.Of(root, other)).Sources)
                declared.TryAdd(source.Name, Shape(source));
        var mine = read.Sources.Select(s => s.Name).ToList();
        var folder = Directory.CreateTempSubdirectory("ddw-sample-run-").FullName;
        try
        {
            var sourceFile = Path.Combine(folder, "sample_source.duckdb");
            var result = ModelSamples.Run(root, [.. declared.Values], seed, scale, limit, mine, sourceFile);
            answer["ok"] = result.Ok;
            answer["error"] = result.Error;
            var byName = read.Sources.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
            answer["tables"] = new JsonArray([.. result.Entities.Where(e => byName.ContainsKey(e.Table)).Select(e => (JsonNode?)new JsonObject
            {
                ["table"] = e.Table,
                ["connection"] = byName[e.Table].Connection,
                ["mappings"] = new JsonArray([.. byName[e.Table].Mappings.Select(m => (JsonNode?)m)]),
                ["file"] = e.File,
                ["count"] = e.Rows,
                ["columns"] = new JsonArray([.. e.Columns.Select(c => (JsonNode?)new JsonObject { ["name"] = c.Name, ["type"] = c.Type, ["nullable"] = c.Nullable })]),
                ["rows"] = new JsonArray([.. e.FirstRows.Select(r => (JsonNode?)new JsonArray([.. r.Select(v => (JsonNode?)(v is null ? null : JsonValue.Create(ModelSamples.Text(v))))]))]),
            })]);
            if (result.Ok && read.Sources.Count > 0)
                try { answer["targets"] = await WorkspaceSyncRun.RunAsync(root, replication, read.Sources, sourceFile, folder, limit, cancellationToken); }
                catch (Exception ex) when (ex is InvalidOperationException or ConfigValidationException or IOException or DbException or YamlDotNet.Core.YamlException)
                {
                    // recovery: the source tables' sample is already made; the answer says why the replication could not run on it
                    Console.Error.WriteLine($"The replication '{replication}' did not run on its sample rows: {ex}");
                    answer["runError"] = ex.Message;
                }
            return answer;
        }
        finally { Delete(folder); }
    }

    /// <summary>Removes the run's folder. A file another handle still holds is left for the machine's cleanup of its temporary folder, and said so.</summary>
    private static void Delete(string folder)
    {
        try
        {
            SqliteConnection.ClearAllPools();   // the run's state database would otherwise stay open in the pool
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);   // git writes read-only objects
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // recovery: the sample is already answered, and a leftover temporary folder must not replace it with an error
            Console.Error.WriteLine($"The folder of a sample run could not be removed ({folder}): {ex}");
        }
    }

    /// <summary>A source table as the sample run's table: each column in the DuckDB type that holds what the source engine's reader reads, the cache's key as the key.</summary>
    public static TableShape Shape(SyncSampleSource source) =>
        new(source.Name, [.. source.Columns.Select(c => new ColumnShape(c.Name, ModelSamples.DuckDbType(c.Canonical), c.Nullable))], [.. source.Columns.Where(c => c.Key).Select(c => c.Name)]);
}
