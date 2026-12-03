using System.Text.Json.Nodes;
using DbDataKit.Authoring.Server;
using DbDataKit.SampleData;

namespace DbDataWorkspace.Server;

/// <summary>
/// The sample rows of a store draft, made in this process with <see cref="ModelSamples"/> (DuckDB in memory, reading only the draft's <c>models/</c> and <c>samples/</c>, writing nothing) and answered as the Sample tab reads them.
/// The route is <see cref="WorkspaceManagement"/>'s; the run is here, because the library that maps the route is referenced by serving modules, which may not reach DuckDB.
/// Design: Shared/src/DbDataKit.SampleData/README.md#store-models
/// </summary>
public static class WorkspaceStoreSamples
{
    public static readonly StoreSampleRunner Runner = Run;

    public static JsonObject Run(string root, int seed, int scale, int limit)
    {
        var result = ModelSamples.Run(root, seed, scale, limit);
        return new JsonObject
        {
            ["ok"] = result.Ok,
            ["error"] = result.Error,
            ["seed"] = seed,
            ["scale"] = scale,
            ["entities"] = new JsonArray([.. result.Entities.Select(e => (JsonNode?)new JsonObject
            {
                ["table"] = e.Table,
                ["file"] = e.File,
                ["count"] = e.Rows,
                ["columns"] = new JsonArray([.. e.Columns.Select(c => (JsonNode?)new JsonObject { ["name"] = c.Name, ["type"] = c.Type, ["nullable"] = c.Nullable })]),
                ["rows"] = new JsonArray([.. e.FirstRows.Select(r => (JsonNode?)new JsonArray([.. r.Select(v => (JsonNode?)(v is null ? null : JsonValue.Create(ModelSamples.Text(v))))]))]),
            })]),
        };
    }
}
