using System.Globalization;
using System.Text.RegularExpressions;
using DuckDB.NET.Data;

namespace DbDataKit.SampleData;

/// <summary>A table a query filled: its name, the query's file and how many rows it holds.</summary>
public sealed record LoadedTable(string Name, string File, long Rows);

/// <summary>
/// Runs a set of table queries on a DuckDB connection: the variables <c>seed</c> and <c>scale</c>, then the set's <c>macros.sql</c>, then each query in
/// the order of what reads what, each as <c>CREATE TABLE</c> from the table's declared columns and <c>INSERT ... SELECT</c> of the query cast to the
/// declared types. A query has to return exactly the declared columns. The rows are a function of the seed and the scale: the same two numbers give
/// the same rows on every platform.
/// </summary>
/// <remarks>
/// Two sets can be loaded one after the other on the same connection: the queries of the second read the tables of the first like any table.
/// </remarks>
public static class TableQueryRunner
{
    /// <summary>The settings a sample database runs under: no extension is installed or loaded, and no file or address is read.</summary>
    public static readonly IReadOnlyList<string> LockedSettings =
        ["SET autoinstall_known_extensions = false", "SET autoload_known_extensions = false", "SET enable_external_access = false"];

    /// <summary>
    /// The settings a run of <paramref name="set"/> needs, on a connection nothing has set yet. A set read from a project (<see cref="TableQuerySet.Root"/>)
    /// may read the files inside its folder through DuckDB's allowed directories (set the way <c>DbDataKit.Connections.DuckDb</c> sets them); any
    /// other file or address is refused. A set made in memory gets <see cref="LockedSettings"/> alone.
    /// </summary>
    public static IReadOnlyList<string> SettingsFor(TableQuerySet set)
    {
        if (set.Root == null) return LockedSettings;
        var root = set.Root.Replace('\\', '/').TrimEnd('/');
        var folder = root + "/" + set.Folder.Trim('/') + "/";
        // the allowed directories are set while external access is still on: DuckDB takes them only then
        return [DbDataKit.Connections.DuckDb.DuckDbProvider.AllowedDirectoriesStatement([folder]), .. LockedSettings];
    }

    /// <summary>
    /// The text of a query or of the macros with each path relative to the project made absolute: a string literal that starts with the set's
    /// folder (<c>'samples/files/products.csv'</c>) starts with <see cref="TableQuerySet.Root"/> instead. DuckDB checks a path against the allowed
    /// directories as written, before it would resolve a relative one, and resolves a relative path against the process's working directory, which
    /// is not the project. A set made in memory is returned as it is.
    /// </summary>
    public static string Resolve(string sql, TableQuerySet set)
    {
        if (set.Root == null) return sql;
        var prefix = set.Folder.Trim('/') + "/";
        var root = set.Root.Replace('\\', '/').TrimEnd('/') + "/";
        return Regex.Replace(sql, "'((?:[^']|'')*)'", m => m.Groups[1].Value.StartsWith(prefix, StringComparison.Ordinal) ? "'" + root.Replace("'", "''") + m.Groups[1].Value + "'" : m.Value);
    }

    /// <param name="tables">The tables the project declares; every query names one of them.</param>
    /// <param name="only">Load these tables and the tables their queries read; every query of the set when null.</param>
    /// <param name="scale">Set as the variable <c>scale</c>; null leaves what the set's macros.sql sets.</param>
    public static IReadOnlyList<LoadedTable> Load(DuckDBConnection db, IReadOnlyList<TableShape> tables, TableQuerySet queries, IReadOnlyCollection<string>? only, int seed, int? scale)
    {
        Exec(db, $"SET VARIABLE seed = {seed.ToString(CultureInfo.InvariantCulture)}");
        if (scale != null) Exec(db, $"SET VARIABLE scale = {scale.Value.ToString(CultureInfo.InvariantCulture)}");
        if (queries.Macros != null)
            try { Exec(db, Resolve(queries.Macros, queries)); }
            catch (DuckDBException ex) { throw new SampleDataException($"{queries.MacrosFile}: {FirstLine(ex.Message)}", ex); }

        var byName = tables.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var q in queries.Queries.Where(q => !byName.ContainsKey(q.Name)))
            throw new SampleDataException($"{q.File} is a query for `{q.Name}`, which is not a table the project declares.");
        var files = Read(queries);
        foreach (var t in queries.Tables.Where(t => !byName.ContainsKey(t.Name)))
            throw new SampleDataException($"{t.File} holds the rows of `{t.Name}`, which is not a table the project declares.");

