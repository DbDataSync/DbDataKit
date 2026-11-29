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

    /// <param name="tables">The tables the project declares; every query names one of them.</param>
    /// <param name="only">Load these tables and the tables their queries read; every query of the set when null.</param>
    /// <param name="scale">Set as the variable <c>scale</c>; null leaves what the set's macros.sql sets.</param>
    public static IReadOnlyList<LoadedTable> Load(DuckDBConnection db, IReadOnlyList<TableShape> tables, TableQuerySet queries, IReadOnlyCollection<string>? only, int seed, int? scale)
    {
        Exec(db, $"SET VARIABLE seed = {seed.ToString(CultureInfo.InvariantCulture)}");
        if (scale != null) Exec(db, $"SET VARIABLE scale = {scale.Value.ToString(CultureInfo.InvariantCulture)}");
        if (queries.Macros != null)
            try { Exec(db, queries.Macros); }
            catch (DuckDBException ex) { throw new SampleDataException($"{queries.MacrosFile}: {FirstLine(ex.Message)}", ex); }

        var byName = tables.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var q in queries.Queries.Where(q => !byName.ContainsKey(q.Name)))
            throw new SampleDataException($"{q.File} is a query for `{q.Name}`, which is not a table the project declares.");

        var loaded = new List<LoadedTable>();
        foreach (var file in Order(queries, only))
        {
            var shape = byName[file.Name];
            var (schema, table) = Split(file.Name);
            try
            {
                var described = Describe(db, file.Sql);
                var declared = shape.Columns.Select(c => c.Name).ToList();
                var missing = declared.Where(d => !described.Contains(d, StringComparer.OrdinalIgnoreCase)).ToList();
                var extra = described.Where(d => !declared.Contains(d, StringComparer.OrdinalIgnoreCase)).ToList();
                if (missing.Count > 0 || extra.Count > 0)
                    throw new SampleDataException($"{file.File} returns {(missing.Count > 0 ? "no column " + string.Join(", ", missing) : "")}{(missing.Count > 0 && extra.Count > 0 ? " and " : "")}{(extra.Count > 0 ? "the undeclared column " + string.Join(", ", extra) : "")}; a query in {queries.Folder}/ returns exactly the columns of its table.");
                Create(db, shape);
                Exec(db, $"INSERT INTO {Q(schema)}.{Q(table)} SELECT {string.Join(", ", shape.Columns.Select(c => $"CAST({Q(c.Name)} AS {c.Type.Trim()})"))} FROM ({file.Sql.Trim().TrimEnd(';').TrimEnd()}) AS table_query");
            }
            catch (DuckDBException ex) { throw new SampleDataException($"{file.File}: {FirstLine(ex.Message)}", ex); }
            using var count = db.CreateCommand();
            count.CommandText = $"SELECT COUNT(*) FROM {Q(schema)}.{Q(table)}";
            loaded.Add(new LoadedTable(file.Name, file.File, Convert.ToInt64(count.ExecuteScalar(), CultureInfo.InvariantCulture)));
        }
        return loaded;
    }

    /// <summary>
    /// Creates a fresh DuckDB file at <paramref name="path"/> and runs the queries into it, under <see cref="LockedSettings"/>, so no query reads files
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
            foreach (var setting in LockedSettings) Exec(db, setting);
            return Load(db, tables, queries, null, seed, scale);
        }
        catch { foreach (var f in new[] { path, path + ".wal" }) if (File.Exists(f)) File.Delete(f); throw; }
    }

    /// <summary>The queries to run, each after the queries whose tables it names. A cycle is an error naming a table on it.</summary>
    /// <param name="only">These tables and what they read; every query when null.</param>
    public static IReadOnlyList<TableQuery> Order(TableQuerySet queries, IReadOnlyCollection<string>? only)
    {
        var all = queries.Queries.ToList();
        var dependsOn = all.ToDictionary(s => s.Name, s => all.Where(o => o != s && Mentions(s.Sql, o.Name)).Select(o => o.Name).ToList(), StringComparer.OrdinalIgnoreCase);
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Want(string name) { if (wanted.Add(name)) foreach (var d in dependsOn[name]) Want(d); }
        foreach (var s in all.Where(s => only == null || only.Contains(s.Name, StringComparer.OrdinalIgnoreCase))) Want(s.Name);

        var ordered = new List<TableQuery>();
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);       // 1 visiting, 2 done
        void Visit(TableQuery s)
        {
            if (state.GetValueOrDefault(s.Name) == 2) return;
            if (state.GetValueOrDefault(s.Name) == 1) throw new SampleDataException($"the queries in {queries.Folder}/ read each other in a cycle through `{s.Name}`.");
            state[s.Name] = 1;
            foreach (var d in dependsOn[s.Name]) Visit(all.First(x => string.Equals(x.Name, d, StringComparison.OrdinalIgnoreCase)));
            state[s.Name] = 2;
            ordered.Add(s);
        }
        foreach (var s in all.Where(s => wanted.Contains(s.Name))) Visit(s);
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
