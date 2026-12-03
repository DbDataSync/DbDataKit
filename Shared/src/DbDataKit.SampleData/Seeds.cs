using System.Globalization;
using System.Text.RegularExpressions;
using DuckDB.NET.Data;

namespace DbDataKit.SampleData;

/// <summary>A table a seed fills: its name, the seed's file, the table's shape in the model and how many rows the seed returned.</summary>
public sealed record SeedTable(string Name, string File, TableShape Shape, long Rows);

/// <summary>
/// The rows of a project's seeds, run in an in-memory DuckDB and kept open so they can be loaded into a target (<see cref="SeedTarget"/>).
/// <see cref="Tables"/> are in the order the seeds ran: a table comes after the tables its query reads.
/// </summary>
public sealed class SeedData : IDisposable
{
    internal TableQueryData Data { get; }

    /// <summary>The tables the seeds fill, in the order they ran.</summary>
    public IReadOnlyList<SeedTable> Tables { get; }

    private readonly bool _owns;

    internal SeedData(TableQueryData data, IReadOnlyList<SeedTable> tables, bool owns = true) { Data = data; Tables = tables; _owns = owns; }

    /// <summary>
    /// The same rows with only the tables <paramref name="keep"/> takes, for a load into one target of a project whose seeds fill tables on
    /// several. The view shares this one's rows: disposing it leaves them open, and it is not used after this one is disposed.
    /// </summary>
    public SeedData Only(Func<SeedTable, bool> keep) => new(Data, [.. Tables.Where(keep)], owns: false);

    /// <summary>The rows of a seed's table in a fixed order (by every column), as batches; each row has a value per column of its shape, null for NULL.</summary>
    public IEnumerable<IReadOnlyList<object?[]>> Batches(SeedTable table, int rowsPerBatch) =>
        Data.Batches(table.Name, table.Shape.Columns.Select(c => c.Name).ToList(), rowsPerBatch);

    public void Dispose() { if (_owns) Data.Dispose(); }
}

/// <summary>
/// A project's seeds: the real rows of reference tables (country codes, units, a status list) kept in <c>seeds/</c> in the layout of sample data
/// (<c>seeds/&lt;schema&gt;/&lt;table&gt;.sql</c> or <c>.yaml</c>, <c>seeds/macros.sql</c>, data files under <c>seeds/files/</c>) and loaded into a
/// target so that it holds exactly those rows (<see cref="SeedTarget"/>). A seed supplies rows only: the table's columns, types and key come from
/// the project's model.
/// </summary>
public static class Seeds
{
    /// <summary>The folder of a project's seeds.</summary>
    public const string Folder = "seeds";

    /// <summary>
    /// The seeds of the project at <paramref name="projectRoot"/>, read as <see cref="TableQueryLoader.Load"/> reads a folder (warnings included). The
    /// seeds' delete guards, <see cref="SeedGuards.File"/>, are no seed and are left out.
    /// </summary>
    public static TableQuerySet Load(string projectRoot)
    {
        var set = TableQueryLoader.Load(projectRoot, Folder);
        return set with { Tables = [.. set.Tables.Where(t => t.File != SeedGuards.File)] };
    }

