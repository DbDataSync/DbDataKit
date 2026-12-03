using DbDataKit.DataModel;
using DbDataKit.Dialect;

namespace DbDataKit.SampleData;

/// <summary>
/// The seeds of one Store model: the queries and table files of the project's <c>seeds/&lt;model&gt;/</c> (each named <c>&lt;model&gt;.&lt;entity&gt;</c> by its folder),
/// named for the schema a deploy writes, and the model's entities as the tables they fill. A model's deploy loads them this way, and a screen
/// that previews them runs the same seeds against the same tables, so the two refuse the same files.
/// Design: Shared/src/DbDataKit.SampleData/README.md#seeds
/// </summary>
public static class ModelSeedSet
{
    /// <summary>
    /// The seeds of <paramref name="model"/> among a project's <paramref name="all"/> (<see cref="Seeds.Load"/>), named for <paramref name="schema"/> (the
    /// model's name, or the schema of a copy or an instance). Throws <see cref="SampleDataException"/>, naming the file, for a model whose instances share
    /// tables (every key starts with the instance) and for a seed of an entity that keeps its history in dated versions (a key has several rows).
    /// </summary>
    public static TableQuerySet Of(TableQuerySet all, DataModel.DataModel model, string schema)
    {
        var set = InSchema(Only(all, model.Name), model.Name, schema);
        if (set.IsEmpty) return set;
        if (model.Instances == InstanceMode.Column)
            throw new SampleDataException($"{FirstFile(set)}: the model {model.Name} keeps its instances in shared tables, where every key starts with the instance; seeds are loaded into a model whose instances have tables of their own.");
        foreach (var entity in model.Entities.Where(e => e.History == HistoryMode.EffectiveDated))
            if (set.Fills($"{schema}.{entity.Name}"))
                throw new SampleDataException($"{FileOf(set, $"{schema}.{entity.Name}")}: `{entity.Name}` keeps its history in dated versions, so a key has several rows; a seed fills an entity that keeps one row per key.");
        return set;
    }

    /// <summary>The entities of the model as the seed runner's table shapes: <c>schema.entity</c>, the attributes with DuckDB's type for each, NOT NULL for a required or key attribute, and the entity's key.</summary>
    public static IReadOnlyList<TableShape> Shapes(DataModel.DataModel model, string schema)
    {
        var duck = DialectCatalog.For(EngineId.DuckDb);
        return [.. model.Entities.Select(e => new TableShape($"{schema}.{e.Name}",
            [.. e.Attributes.Select(a =>
            {
                var type = duck.ColumnType(a.Canonical);
                if (!type.IsMapped) throw new SampleDataException($"`{e.Name}.{a.Name}` is `{a.Type}`, which a seed cannot hold ({type.Note}).");
                return new ColumnShape(a.Name, type.Result!, !(a.Required || e.Key.Contains(a.Name)));
            })],
            e.Key))];
    }

    /// <summary>The seeds of one model: its own folder's queries and table files.</summary>
    private static TableQuerySet Only(TableQuerySet set, string model)
    {
        bool Mine(string name) => name.StartsWith(model + ".", StringComparison.OrdinalIgnoreCase);
        return set with { Queries = [.. set.Queries.Where(q => Mine(q.Name))], Tables = [.. set.Tables.Where(t => Mine(t.Name))] };
    }

    /// <summary>
    /// The seeds named for the schema the deploy writes. A seed query that reads another seed's table by the model's name reads it under the schema it
    /// is loaded into only when the two are the same.
    /// </summary>
    private static TableQuerySet InSchema(TableQuerySet set, string model, string schema)
    {
        if (string.Equals(model, schema, StringComparison.Ordinal)) return set;
        string Renamed(string name) => schema + name[model.Length..];
        return set with { Queries = [.. set.Queries.Select(q => q with { Name = Renamed(q.Name) })], Tables = [.. set.Tables.Select(t => t with { Name = Renamed(t.Name) })] };
    }

    private static string FirstFile(TableQuerySet set) => set.Queries.Select(q => q.File).Concat(set.Tables.Select(t => t.File)).First();

    private static string FileOf(TableQuerySet set, string table) => set.Find(table)?.File ?? set.FindTable(table)?.File ?? table;
}
