using System.Globalization;
using DuckDB.NET.Data;
using static DbDataKit.SampleData.TableQueryRunner;

namespace DbDataKit.SampleData;

/// <summary>
/// Loads a table file into a DuckDB table: its fixed rows, each value cast to the column's type, and, when the file has hints, rows the generator
/// adds up to the run's count. Every value that does not cast, a NULL in a NOT NULL column and a key given twice is refused naming the file and the line.
/// </summary>
public static class TableRows
{
    /// <summary>The number of rows a table with hints gets when the run's <c>scale</c> variable is not set.</summary>
    public const int DefaultScale = 100;

    /// <summary>
    /// Inserts the fixed rows of <paramref name="file"/> into the existing table of <paramref name="shape"/>. Columns the file leaves out are NULL.
    /// Returns how many rows went in.
    /// </summary>
    public static long InsertFixed(DuckDBConnection db, TableShape shape, TableFile file)
    {
        var rows = file.Rows ?? [];
        if (rows.Count == 0) return 0;
        var (schema, table) = Split(shape.Name);
        var columns = file.Columns.Select(c => shape.Columns.First(s => string.Equals(s.Name, c.Name, StringComparison.OrdinalIgnoreCase))).ToList();

        // NOT NULL is checked here, where the line is known
        foreach (var row in rows)
            for (var i = 0; i < columns.Count; i++)
                if (row.Values[i] == null && !columns[i].Nullable)
                    throw new SampleDataException($"{file.File}, line {row.Line}: `{columns[i].Name}` is NOT NULL and the row gives it no value.");

        // the text goes into a staging table first, so a value that does not cast is found by its line before anything is inserted
        Exec(db, "DROP TABLE IF EXISTS __table_file_rows");
        Exec(db, $"CREATE TEMP TABLE __table_file_rows (__line INTEGER, {string.Join(", ", columns.Select((_, i) => $"v{i} VARCHAR"))})");
        for (var start = 0; start < rows.Count; start += 500)
            Exec(db, "INSERT INTO __table_file_rows VALUES " + string.Join(", ", rows.Skip(start).Take(500).Select(r =>
                "(" + r.Line.ToString(CultureInfo.InvariantCulture) + ", " + string.Join(", ", r.Values.Select(Literal)) + ")")));
        try
        {
            for (var i = 0; i < columns.Count; i++)
            {
                var bad = First(db, $"SELECT __line, v{i} FROM __table_file_rows WHERE v{i} IS NOT NULL AND TRY_CAST(v{i} AS {columns[i].Type.Trim()}) IS NULL ORDER BY __line LIMIT 1");
                if (bad != null)
                    throw new SampleDataException($"{file.File}, line {bad[0]}: `{bad[1]}` is not a value of `{columns[i].Name}` ({columns[i].Type.Trim()}).");
            }
            var casts = string.Join(", ", columns.Select((c, i) => $"CAST(v{i} AS {c.Type.Trim()})"));
            var keys = shape.Key.Select(k => columns.FindIndex(c => string.Equals(c.Name, k, StringComparison.OrdinalIgnoreCase))).ToList();
            if (keys.Count > 0 && keys.All(k => k >= 0))
            {
                var keyCasts = string.Join(", ", keys.Select(k => $"CAST(v{k} AS {columns[k].Type.Trim()})"));
                var twice = First(db, $"SELECT min(__line), max(__line) FROM __table_file_rows GROUP BY {keyCasts} HAVING count(*) > 1 ORDER BY 1 LIMIT 1");
                if (twice != null)
                    throw new SampleDataException($"{file.File}, lines {twice[0]} and {twice[1]}: the two rows have the same key ({string.Join(", ", shape.Key)}).");
            }
            Exec(db, $"INSERT INTO {Q(schema)}.{Q(table)} ({string.Join(", ", columns.Select(c => Q(c.Name)))}) SELECT {casts} FROM __table_file_rows ORDER BY __line");
        }
        finally { Exec(db, "DROP TABLE IF EXISTS __table_file_rows"); }
        return rows.Count;
    }

