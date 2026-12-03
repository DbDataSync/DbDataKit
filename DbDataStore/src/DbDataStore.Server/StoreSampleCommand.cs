using System.Globalization;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.SampleData;

namespace DbDataStore.Server;

/// <summary>
/// <c>dbdatastore project sample</c>: the sample rows of a folder of Store models (a store project), per entity, from its <c>samples/</c> queries and table files and the generator for an entity with neither
/// (<see cref="ModelSamples"/>). It runs in an in-memory DuckDB, reads only <c>models/</c> and <c>samples/</c>, and writes nothing, so the same seed gives the same rows. The Workspace's Sample tab runs this command on a
/// copy of the draft. Design: Shared/src/DbDataKit.SampleData/README.md#store-models
/// </summary>
public static class StoreSampleCommand
{
    private const string Usage = "project sample [--project <folder>] [--seed <n>] [--scale <1-10000>] [--limit <1-500>]";

    private static readonly string ColumnSchema = DataSchemas.Object([("name", DataSchemas.String), ("type", DataSchemas.String), ("nullable", DataSchemas.Boolean)], "name", "type", "nullable");
    private const string TextOrNull = """{ "type": ["string", "null"] }""";

    private static readonly string EntitySchema = DataSchemas.Object([
        ("table", DataSchemas.String), ("file", TextOrNull), ("count", DataSchemas.Integer), ("columns", DataSchemas.ListOf(ColumnSchema)),
        ("rows", DataSchemas.ListOf(DataSchemas.ListOf(TextOrNull)))], "table", "file", "count", "columns", "rows");

    public static Noun Project() => new("project", "A folder of Store models, as a store project of the Workspace keeps it (models/, samples/)",
    [
        new Verb("sample", "The sample rows of each entity: from samples/<model>/<entity>.sql or .yaml, generated from the entity's attributes when it has neither; the same seed gives the same rows, and nothing is written",
            EffectClass.OfflineOnly, Usage, SampleAsync,
            DataSchemas.Object([("seed", DataSchemas.Integer), ("scale", DataSchemas.Integer), ("entities", DataSchemas.ListOf(EntitySchema))], "seed", "scale", "entities")),
    ]);

    private static async Task<int> SampleAsync(string[] args, CliContext context)
    {
        var parsed = CliArgs.Parse(args, new HashSet<string>(), new HashSet<string> { "project", "seed", "scale", "limit" });
        if (parsed.Unknown.Count > 0 || parsed.Words.Count > 0
            || !TryNumber(parsed.Get("seed"), 1, int.MinValue, int.MaxValue, out var seed)
            || !TryNumber(parsed.Get("scale"), 100, 1, 10_000, out var scale)
            || !TryNumber(parsed.Get("limit"), 50, 1, 500, out var limit))
        {
            await context.Error.WriteLineAsync($"Usage: {Usage}");
            return CliExit.Usage;
        }
        var folder = Path.GetFullPath(parsed.Get("project") ?? Directory.GetCurrentDirectory());
        if (!Directory.Exists(Path.Combine(folder, ModelSamples.ModelsFolder)))
        {
            await context.Error.WriteLineAsync($"{folder} has no {ModelSamples.ModelsFolder}/ folder: a store project keeps its models there.");
            return CliExit.Failure;
        }
        context.Data["seed"] = seed;
        context.Data["scale"] = scale;
        context.Data["entities"] = new JsonArray();
        foreach (var problem in ModelSamples.UnloadedModels(folder)) await context.Out.WriteLineAsync(problem);
        var result = ModelSamples.Run(folder, seed, scale, limit);
        if (!result.Ok)
        {
            await context.Error.WriteLineAsync(result.Error);
            return CliExit.Failure;
        }
        var entities = new JsonArray();
        foreach (var entity in result.Entities)
        {
            await context.Out.WriteLineAsync($"{entity.Table}: {entity.Rows.ToString(CultureInfo.InvariantCulture)} row{(entity.Rows == 1 ? "" : "s")}, {(entity.File is { } file ? "from " + file : "generated from its attributes")}");
            entities.Add(new JsonObject
            {
                ["table"] = entity.Table,
                ["file"] = entity.File,
                ["count"] = entity.Rows,
                ["columns"] = new JsonArray([.. entity.Columns.Select(c => (JsonNode?)new JsonObject { ["name"] = c.Name, ["type"] = c.Type, ["nullable"] = c.Nullable })]),
                ["rows"] = new JsonArray([.. entity.FirstRows.Select(r => (JsonNode?)new JsonArray([.. r.Select(v => (JsonNode?)(v is null ? null : JsonValue.Create(ModelSamples.Text(v))))]))]),
            });
        }
        context.Data["entities"] = entities;
        return CliExit.Ok;
    }

    private static bool TryNumber(string? text, int fallback, int min, int max, out int value)
    {
        value = fallback;
        if (text is null) return true;
        return int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value) && value >= min && value <= max;
    }
}
