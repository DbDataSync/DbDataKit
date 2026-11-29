using DbDataKit.SampleData;

namespace DbDataBuild.Models;

/// <summary>One sample query: the DuckDB query (`samples/&lt;schema&gt;/&lt;table&gt;.sql`) that generates the rows of the source of the same name.</summary>
public sealed record SeedFile(string Name, string File, string Sql);

/// <summary>
/// The project's sample queries (DESIGN.md 15.6), Build's view of the shared <see cref="TableQuerySet"/>: queries in DuckDB's dialect that generate the data of the sources,
/// deterministically from a `seed` and a `scale` (read in the queries with `getvariable('seed')` and `getvariable('scale')`). `samples/macros.sql`, if there is one, runs first
/// and holds the helpers the queries share. A query may read other queries' tables.
/// </summary>
public sealed record SeedSet(string? Macros, string? MacrosFile, IReadOnlyList<SeedFile> Seeds)
{
    public static readonly SeedSet Empty = new(null, null, []);
    public SeedFile? Find(string name) => Seeds.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    internal TableQuerySet ToShared() => new(SeedLoader.Directory, Macros, MacrosFile, Seeds.Select(s => new TableQuery(s.Name, s.File, s.Sql)).ToList());

    internal static SeedSet FromShared(TableQuerySet set) => new(set.Macros, set.MacrosFile, set.Queries.Select(q => new SeedFile(q.Name, q.File, q.Sql)).ToList());
}

/// <summary>Reads the project's `samples/` folder with the shared loader.</summary>
public static class SeedLoader
{
    public const string Directory = TableQueryLoader.SamplesFolder;
    public const string MacrosFile = TableQueryLoader.SamplesFolder + "/macros.sql";

    public static SeedSet Load(string projectRoot) => SeedSet.FromShared(TableQueryLoader.Load(projectRoot, Directory));
}
