using System.Text.Json.Nodes;
using DbDataKit.Authoring.Server;
using DbDataKit.SampleData;

namespace DbDataWorkspace.Server;

/// <summary>
/// The sample source tables of a replication in a sync draft, made in this process with <see cref="ModelSamples"/> (DuckDB in memory, reading only the draft's
/// <c>samples/</c>, writing nothing) and answered as the Sample tab reads them. The tables and their types are <see cref="SyncSampleSources"/>'s (the draft's catalog cache).
/// The route is <see cref="WorkspaceManagement"/>'s; the run is here, because the library that maps the route is referenced by serving modules, which may not reach DuckDB.
/// Design: Shared/src/DbDataKit.SampleData/README.md#sync-projects
/// </summary>
public static class WorkspaceSyncSamples
{
    public static readonly SyncSampleRunner Runner = Run;

    public static JsonObject Run(string root, string replication, int seed, int scale, int limit)
    {
        var read = SyncSampleSources.Of(root, replication);
        var answer = new JsonObject
        {
            ["seed"] = seed,
            ["scale"] = scale,
            ["replication"] = replication,
            ["skipped"] = new JsonArray([.. read.Skipped.Select(s => (JsonNode?)s)]),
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
        var result = ModelSamples.Run(root, [.. declared.Values], seed, scale, limit, mine);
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
        return answer;
    }

    /// <summary>A source table as the sample run's table: each column in the DuckDB type that holds what the source engine's reader reads, the cache's key as the key.</summary>
    public static TableShape Shape(SyncSampleSource source) =>
        new(source.Name, [.. source.Columns.Select(c => new ColumnShape(c.Name, ModelSamples.DuckDbType(c.Canonical), c.Nullable))], [.. source.Columns.Where(c => c.Key).Select(c => c.Name)]);
}
