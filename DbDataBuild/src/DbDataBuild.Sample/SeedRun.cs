using DbDataBuild.Models;
using DbDataKit.SampleData;
using DuckDB.NET.Data;

namespace DbDataBuild.Sample;

public sealed record SeededTable(string Name, string File, long Rows);

/// <summary>
/// Runs a project's sample queries (DESIGN.md 15.6) with the shared <see cref="TableQueryRunner"/>: each mapped model is a table of the shape its declared columns and grain give,
/// and the shared runner's errors arrive as <see cref="SampleException"/>, the error the rest of Build catches.
/// </summary>
public static class SeedRun
{
    /// <param name="only">Load these sources and the sample queries they read; all of them when null.</param>
    /// <param name="scale">Set as the variable `scale`; null leaves the default the project's macros.sql sets.</param>
    public static IReadOnlyList<SeededTable> Load(DuckDBConnection db, IReadOnlyList<DeclaredModel> sources, SeedSet seeds, IReadOnlyCollection<string>? only, int seed, int? scale)
    {
        CheckSources(sources, seeds);
        try { return TableQueryRunner.Load(db, SampleShapes.Of(sources), seeds.ToShared(), only, seed, scale).Select(Seeded).ToList(); }
        catch (SampleDataException ex) { throw new SampleException(ex.Message, ex); }
    }

    /// <summary>Creates a fresh DuckDB file at <paramref name="path"/> and runs the sample queries into it, with external access off, so no query can read files or the network.</summary>
    public static IReadOnlyList<SeededTable> WriteFile(string path, IReadOnlyList<DeclaredModel> sources, SeedSet seeds, int seed, int? scale)
    {
        CheckSources(sources, seeds);
        try { return TableQueryRunner.WriteFile(path, SampleShapes.Of(sources), seeds.ToShared(), seed, scale).Select(Seeded).ToList(); }
        catch (SampleDataException ex) { throw new SampleException(ex.Message, ex); }
    }

    /// <summary>The sample queries to run, each after the queries whose tables it names. A cycle is an error.</summary>
    public static IReadOnlyList<SeedFile> Order(SeedSet seeds, IReadOnlyCollection<string>? only)
    {
        try { return TableQueryRunner.Order(seeds.ToShared(), only).Select(q => seeds.Find(q.Name)!).ToList(); }
        catch (SampleDataException ex) { throw new SampleException(ex.Message, ex); }
    }

    /// <summary>A query for a table that is no mapped model says which file Build would need, before the shared runner's plainer refusal.</summary>
    internal static void CheckSources(IReadOnlyList<DeclaredModel> sources, SeedSet seeds)
    {
        foreach (var s in seeds.Seeds.Where(s => !sources.Any(d => string.Equals(d.Name, s.Name, StringComparison.OrdinalIgnoreCase))))
            throw new SampleException($"{s.File} is a sample for `{s.Name}`, which is not a mapped model of the project (there is no models/{s.Name.Replace('.', '/')}.yml with kind: mapped).");
        foreach (var t in seeds.TableFiles.Where(t => !sources.Any(d => string.Equals(d.Name, t, StringComparison.OrdinalIgnoreCase))))
            throw new SampleException($"{SeedLoader.Directory}/{t.Replace('.', '/')}.yaml is a sample for `{t}`, which is not a mapped model of the project (there is no models/{t.Replace('.', '/')}.yml with kind: mapped).");
    }

    private static SeededTable Seeded(LoadedTable t) => new(t.Name, t.File, t.Rows);
}

/// <summary>Build's declared models as the shared library's table shapes: the declared columns, and the grain as the key.</summary>
internal static class SampleShapes
{
    public static TableShape Of(DeclaredModel model) => new(model.Name, model.Columns.Select(c => new ColumnShape(c.Name, c.Type, c.Nullable)).ToList(), model.Grain);

    public static IReadOnlyList<TableShape> Of(IReadOnlyList<DeclaredModel> models) => models.Select(Of).ToList();
}