    /// <summary>
    /// Adds generated rows to the table of <paramref name="shape"/>, which already holds the file's fixed rows, until it has as many as the run asks
    /// for: <paramref name="count"/> rows, or with a <c>per_parent</c> hint as many as the parents' rows give. A generated row never repeats the key
    /// of a row already in the table. Returns how many rows were added.
    /// </summary>
    /// <param name="tables">The tables of the run; a <c>references</c> hint picks from the key of the one it names, which is filled first.</param>
    public static long TopUp(DuckDBConnection db, TableShape shape, TableFile file, int count, int seed, IReadOnlyList<TableShape> tables)
    {
        var hints = file.Hints ?? [];
        var (schema, table) = Split(shape.Name);
        var fixedRows = Convert.ToInt64(Scalar(db, $"SELECT COUNT(*) FROM {Q(schema)}.{Q(table)}"), CultureInfo.InvariantCulture);

        foreach (var h in hints)
        {
            var column = ColumnOf(shape, file, h);
            if (h.Values != null && !column.Nullable && h.Values.Any(v => v == null))
                throw new SampleDataException($"{file.File}, line {h.Line}: the values of `{h.Column}` hold a NULL, and the column is NOT NULL.");
            var bad = h.Values?.FirstOrDefault(v => v != null && Scalar(db, $"SELECT TRY_CAST({Literal(v)} AS {column.Type.Trim()}) IS NULL") is true);
            if (bad != null)
                throw new SampleDataException($"{file.File}, line {h.Line}: `{bad}` in the values of `{h.Column}` is not a value of its type ({column.Type.Trim()}).");
        }

        // the parents of each references hint, in a fixed order
        var parents = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var h in hints.Where(h => h.References != null))
            parents[h.Column] = ParentKeys(db, file, h, tables);

        var perParent = hints.FirstOrDefault(h => h.PerParent != null);
        List<int>? childOf = null;      // for each generated row, the index of its parent, when per_parent sets the count
        if (perParent != null)
        {
            var rng = new Random(Hash(shape.Name + "/" + perParent.Column, seed));
            childOf = [];
            for (var p = 0; p < parents[perParent.Column].Count; p++)
            {
                var n = rng.Next(perParent.PerParent!.Value.Min, perParent.PerParent.Value.Max + 1);
                for (var k = 0; k < n; k++) childOf.Add(p);
            }
            count = childOf.Count;
        }
        var wanted = count - fixedRows;
        if (wanted <= 0) return 0;

        // more candidates than wanted: a candidate whose key a fixed row already has is dropped
        var candidates = (int)Math.Min(int.MaxValue, wanted + fixedRows);
        var rows = SampleGenerator.Rows(shape, candidates, seed);
        foreach (var h in hints)
        {
            var c = shape.Columns.ToList().FindIndex(x => string.Equals(x.Name, h.Column, StringComparison.OrdinalIgnoreCase));
            var type = shape.Columns[c].Type.Trim();
            var rng = new Random(Hash(shape.Name + "/" + h.Column, seed));
            for (var i = 0; i < rows.Count; i++)
            {
                string? text;
                if (h.Values != null) text = h.Values[Pick(rng, h.Weights, h.Values.Count)];
                else
                {
                    var keys = parents[h.Column];
                    text = childOf != null && h == perParent ? keys[childOf[Math.Min(i, childOf.Count - 1)]] : keys[rng.Next(keys.Count)];
                }
                rows[i][c] = text == null ? "NULL" : $"CAST({Literal(text)} AS {type})";
            }
        }

