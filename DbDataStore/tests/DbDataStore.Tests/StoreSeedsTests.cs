using DbDataKit.DataModel;
using DbDataKit.DataModel.Storage;
using DbDataKit.Jobs;
using DbDataKit.Jobs.Api;
using DbDataStore.Runtime;
using DuckDB.NET.Data;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataStore.Tests;

/// <summary>A Store model's seeds loaded into its tables by the runtime's loader (<see cref="StoreSeeds"/>), on an in-memory DuckDB whose tables are shaped as the Store's: the attributes and the version column.</summary>
public sealed class StoreSeedsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("store-seeds-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private const string ModelText = """
        schemaVersion: 2
        name: ref
        title: Reference
        storage: {connection: mdm}
        approval: {changes: none}
        entities:
          status:
            title: Status
            key: [code]
            attributes:
              code: {type: VARCHAR(10), required: true}
              label: {type: VARCHAR(100), required: true}
        """;

    private static DataModel Model()
    {
        var load = DataModelLoader.Load(ModelText.Replace("schemaVersion: 2", "schemaVersion: " + DataModelLoader.Version), "models/ref.yaml");
        return load.Model ?? throw new InvalidOperationException(string.Join(" ", load.Diagnostics));
    }

    private void Seed(string rows)
    {
        Directory.CreateDirectory(Path.Combine(_root, "seeds", "ref"));
        File.WriteAllText(Path.Combine(_root, "seeds", "ref", "status.yaml"), "columns: [code, label]\nrows:\n" + rows);
    }

    private static async Task<DuckDBConnection> TargetAsync()
    {
        var db = new DuckDBConnection("DataSource=:memory:");
        await db.OpenAsync();
        await using var cmd = db.CreateCommand();
        cmd.CommandText = $"CREATE SCHEMA ref; CREATE TABLE ref.status (code VARCHAR(10) NOT NULL PRIMARY KEY, label VARCHAR(100) NOT NULL, {ModelStorage.VersionColumn} BIGINT NOT NULL)";
        await cmd.ExecuteNonQueryAsync();
        return db;
    }

    private static async Task<List<string>> RowsAsync(DuckDBConnection db)
    {
        await using var cmd = db.CreateCommand();
        cmd.CommandText = $"SELECT code, label, {ModelStorage.VersionColumn} FROM ref.status ORDER BY code";
        await using var r = await cmd.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await r.ReadAsync()) rows.Add($"{r.GetString(0)}|{r.GetString(1)}|{r.GetInt64(2)}");
        return rows;
    }

    [Fact]
    public async Task A_second_version_inserts_updates_and_deletes_and_raises_the_version_of_a_changed_row_only()
    {
        await using var db = await TargetAsync();
        var loader = new StoreSeeds();

        Seed("  - [open, Open]\n  - [done, Done]\n  - [gone, Gone]\n");
        var first = await loader.LoadAsync(Model(), "ref", EngineNames.DuckDb, _root, db, dryRun: false, CancellationToken.None);
        Assert.Equal(["ref.status: +3 ~0 -0"], first.Select(c => $"{c.Table}: +{c.Inserted} ~{c.Updated} -{c.Deleted}"));
        Assert.Equal(["done|Done|1", "gone|Gone|1", "open|Open|1"], await RowsAsync(db));

        Seed("  - [open, Open]\n  - [done, Finished]\n  - [new, New]\n");
        var planned = await loader.LoadAsync(Model(), "ref", EngineNames.DuckDb, _root, db, dryRun: true, CancellationToken.None);
        Assert.Equal(["ref.status: +1 ~1 -1"], planned.Select(c => $"{c.Table}: +{c.Inserted} ~{c.Updated} -{c.Deleted}"));
        Assert.Equal(["done|Done|1", "gone|Gone|1", "open|Open|1"], await RowsAsync(db));

        var second = await loader.LoadAsync(Model(), "ref", EngineNames.DuckDb, _root, db, dryRun: false, CancellationToken.None);
        Assert.Equal(["ref.status: +1 ~1 -1"], second.Select(c => $"{c.Table}: +{c.Inserted} ~{c.Updated} -{c.Deleted}"));
        Assert.Equal(["done|Finished|2", "new|New|1", "open|Open|1"], await RowsAsync(db));
    }

    [Fact]
    public async Task A_seed_that_reads_scale_fails_the_deploy_naming_its_file()
    {
        await using var db = await TargetAsync();
        Directory.CreateDirectory(Path.Combine(_root, "seeds", "ref"));
        File.WriteAllText(Path.Combine(_root, "seeds", "ref", "status.sql"), "SELECT 'x' || i AS code, 'X' AS label FROM range(getvariable('scale')) t(i)");
        var ex = await Assert.ThrowsAsync<TaskFailureException>(() => new StoreSeeds().LoadAsync(Model(), "ref", EngineNames.DuckDb, _root, db, dryRun: false, CancellationToken.None));
        Assert.Contains("seeds/ref/status.sql", ex.Message);
    }
}
