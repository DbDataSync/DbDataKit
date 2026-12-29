using DbDataKit.Authoring;
using DbDataKit.State;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Build.Core;
using DbDataKit.Build.Models;
using DbDataKit.Build.Sample;
using DbDataKit.Authoring.Server;
using DbDataKit.DataModel;
using DbDataKit.SampleData;
using DbDataKit.Transfer;

namespace DbDataWorkspace.Server;

/// <summary>
/// The seeds of a build or store draft, run in this process as a deploy runs them (DuckDB in memory, reading only the draft's <c>seeds/</c>, writing nothing and opening no target) and answered as the Seeds tab reads them:
/// the tables of the draft's model a seed can fill, and each seed's table, file, row count, columns, key, delete guard and first rows. A build draft's seeds fill its mapped models and run together
/// (<see cref="SeedLoad"/>); a store draft's seeds run per model, against the model's entities (<see cref="ModelSeedSet"/>), so a model whose seeds are refused does not hide the others.
/// The route is <see cref="WorkspaceManagement"/>'s; the run is here, because the library that maps the route is referenced by serving modules, which may not reach DuckDB.
/// Design: DbDataWorkspace/README.md#a-projects-seeds
/// </summary>
public static class WorkspaceSeeds
{
    public static readonly SeedPreviewRunner Runner = Run;