        var columns = string.Join(", ", shape.Columns.Select(c => Q(c.Name)));
        Exec(db, "DROP TABLE IF EXISTS __table_file_generated");
        Exec(db, $"CREATE TEMP TABLE __table_file_generated (__i INTEGER, {string.Join(", ", shape.Columns.Select(c => $"{Q(c.Name)} {c.Type.Trim()}"))})");
        try
        {
            for (var start = 0; start < rows.Count; start += 200)
                Exec(db, "INSERT INTO __table_file_generated VALUES " + string.Join(", ", rows.Skip(start).Take(200).Select((r, i) =>
                    "(" + (start + i).ToString(CultureInfo.InvariantCulture) + ", " + string.Join(", ", r) + ")")));
            var target = $"{Q(schema)}.{Q(table)}";
            var keyed = shape.Key.Count > 0;
            var keyList = string.Join(", ", shape.Key.Select(k => "g." + Q(k)));
            var notTaken = keyed ? $"WHERE NOT EXISTS (SELECT 1 FROM {target} AS t WHERE {string.Join(" AND ", shape.Key.Select(k => $"t.{Q(k)} = g.{Q(k)}"))})" : "";
            var firstOfKey = keyed ? $"QUALIFY row_number() OVER (PARTITION BY {keyList} ORDER BY g.__i) = 1" : "";
            Exec(db, $"INSERT INTO {target} ({columns}) SELECT {string.Join(", ", shape.Columns.Select(c => "g." + Q(c.Name)))} FROM __table_file_generated AS g {notTaken} {firstOfKey} ORDER BY g.__i LIMIT {wanted.ToString(CultureInfo.InvariantCulture)}");
        }
        finally { Exec(db, "DROP TABLE IF EXISTS __table_file_generated"); }
        return Convert.ToInt64(Scalar(db, $"SELECT COUNT(*) FROM {Q(schema)}.{Q(table)}"), CultureInfo.InvariantCulture) - fixedRows;
    }

    /// <summary>The tables a table file's hints read: the tables its <c>references</c> name.</summary>
    public static IReadOnlyList<string> Reads(TableFile file) => (file.Hints ?? []).Where(h => h.References != null).Select(h => h.References!).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static ColumnShape ColumnOf(TableShape shape, TableFile file, ColumnHint h) =>
        shape.Columns.FirstOrDefault(c => string.Equals(c.Name, h.Column, StringComparison.OrdinalIgnoreCase))
        ?? throw new SampleDataException($"{file.File}, line {h.Line}: `{h.Column}` has hints and is not a column of `{shape.Name}`.");

    private static List<string> ParentKeys(DuckDBConnection db, TableFile file, ColumnHint h, IReadOnlyList<TableShape> tables)
    {
        var parent = tables.FirstOrDefault(t => string.Equals(t.Name, h.References, StringComparison.OrdinalIgnoreCase))
            ?? throw new SampleDataException($"{file.File}, line {h.Line}: `{h.Column}` references `{h.References}`, which is not a table the project declares.");
        if (parent.Key.Count != 1)
            throw new SampleDataException($"{file.File}, line {h.Line}: `{h.Column}` references `{parent.Name}`, which needs a key of one column for its rows to be referenced.");
        var (schema, table) = Split(parent.Name);
        var filled = Convert.ToInt64(Scalar(db, $"SELECT COUNT(*) FROM duckdb_tables() WHERE schema_name = {Literal(schema)} AND table_name = {Literal(table)}"), CultureInfo.InvariantCulture);
        if (filled == 0)
            throw new SampleDataException($"{file.File}, line {h.Line}: `{h.Column}` references `{parent.Name}`, which the run has not filled; give it a query or a table file.");
        var keys = new List<string>();
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"SELECT DISTINCT CAST({Q(parent.Key[0])} AS VARCHAR) AS k, {Q(parent.Key[0])} AS v FROM {Q(schema)}.{Q(table)} WHERE {Q(parent.Key[0])} IS NOT NULL ORDER BY v";
        using var r = cmd.ExecuteReader();
        while (r.Read()) keys.Add(r.GetString(0));
        if (keys.Count == 0)
            throw new SampleDataException($"{file.File}, line {h.Line}: `{h.Column}` references `{parent.Name}`, which has no rows.");
        return keys;
    }

    private static int Pick(Random rng, IReadOnlyList<double>? weights, int count)
    {
        if (weights == null) return rng.Next(count);
        var x = rng.NextDouble() * weights.Sum();
        for (var i = 0; i < weights.Count; i++) { x -= weights[i]; if (x < 0) return i; }
        return weights.Count - 1;
    }

    private static int Hash(string name, int seed)
    {
        // string.GetHashCode is randomized per process; this is not
        var h = 17;
        foreach (var ch in name) h = unchecked(h * 31 + ch);
        return unchecked(h * 31 + seed);
    }

    private static string Literal(string? text) => text == null ? "NULL" : "'" + text.Replace("'", "''") + "'";

    private static object? Scalar(DuckDBConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar();
    }

    private static string[]? First(DuckDBConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return Enumerable.Range(0, r.FieldCount).Select(i => r.IsDBNull(i) ? "" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture) ?? "").ToArray();
    }
}
