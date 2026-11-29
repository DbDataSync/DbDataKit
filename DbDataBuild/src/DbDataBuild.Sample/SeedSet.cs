using DbDataKit.SampleData;

namespace DbDataBuild.Models;

/// <summary>One sample query: the DuckDB query (`samples/&lt;schema&gt;/&lt;table&gt;.sql`) that generates the rows of the source of the same name.</summary>
public sealed record SeedFile(string Name, string File, string Sql);

/// <summary>
/// The project's sample queries and table files (DESIGN.md 15.6), Build's view of the shared <see cref="TableQuerySet"/>: queries in DuckDB's dialect that generate the data
/// of the sources, deterministically from a `seed` and a `scale` (read in the queries with `getvariable('seed')` and `getvariable('scale')`), or a source's rows and hints in
/// `samples/<schema>/<table>.yaml`. `samples/macros.sql`, if there is one, runs first and holds the helpers the queries share. A query may read other queries' tables and the
/// files under `samples/files/`.
/// </summary>
public sealed record SeedSet(string? Macros, string? MacrosFile, IReadOnlyList<SeedFile> Seeds)
{
    public static readonly SeedSet Empty = new(null, null, []);
    public SeedFile? Find(string name) => Seeds.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The set as the shared loader read it from the project, with its table files and the project's folder; null for a set made in memory.</summary>
    private TableQuerySet? Read { get; init; }

    /// <summary>The sources a table file fills (`samples/<schema>/<table>.yaml`).</summary>
    public IReadOnlyList<string> TableFiles => Read?.Tables.Select(t => t.Name).ToList() ?? [];

    /// <summary>True when a query or a table file fills <paramref name="name"/>.</summary>
    public bool Fills(string name) => Find(name) != null || TableFiles.Contains(name, StringComparer.OrdinalIgnoreCase);

    /// <summary>True when the project has no sample query and no table file.</summary>
    public bool IsEmpty => Seeds.Count == 0 && TableFiles.Count == 0;

    /// <summary>What the loader found worth saying that does not stop a run (a file over 10 MB in `samples/`).</summary>
    public IReadOnlyList<string> Warnings => Read?.Warnings ?? [];

    internal TableQuerySet ToShared() => Read ?? new(SeedLoader.Directory, Macros, MacrosFile, Seeds.Select(s => new TableQuery(s.Name, s.File, s.Sql)).ToList());

    internal static SeedSet FromShared(TableQuerySet set) => new(set.Macros, set.MacrosFile, set.Queries.Select(q => new SeedFile(q.Name, q.File, q.Sql)).ToList()) { Read = set };
}

/// <summary>Reads the project's `samples/` folder with the shared loader.</summary>
public static class SeedLoader
{
    public const string Directory = TableQueryLoader.SamplesFolder;
    public const string MacrosFile = TableQueryLoader.SamplesFolder + "/macros.sql";

    public static SeedSet Load(string projectRoot) => SeedSet.FromShared(TableQueryLoader.Load(projectRoot, Directory));
}
