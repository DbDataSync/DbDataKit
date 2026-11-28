namespace DbDataKit.SampleData;

/// <summary>One table's query: the DuckDB query in <c>&lt;folder&gt;/&lt;schema&gt;/&lt;table&gt;.sql</c> that returns the rows of the table <c>schema.table</c>.</summary>
/// <param name="Name">The table, <c>schema.table</c>, from the file's path under the folder.</param>
/// <param name="File">The file, relative to the project root, with <c>/</c>.</param>
public sealed record TableQuery(string Name, string File, string Sql);

/// <summary>
/// The queries of one folder of a project (<c>samples/</c>): one deterministic DuckDB query per table, reading the variables <c>seed</c> and
/// <c>scale</c> (<c>getvariable('seed')</c>), and the folder's <c>macros.sql</c>, which runs first and holds the helpers the queries share. A query
/// may read the tables of other queries of the set.
/// </summary>
/// <param name="Folder">The folder the set was read from, relative to the project root (<c>samples</c>); messages name it.</param>
public sealed record TableQuerySet(string Folder, string? Macros, string? MacrosFile, IReadOnlyList<TableQuery> Queries)
{
    /// <summary>A set with no queries and no macros.</summary>
    public static TableQuerySet Empty(string folder) => new(folder, null, null, []);

    /// <summary>The query of a table, by its name in any case; null when the set has none.</summary>
    public TableQuery? Find(string name) => Queries.FirstOrDefault(q => string.Equals(q.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Reads a folder of table queries from a project.</summary>
public static class TableQueryLoader
{
    /// <summary>The folder of a project's sample data queries.</summary>
    public const string SamplesFolder = "samples";

    /// <summary>The file of a folder's macros, relative to the project root (<c>samples/macros.sql</c>).</summary>
    public static string MacrosFileOf(string folder) => folder + "/macros.sql";

    /// <summary>
    /// The queries under <paramref name="folder"/> of the project at <paramref name="projectRoot"/>, in the order of their paths: every <c>.sql</c> file but
    /// <c>macros.sql</c>, named after its path (<c>samples/sales/orders.sql</c> is <c>sales.orders</c>). A folder that does not exist is an empty set.
    /// </summary>
    public static TableQuerySet Load(string projectRoot, string folder = SamplesFolder)
    {
        var dir = Path.Combine(projectRoot, folder);
        if (!Directory.Exists(dir)) return TableQuerySet.Empty(folder);
        var macrosFile = MacrosFileOf(folder);
        var macrosPath = Path.Combine(projectRoot, macrosFile);
        var macros = File.Exists(macrosPath) ? File.ReadAllText(macrosPath) : null;
        var queries = Directory.EnumerateFiles(dir, "*.sql", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(projectRoot, f).Replace('\\', '/'))
            .Where(f => f != macrosFile)
            .OrderBy(f => f, StringComparer.Ordinal)
            .Select(f => new TableQuery(f[(folder.Length + 1)..^".sql".Length].Replace('/', '.'), f, File.ReadAllText(Path.Combine(projectRoot, f))))
            .ToList();
        return new TableQuerySet(folder, macros, macros == null ? null : macrosFile, queries);
    }
}