        var loaded = new List<LoadedTable>();
        foreach (var name in OrderNames(queries, files, only))
        {
            var shape = byName[name];
            var (schema, table) = Split(name);
            string fileName;
            if (queries.Find(name) is { } file)
            {
                fileName = file.File;
                try
                {
                    var sql = Resolve(file.Sql, queries);
                    var described = Describe(db, sql);
                    var declared = shape.Columns.Select(c => c.Name).ToList();
                    var missing = declared.Where(d => !described.Contains(d, StringComparer.OrdinalIgnoreCase)).ToList();
                    var extra = described.Where(d => !declared.Contains(d, StringComparer.OrdinalIgnoreCase)).ToList();
                    if (missing.Count > 0 || extra.Count > 0)
                        throw new SampleDataException($"{file.File} returns {(missing.Count > 0 ? "no column " + string.Join(", ", missing) : "")}{(missing.Count > 0 && extra.Count > 0 ? " and " : "")}{(extra.Count > 0 ? "the undeclared column " + string.Join(", ", extra) : "")}; a query in {queries.Folder}/ returns exactly the columns of its table.");
                    Create(db, shape);
                    Exec(db, $"INSERT INTO {Q(schema)}.{Q(table)} SELECT {string.Join(", ", shape.Columns.Select(c => $"CAST({Q(c.Name)} AS {c.Type.Trim()})"))} FROM ({sql.Trim().TrimEnd(';').TrimEnd()}) AS table_query");
                }
                catch (DuckDBException ex) { throw new SampleDataException($"{file.File}: {FirstLine(ex.Message)}", ex); }
            }
            else
            {
                var tableFile = files[name];
                fileName = tableFile.File;
                try
                {
                    var tableShape = tableFile.Shape(name, shape);
                    Create(db, tableShape);
                    TableRows.InsertFixed(db, tableShape, tableFile);
                    if (tableFile.Hints != null) TableRows.TopUp(db, tableShape, tableFile, Scale(db), seed, tables);
                }
                catch (DuckDBException ex) { throw new SampleDataException($"{tableFile.File}: {FirstLine(ex.Message)}", ex); }
            }
            using var count = db.CreateCommand();
            count.CommandText = $"SELECT COUNT(*) FROM {Q(schema)}.{Q(table)}";
            loaded.Add(new LoadedTable(name, fileName, Convert.ToInt64(count.ExecuteScalar(), CultureInfo.InvariantCulture)));
        }
        return loaded;
    }

    /// <summary>
    /// The table files of the set, read. A table with both a query and a table file is refused naming the two files: a table has a query or rows,
    /// never both.
    /// </summary>
    private static Dictionary<string, TableFile> Read(TableQuerySet set)
    {
        var files = new Dictionary<string, TableFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in set.Tables)
        {
            if (set.Find(t.Name) is { } q)
                throw new SampleDataException($"`{t.Name}` has a query, {q.File}, and a table file, {t.File}; a table has a query or rows, never both. Remove one of the two files.");
            files[t.Name] = t.Parse();
        }
        return files;
    }

    /// <summary>The run's <c>scale</c> variable once the macros ran, or <see cref="TableRows.DefaultScale"/> when nothing set it.</summary>
    private static int Scale(DuckDBConnection db)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT TRY_CAST(getvariable('scale') AS INTEGER)";
        var v = cmd.ExecuteScalar();
        return v is null or DBNull ? TableRows.DefaultScale : Convert.ToInt32(v, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Creates a fresh DuckDB file at <paramref name="path"/> and runs the queries into it, under <see cref="SettingsFor"/>, so no query reads a file outside the set's folder
    /// or the network. A file left by an earlier run is replaced; a run that fails leaves no file.
    /// </summary>
    public static IReadOnlyList<LoadedTable> WriteFile(string path, IReadOnlyList<TableShape> tables, TableQuerySet queries, int seed, int? scale)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        foreach (var f in new[] { path, path + ".wal" }) if (File.Exists(f)) File.Delete(f);
        try
        {
            using var db = new DuckDBConnection($"DataSource={path}");
            db.Open();
            foreach (var setting in SettingsFor(queries)) Exec(db, setting);
            return Load(db, tables, queries, null, seed, scale);
        }
        catch { foreach (var f in new[] { path, path + ".wal" }) if (File.Exists(f)) File.Delete(f); throw; }
    }

    /// <summary>The queries to run, each after the queries and table files whose tables it names. A cycle is an error naming a table on it.</summary>
    /// <param name="only">These tables and what they read; every query when null.</param>
    public static IReadOnlyList<TableQuery> Order(TableQuerySet queries, IReadOnlyCollection<string>? only) =>
        OrderNames(queries, Read(queries), only).Select(queries.Find).OfType<TableQuery>().ToList();

    /// <summary>The tables of the set to fill, by name, each after the tables it reads: a query reads the tables it names, a table file the tables its <c>references</c> hints name.</summary>
    private static IReadOnlyList<string> OrderNames(TableQuerySet set, IReadOnlyDictionary<string, TableFile> files, IReadOnlyCollection<string>? only)
    {
        var names = set.Queries.Select(q => q.Name).Concat(set.Tables.Select(t => t.Name)).ToList();
        var dependsOn = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var q in set.Queries)
            dependsOn[q.Name] = names.Where(o => !string.Equals(o, q.Name, StringComparison.OrdinalIgnoreCase) && Mentions(q.Sql, o)).ToList();
        foreach (var t in set.Tables)
            dependsOn[t.Name] = TableRows.Reads(files[t.Name]).Where(r => names.Contains(r, StringComparer.OrdinalIgnoreCase) && !string.Equals(r, t.Name, StringComparison.OrdinalIgnoreCase))
                .Select(r => names.First(n => string.Equals(n, r, StringComparison.OrdinalIgnoreCase))).ToList();
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Want(string name) { if (wanted.Add(name)) foreach (var d in dependsOn[name]) Want(d); }
        foreach (var n in names.Where(n => only == null || only.Contains(n, StringComparer.OrdinalIgnoreCase))) Want(n);

        var ordered = new List<string>();
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);       // 1 visiting, 2 done
        void Visit(string n)
        {
            if (state.GetValueOrDefault(n) == 2) return;
            if (state.GetValueOrDefault(n) == 1) throw new SampleDataException($"the queries in {set.Folder}/ read each other in a cycle through `{n}`.");
            state[n] = 1;
            foreach (var d in dependsOn[n]) Visit(d);
            state[n] = 2;
            ordered.Add(n);
        }
        foreach (var n in names.Where(wanted.Contains)) Visit(n);
        return ordered;
    }

    /// <summary>Creates the schema and the table of <paramref name="shape"/>, typed as declared, NOT NULL where the column takes no NULL.</summary>
    public static void Create(DuckDBConnection db, TableShape shape)
    {
        var (schema, table) = Split(shape.Name);
        Exec(db, $"CREATE SCHEMA IF NOT EXISTS {Q(schema)}");
        Exec(db, $"CREATE TABLE {Q(schema)}.{Q(table)} ({string.Join(", ", shape.Columns.Select(c => $"{Q(c.Name)} {c.Type.Trim()}{(c.Nullable ? "" : " NOT NULL")}"))})");
    }

    private static bool Mentions(string sql, string table)
    {
        var stripped = Regex.Replace(Regex.Replace(sql, @"--[^\n]*", " "), @"/\*.*?\*/", " ", RegexOptions.Singleline);
        return Regex.IsMatch(stripped, @"(?<![A-Za-z0-9_.""])" + Regex.Escape(table) + @"(?![A-Za-z0-9_])", RegexOptions.IgnoreCase);
    }

    private static List<string> Describe(DuckDBConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "DESCRIBE " + sql.Trim().TrimEnd(';').TrimEnd();
        using var r = cmd.ExecuteReader();
        var names = new List<string>();
        while (r.Read()) names.Add(r.GetString(0));
        return names;
    }

    internal static (string SchemaName, string Table) Split(string name)
    {
        var i = name.LastIndexOf('.');
        return i < 0 ? ("main", name) : (name[..i], name[(i + 1)..]);
    }

    internal static string Q(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";
    private static string FirstLine(string message) => message.Split('\n')[0].Trim();

    internal static void Exec(DuckDBConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }
}