    private static readonly Regex ReadsSeedOrScale = new(@"getvariable\s*\(\s*'(seed|scale)'\s*\)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex HintsKey = new(@"^hints\s*:", RegexOptions.Multiline | RegexOptions.CultureInvariant);

    /// <summary>
    /// Refuses, naming the file, what a seed may not be: a query or macros that read the variable <c>seed</c> or <c>scale</c> (a seed's rows are
    /// the same on every deploy; generated rows belong in <c>samples/</c>), a table file with <c>hints:</c> (a seed is its rows only), a seed for a
    /// table the model does not declare, and a seed for a table with no key (the target is matched by key).
    /// </summary>
    /// <param name="tables">The tables of the project's model.</param>
    public static void Check(TableQuerySet seeds, IReadOnlyList<TableShape> tables)
    {
        if (seeds.Macros != null && ReadsSeedOrScale.Match(StripComments(seeds.Macros)) is { Success: true } m)
            throw new SampleDataException(ReadsVariable(seeds.MacrosFile!, m.Groups[1].Value, seeds.Folder));
        foreach (var q in seeds.Queries)
            if (ReadsSeedOrScale.Match(StripComments(q.Sql)) is { Success: true } qm)
                throw new SampleDataException(ReadsVariable(q.File, qm.Groups[1].Value, seeds.Folder));
        foreach (var t in seeds.Tables)
            if (HintsKey.Match(t.Text) is { Success: true } hm)
                throw new SampleDataException($"{t.File}, line {LineOf(t.Text, hm.Index)}: a seed holds its rows only, so `hints:` is not read in {seeds.Folder}/; write every row under `rows:`, or move generated rows to {TableQueryLoader.SamplesFolder}/.");

        var byName = tables.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, file) in seeds.Queries.Select(q => (q.Name, q.File)).Concat(seeds.Tables.Select(t => (t.Name, t.File))))
        {
            if (!byName.TryGetValue(name, out var shape))
                throw new SampleDataException($"{file} is a seed for `{name}`, which is not a table of the project's model; a seed supplies the rows of a table the model declares, so declare the table or remove the file.");
            if (shape.Key.Count == 0)
                throw new SampleDataException($"{file} is a seed for `{name}`, which has no key in the model; a seed is loaded by key (new keys inserted, changed rows updated, missing keys deleted), so give the table a key.");
        }
    }

    /// <summary>
    /// Checks the seeds (<see cref="Check"/>), runs them into a new in-memory database under the run's settings (no extension, no file outside the
    /// seeds' folder), and checks each table's rows by key: a NULL in a key column and two rows with one key are refused, naming the file.
    /// A query that returns other columns than its table in the model is refused as <see cref="TableQueryRunner.Load"/> refuses it.
    /// </summary>
    public static SeedData Run(TableQuerySet seeds, IReadOnlyList<TableShape> tables)
    {
        Check(seeds, tables);
        var data = TableQueryData.Run(tables, seeds, 0, null);
        try
        {
            var byName = tables.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
            var seedTables = data.Tables.Select(t => new SeedTable(t.Name, t.File, byName[t.Name], t.Rows)).ToList();
            foreach (var t in seedTables) CheckKey(data.Connection, t);
            return new SeedData(data, seedTables);
        }
        catch { data.Dispose(); throw; }
    }

    private static void CheckKey(DuckDBConnection db, SeedTable t)
    {
        var (schema, name) = TableQueryRunner.Split(t.Name);
        var table = $"{TableQueryRunner.Q(schema)}.{TableQueryRunner.Q(name)}";
        foreach (var k in t.Shape.Key)
        {
            using var nulls = db.CreateCommand();
            nulls.CommandText = $"SELECT COUNT(*) FROM {table} WHERE {TableQueryRunner.Q(k)} IS NULL";
            var n = Convert.ToInt64(nulls.ExecuteScalar(), CultureInfo.InvariantCulture);
            if (n > 0)
                throw new SampleDataException($"{t.File} returns {n} row(s) with no value for the key column `{k}` of `{t.Name}`; every row of a seed has a key.");
        }
        var keys = string.Join(", ", t.Shape.Key.Select(TableQueryRunner.Q));
        using var dup = db.CreateCommand();
        dup.CommandText = $"SELECT {keys}, COUNT(*) FROM {table} GROUP BY {keys} HAVING COUNT(*) > 1 ORDER BY {keys} LIMIT 1";
        using var r = dup.ExecuteReader();
        if (!r.Read()) return;
        var key = string.Join(", ", t.Shape.Key.Select((k, i) => $"{k} = {Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture)}"));
        throw new SampleDataException($"{t.File} returns {Convert.ToInt64(r.GetValue(t.Shape.Key.Count), CultureInfo.InvariantCulture)} rows with the key {key} of `{t.Name}`; a seed has one row per key.");
    }

    private static string ReadsVariable(string file, string variable, string folder) =>
        $"{file} reads the variable `{variable.ToLowerInvariant()}`; a seed's rows are the same on every deploy, so a query in {folder}/ reads neither `seed` nor `scale`. Generated rows belong in {TableQueryLoader.SamplesFolder}/.";

    private static string StripComments(string sql) => Regex.Replace(Regex.Replace(sql, @"--[^\n]*", " "), @"/\*.*?\*/", " ", RegexOptions.Singleline);

    private static int LineOf(string text, int index) => 1 + text.Take(index).Count(c => c == '\n');
}
