using DuckDB.NET.Data;

namespace DbDataKit.SampleData;

/// <summary>
/// The tables of a set of queries, run in an in-memory DuckDB under <see cref="TableQueryRunner.SettingsFor"/> and kept open so the rows can be read
/// in batches and sent somewhere else (a SQL Server or PostgreSQL table). <see cref="Tables"/> are in the order the queries ran, which is an order they
/// can be created and loaded in: a table comes after the tables its query read.
/// </summary>
public sealed class TableQueryData : IDisposable
{
    private readonly DuckDBConnection db;

    /// <summary>The tables filled, in the order they ran.</summary>
    public IReadOnlyList<LoadedTable> Tables { get; }

    private TableQueryData(DuckDBConnection db, IReadOnlyList<LoadedTable> tables) { this.db = db; Tables = tables; }

    /// <summary>The database the tables are in, for checks of their rows.</summary>
    internal DuckDBConnection Connection => db;

    /// <summary>Runs every query of <paramref name="queries"/> into a new in-memory database.</summary>
    public static TableQueryData Run(IReadOnlyList<TableShape> tables, TableQuerySet queries, int seed, int? scale)
    {
        var db = new DuckDBConnection("DataSource=:memory:");
        db.Open();
        try
        {
            foreach (var setting in TableQueryRunner.SettingsFor(queries)) TableQueryRunner.Exec(db, setting);
            return new TableQueryData(db, TableQueryRunner.Load(db, tables, queries, null, seed, scale));
        }
        catch { db.Dispose(); throw; }
    }

    /// <summary>
    /// The rows of a table, in a fixed order (by every column), as batches of at most <paramref name="rowsPerBatch"/> rows; each row has a value per
    /// column of <paramref name="columns"/>, null for NULL.
    /// </summary>
    public IEnumerable<IReadOnlyList<object?[]>> Batches(string table, IReadOnlyList<string> columns, int rowsPerBatch)
    {
        var (schema, name) = TableQueryRunner.Split(table);
        using var cmd = db.CreateCommand();
        var list = string.Join(", ", columns.Select(TableQueryRunner.Q));
        cmd.CommandText = $"SELECT {list} FROM {TableQueryRunner.Q(schema)}.{TableQueryRunner.Q(name)} ORDER BY {list}";
        using var reader = cmd.ExecuteReader();
        var batch = new List<object?[]>(rowsPerBatch);
        while (reader.Read())
        {
            var row = new object?[columns.Count];
            for (var i = 0; i < row.Length; i++) row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            batch.Add(row);
            if (batch.Count == rowsPerBatch) { yield return batch; batch = new List<object?[]>(rowsPerBatch); }
        }
        if (batch.Count > 0) yield return batch;
    }

    public void Dispose() => db.Dispose();
}