    public static JsonObject Run(string root, string kind, int limit)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var tables = new JsonArray();
        var seeds = new JsonArray();
        TableQuerySet set;
        try { set = Seeds.Load(root); }
        catch (SampleDataException ex) { return Answer(kind, [ex.Message], [], tables, seeds); }
        warnings.AddRange(set.Warnings);
        var guards = Guards(root, errors);
        if (kind == ProjectKindNames.Build) Build(root, set, guards, limit, tables, seeds, errors);
        else Store(root, set, guards, limit, tables, seeds, errors);
        return Answer(kind, errors, warnings, tables, seeds);
    }

    private static JsonObject Answer(string kind, List<string> errors, List<string> warnings, JsonArray tables, JsonArray seeds) => new()
    {
        ["kind"] = kind,
        ["ok"] = errors.Count == 0,
        ["errors"] = new JsonArray([.. errors.Select(e => (JsonNode?)e)]),
        ["warnings"] = new JsonArray([.. warnings.Select(w => (JsonNode?)w)]),
        ["tables"] = tables,
        ["seeds"] = seeds,
    };

    /// <summary>The project's delete guards by table; a file that does not read is an error of the answer, and every seed then shows the default guard.</summary>
    private static IReadOnlyDictionary<string, DeleteGuard> Guards(string root, List<string> errors)
    {
        try { return SeedGuards.Load(root); }
        catch (SampleDataException ex) { errors.Add(ex.Message); return new Dictionary<string, DeleteGuard>(); }
    }

    private static void Build(string root, TableQuerySet set, IReadOnlyDictionary<string, DeleteGuard> guards, int limit, JsonArray tables, JsonArray seeds, List<string> errors)
    {
        var config = ProjectConfigLoader.LoadFromProject(root, new List<Diagnostic>());
        var mapped = ProjectValidator.Validate(root, config).MappedModels;
        IReadOnlyList<string> ConnectionsOf(string table) =>
            mapped.FirstOrDefault(m => string.Equals(m.Name, table, StringComparison.OrdinalIgnoreCase)) is { } m ? m.Connections ?? config.DefaultConnections : [];
        foreach (var shape in SampleShapes.Of(mapped).OrderBy(s => s.Name, StringComparer.Ordinal))
            tables.Add(Table(shape, set, ConnectionsOf(shape.Name)));
        if (set.IsEmpty) return;
        try
        {
            using var data = SeedLoad.Run(set, mapped);
            if (data is not null) Add(data, guards, limit, seeds, ConnectionsOf);
        }
        catch (SampleDataException ex) { errors.Add(ex.Message); }
    }

    private static void Store(string root, TableQuerySet set, IReadOnlyDictionary<string, DeleteGuard> guards, int limit, JsonArray tables, JsonArray seeds, List<string> errors)
    {
        var folder = Path.Combine(root, ModelSamples.ModelsFolder);
        var models = !Directory.Exists(folder) ? [] : Directory.EnumerateFiles(folder, "*.*", SearchOption.TopDirectoryOnly)
            .Where(f => f.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal)
            .Select(f => DataModelLoader.Load(File.ReadAllText(f, Encoding.UTF8), ModelSamples.ModelsFolder + "/" + Path.GetFileName(f)).Model)
            .OfType<DataModel>().ToList();
        foreach (var model in models)
        {
            IReadOnlyList<TableShape> shapes;
            try { shapes = ModelSeedSet.Shapes(model, model.Name); }
            catch (SampleDataException ex) { errors.Add(ex.Message); continue; }
            foreach (var shape in shapes) tables.Add(Table(shape, set, []));
            try
            {
                var own = ModelSeedSet.Of(set, model, model.Name);
                if (own.IsEmpty) continue;
                using var data = Seeds.Run(own, shapes);
                Add(data, guards, limit, seeds, _ => []);
            }
            catch (SampleDataException ex) { errors.Add(ex.Message); }
        }
        // a seed whose folder names no model of the draft: the deploy of no model would load it
        foreach (var (name, file) in set.Queries.Select(q => (q.Name, q.File)).Concat(set.Tables.Select(t => (t.Name, t.File))))
            if (!models.Any(m => name.StartsWith(m.Name + ".", StringComparison.OrdinalIgnoreCase)))
                errors.Add($"{file} is a seed of `{name}`, and the draft has no model `{name.Split('.')[0]}`; a store project's seeds are seeds/<model>/<entity>.yaml or .sql, for an entity of models/<model>.yaml.");
    }

    /// <summary>A table a seed can fill: its name, columns and key, the connections a load writes it on (a build project's) and the file of its seed, null when it has none.</summary>
    private static JsonObject Table(TableShape shape, TableQuerySet set, IReadOnlyList<string> connections) => new()
    {
        ["table"] = shape.Name,
        ["columns"] = Columns(shape),
        ["key"] = new JsonArray([.. shape.Key.Select(k => (JsonNode?)k)]),
        ["connections"] = new JsonArray([.. connections.Select(c => (JsonNode?)c)]),
        ["seed"] = set.Find(shape.Name)?.File ?? set.FindTable(shape.Name)?.File,
    };

    private static JsonArray Columns(TableShape shape) =>
        new([.. shape.Columns.Select(c => (JsonNode?)new JsonObject { ["name"] = c.Name, ["type"] = c.Type, ["nullable"] = c.Nullable })]);

    private static void Add(SeedData data, IReadOnlyDictionary<string, DeleteGuard> guards, int limit, JsonArray seeds, Func<string, IReadOnlyList<string>> connectionsOf)
    {
        foreach (var t in data.Tables)
        {
            var first = data.Batches(t, limit).FirstOrDefault() ?? [];
            var guard = guards.TryGetValue(t.Name, out var g) ? g : null;
            seeds.Add(new JsonObject
            {
                ["table"] = t.Name,
                ["file"] = t.File,
                ["count"] = t.Rows,
                ["columns"] = Columns(t.Shape),
                ["key"] = new JsonArray([.. t.Shape.Key.Select(k => (JsonNode?)k)]),
                ["connections"] = new JsonArray([.. connectionsOf(t.Name).Select(c => (JsonNode?)c)]),
                // the guard the project sets for the table, or the default one (at most half of the table's rows deleted by one load)
                ["guard"] = new JsonObject
                {
                    ["set"] = guard is not null,
                    ["mode"] = (guard ?? new DeleteGuard()).Disabled ? "none" : "ratio",
                    ["max_ratio"] = (guard ?? new DeleteGuard()).Disabled ? null : (guard ?? new DeleteGuard()).MaxRatio,
                },
                ["rows"] = new JsonArray([.. first.Select(r => (JsonNode?)new JsonArray([.. r.Select(v => (JsonNode?)(v is null ? null : JsonValue.Create(ModelSamples.Text(v))))]))]),
            });
        }
    }
}
