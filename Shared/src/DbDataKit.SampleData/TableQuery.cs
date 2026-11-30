namespace DbDataKit.SampleData;

/// <summary>One table's query: the DuckDB query in <c>&lt;folder&gt;/&lt;schema&gt;/&lt;table&gt;.sql</c> that returns the rows of the table <c>schema.table</c>.</summary>
/// <param name="Name">The table, <c>schema.table</c>, from the file's path under the folder.</param>
/// <param name="File">The file, relative to the project root, with <c>/</c>.</param>
public sealed record TableQuery(string Name, string File, string Sql);

/// <summary>One table's file of rows: <c>&lt;folder&gt;/&lt;schema&gt;/&lt;table&gt;.yaml</c> in the table file format (<see cref="TableFile"/>), not yet read.</summary>
/// <param name="Name">The table, <c>schema.table</c>, from the file's path under the folder.</param>
/// <param name="File">The file, relative to the project root, with <c>/</c>.</param>
public sealed record TableFileEntry(string Name, string File, string Text)
{
    /// <summary>The file read; a file with problems throws a <see cref="SampleDataException"/> naming each with its line.</summary>
    public TableFile Parse() => TableFile.Parse(Text, File);
}

/// <summary>
/// The tables of one folder of a project (<c>samples/</c>): one deterministic DuckDB query per table, reading the variables <c>seed</c> and
/// <c>scale</c> (<c>getvariable('seed')</c>), or one table file of rows and hints per table, and the folder's <c>macros.sql</c>, which runs first and
/// holds the helpers the queries share. A query may read the tables of other queries and table files of the set, and the data files under
/// <c>&lt;folder&gt;/files/</c>.
/// </summary>
/// <param name="Folder">The folder the set was read from, relative to the project root (<c>samples</c>); messages name it.</param>
public sealed record TableQuerySet(string Folder, string? Macros, string? MacrosFile, IReadOnlyList<TableQuery> Queries)
{
    /// <summary>The table files of the folder, in the order of their paths.</summary>
    public IReadOnlyList<TableFileEntry> Tables { get; init; } = [];

    /// <summary>
    /// The absolute folder of the project the set was read from. A run then lets the queries read files inside <see cref="Folder"/>, by a path
    /// relative to it (<c>read_parquet('samples/files/products.parquet')</c>), and nowhere else. Null for a set made in memory: its queries read no file.
    /// </summary>
    public string? Root { get; init; }

    /// <summary>What the loader found worth saying that does not stop a run, such as a data file over <see cref="TableQueryLoader.LargeFileBytes"/>.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>A set with no queries and no macros.</summary>
    public static TableQuerySet Empty(string folder) => new(folder, null, null, []);

    /// <summary>The query of a table, by its name in any case; null when the set has none.</summary>
    public TableQuery? Find(string name) => Queries.FirstOrDefault(q => string.Equals(q.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The table file of a table, by its name in any case; null when the set has none.</summary>
    public TableFileEntry? FindTable(string name) => Tables.FirstOrDefault(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>True when the set fills <paramref name="name"/>, by a query or a table file.</summary>
    public bool Fills(string name) => Find(name) != null || FindTable(name) != null;

    /// <summary>True when the set has no query and no table file.</summary>
    public bool IsEmpty => Queries.Count == 0 && Tables.Count == 0;
}

/// <summary>Reads a folder of table queries from a project.</summary>
public static class TableQueryLoader
{
    /// <summary>The folder of a project's sample data queries.</summary>
    public const string SamplesFolder = "samples";

    /// <summary>The file of a folder's macros, relative to the project root (<c>samples/macros.sql</c>).</summary>
    public static string MacrosFileOf(string folder) => folder + "/macros.sql";

    /// <summary>The folder under a set's folder that holds its data files (<c>samples/files/</c>), which queries read and the loader does not take as tables.</summary>
    public const string FilesFolder = "files";

    /// <summary>A file in the folder larger than this (10 MB) gets a warning.</summary>
    public const long LargeFileBytes = 10L * 1024 * 1024;

    /// <summary>
    /// The tables under <paramref name="folder"/> of the project at <paramref name="projectRoot"/>, in the order of their paths: every <c>.sql</c> file but
    /// <c>macros.sql</c> is a query and every <c>.yaml</c> file a table file, named after its path (<c>samples/sales/orders.sql</c> is <c>sales.orders</c>);
    /// the files under <c>&lt;folder&gt;/files/</c> are data the queries read. A folder that does not exist is an empty set. A file over
    /// <see cref="LargeFileBytes"/> is listed in <see cref="TableQuerySet.Warnings"/>.
    /// </summary>
    public static TableQuerySet Load(string projectRoot, string folder = SamplesFolder)
    {
        var root = Path.GetFullPath(projectRoot);
        var dir = Path.Combine(root, folder);
        if (!Directory.Exists(dir)) return TableQuerySet.Empty(folder) with { Root = root };
        var macrosFile = MacrosFileOf(folder);
        var macrosPath = Path.Combine(root, macrosFile);
        var macros = File.Exists(macrosPath) ? File.ReadAllText(macrosPath) : null;
        var files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .OrderBy(f => f, StringComparer.Ordinal)
            .ToList();
        var dataFiles = folder + "/" + FilesFolder + "/";
        var tables = files.Where(f => !f.StartsWith(dataFiles, StringComparison.Ordinal)).ToList();
        string NameOf(string f, string extension) => f[(folder.Length + 1)..^extension.Length].Replace('/', '.');
        var queries = tables
            .Where(f => f.EndsWith(".sql", StringComparison.Ordinal) && f != macrosFile)
            .Select(f => new TableQuery(NameOf(f, ".sql"), f, File.ReadAllText(Path.Combine(root, f))))
            .ToList();
        var tableFiles = tables
            .Where(f => f.EndsWith(".yaml", StringComparison.Ordinal))
            .Select(f => new TableFileEntry(NameOf(f, ".yaml"), f, File.ReadAllText(Path.Combine(root, f))))
            .ToList();
        var warnings = new List<string>();
        foreach (var f in files)
        {
            var length = new FileInfo(Path.Combine(root, f)).Length;
            if (length > LargeFileBytes)
                warnings.Add($"{f} is {(length / 1024.0 / 1024.0).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)} MB, more than 10 MB. Git keeps every version of it in the project's repository, so it slows every clone; a smaller file, or a query that makes the rows, keeps the repository small.");
        }
        return new TableQuerySet(folder, macros, macros == null ? null : macrosFile, queries) { Tables = tableFiles, Root = root, Warnings = warnings };
    }
}
