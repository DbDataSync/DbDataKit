using System.Globalization;
using DbDataKit.Config.Git;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Core.Sql;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.Generic;
using DbDataKit.Sync.Drivers.Postgres;
using DbDataKit.Sync.Libraries;
using DbDataKit.Sync.State;
using DbDataKit.Sync.TestSupport;
using LibGit2Sharp;
using Npgsql;
using Xunit;

namespace DbDataKit.Sync.Engine.Tests;

/// <summary>
/// Build's fan-in template as a replication: two shop databases on PostgreSQL, <c>E01</c> with <c>pos.orders</c> and <c>W01</c> with <c>pos.orders_w</c>, 60 orders each, into
/// <c>warehouse.orders</c> of a third database, one mapping with both shops as its sources and <c>store_id</c> as its source column. An incremental pass by watermark keeps each
/// shop's own position, and a full reload replaces each shop's rows by its own scope, so rows of any other source stay.
/// Design: DbDataSync/docs/replication-concepts.md#many-sources-into-one-table
/// Needs PostgreSQL (<c>DBDATAKIT_TEST_POSTGRES</c>).
/// </summary>
[Trait("Category", "Integration")]
public sealed class FanInPostgresTests : IAsyncLifetime
{
    private static readonly GitAuthor Author = new("Test", "test@example.com");
    private const string Replication = "shops";
    private const string Mapping = "orders";

    private readonly string _root = Directory.CreateTempSubdirectory("dbdatasync-fan-in-pg-").FullName;
    private readonly NpgsqlConnectionStringBuilder _server = new(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_POSTGRES") ?? TestEngines.Postgres.ConnectionString);
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..10];
    private string East => "fanin_e01_" + _suffix;
    private string West => "fanin_w01_" + _suffix;
    private string Warehouse => "fanin_dw_" + _suffix;

    private ConfigRepository _config = null!;
    private TaskRunStore _runs = null!;
    private WorkQueueStore _queue = null!;
    private ChangeWatermarkStore _watermarks = null!;
    private LogWriter _logs = null!;
    private RunExecutor _executor = null!;

    public async ValueTask InitializeAsync()
    {
        Repository.Init(_root);
        foreach (var database in new[] { East, West, Warehouse })
            await ExecuteAsync(null, $"CREATE DATABASE \"{database}\"");
        // each shop names its table its own way
        foreach (var (database, table) in new[] { (East, "orders"), (West, "orders_w") })
        {
            await ExecuteAsync(database, "CREATE SCHEMA pos", $"CREATE TABLE pos.{table} (id integer PRIMARY KEY, amount numeric(10,2) NOT NULL, ver integer NOT NULL)");
            await ExecuteAsync(database, $"INSERT INTO pos.{table} SELECT i, i * 1.25, i FROM generate_series(1, 60) AS i");
        }
        await ExecuteAsync(Warehouse, "CREATE SCHEMA warehouse",
            "CREATE TABLE warehouse.orders (store_id varchar(10) NOT NULL, id integer NOT NULL, amount numeric(10,2) NOT NULL, PRIMARY KEY (store_id, id))");

        var secrets = SecretStore.ForProviders([new InMemorySecretProvider()]);
        var state = new StateDatabase(Path.Combine(_root, "state.db"));
        _runs = new TaskRunStore(state);
        _queue = new WorkQueueStore(state);
        _watermarks = new ChangeWatermarkStore(state);
        _logs = new LogWriter(state);
        var batches = new BulkLoadBatchStore(state);
        var drivers = new DriverRegistry();
        drivers.Register(new PostgresDriver());
        _config = new ConfigRepository(Path.Combine(_root, "config"), new GitCommitService(_root), secrets);
        _executor = new RunExecutor(
            _config, drivers, secrets, new LibraryRegistry(_root).LoadAll(), _root,
            new StoreRunnerState(_runs, _queue, new RunLockStore(state), _watermarks, new VerificationResultStore(state), _logs, batches,
                new RealInitialLoadEnqueuer(_config, _queue, batches)),
            new LocalRunnerConfig(_config, Author), Scripting.ForTests(_config, _root), Path.Combine(_root, "state.db"));

        foreach (var (name, database) in new[] { ("pos_e01", East), ("pos_w01", West), ("warehouse", Warehouse) })
            _config.SaveConnection(new ConnectionInput
            {
                Name = name, DriverType = DriverIds.Postgres, Host = _server.Host, Port = _server.Port, Database = database, AuthMode = AuthMode.SqlAuth,
                UserId = _server.Username, Password = _server.Password, Properties = new Dictionary<string, string> { ["SSL Mode"] = "Disable" },
            }, Author);
        _config.SaveReplicationTask(new ReplicationTaskConfig
        {
            Name = Replication,
            Scheduling = new SchedulingConfig { Mode = ScheduleMode.Periodic },
            ChangeProcessing = new ChangeProcessingConfig
            {
                Reader = new ReaderConfig { Kind = GenericDriverKinds.Watermark, Options = { ["watermarkColumn"] = "ver" } },
                Cache = new CacheConfig { Kind = PostgresDriverKinds.CopyStaging },
                Writer = new WriterConfig { Kind = GenericDriverKinds.ChangeApply },
            },
        }, Author);

        var driver = new PostgresDriver();
        await using var east = new NpgsqlConnection(ConnectionString(East));
        await east.OpenAsync();
        var sourceColumns = await driver.ListColumnsAsync(east, East, "pos", "orders", CancellationToken.None);
        await using var warehouse = new NpgsqlConnection(ConnectionString(Warehouse));
        await warehouse.OpenAsync();
        var targetColumns = await driver.ListColumnsAsync(warehouse, Warehouse, "warehouse", "orders", CancellationToken.None);
        _config.SaveTableMapping(Replication, new TableMappingConfig
        {
            Name = Mapping,
            Sources =
            [
                new SourceTableSpec { Name = "E01", ConnectionName = "pos_e01", Schema = "pos", Table = "orders" },
                new SourceTableSpec { Name = "W01", ConnectionName = "pos_w01", Schema = "pos", Table = "orders_w" },
            ],
            SourceColumn = new SourceColumnConfig { Name = "store_id", Type = "varchar(10)" },
            Targets = [new TableSpec { ConnectionName = "warehouse", Schema = "warehouse", Table = "orders" }],
            ColumnMappings = [new ColumnMapping { SourceColumn = "id", TargetColumn = "id" }, new ColumnMapping { SourceColumn = "amount", TargetColumn = "amount" }],
            SourceColumns = [.. sourceColumns.Select(c => new CachedColumn(c.Name, c.NativeType, c.IsNullable, c.IsPrimaryKey, c.IsIdentity))],
            TargetColumns = [.. targetColumns.Select(c => new CachedColumn(c.Name, c.NativeType, c.IsNullable, c.IsPrimaryKey, c.IsIdentity, c.KeyOrdinal))],
        }, Author);
    }

    public async ValueTask DisposeAsync()
    {
        _logs?.Dispose();
        NpgsqlConnection.ClearAllPools();
        foreach (var database in new[] { East, West, Warehouse })
        {
            try { await ExecuteAsync(null, $"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)"); }
            catch (NpgsqlException) { /* a test database left behind is untidy, not wrong: its name is unique to the run */ }
        }
        GitTempDirectory.DeleteRecursively(_root);
    }

    [Fact]
    public async Task Two_shops_fill_one_table_each_with_its_own_position_and_a_reload_of_a_shop_replaces_only_its_rows()
    {
        await PassAsync(RunKind.Primary);
        Assert.Equal(["E01|60", "W01|60"], await CountsAsync());
        Assert.Equal(("60", "60"), (Position(East, "orders"), Position(West, "orders_w")));

        // new orders at E01 with a higher version than anything at W01, and a change at W01 below it: W01's own position still sees it
        await ExecuteAsync(East, "INSERT INTO pos.orders SELECT i, 2.00, 40 + i FROM generate_series(61, 70) AS i");
        await ExecuteAsync(West, "UPDATE pos.orders_w SET amount = 99.00, ver = 61 WHERE id = 5");
        await PassAsync(RunKind.Primary);
        Assert.Equal(["E01|70", "W01|60"], await CountsAsync());
        Assert.Equal(["99.00"], await RowsAsync("SELECT amount::text FROM warehouse.orders WHERE store_id = 'W01' AND id = 5"));
        Assert.Equal(("110", "61"), (Position(East, "orders"), Position(West, "orders_w")));

        // a row of another source, then a full reload: each shop replaces its own rows, W01's deleted orders go, and the other rows stay
        await ExecuteAsync(Warehouse, "INSERT INTO warehouse.orders VALUES ('N01', 1, 7.00)");
        await ExecuteAsync(West, "DELETE FROM pos.orders_w WHERE id > 50");
        await PassAsync(RunKind.BulkLoad);
        Assert.Equal(["E01|70", "N01|1", "W01|50"], await CountsAsync());
        Assert.Equal(("110", "61"), (Position(East, "orders"), Position(West, "orders_w")));
    }

    private async Task PassAsync(RunKind kind)
    {
        _ = kind == RunKind.BulkLoad
            ? _queue.Enqueue(Replication, kind, Mapping, new FullSegment().Describe(), SegmentSerializer.Serialize(new FullSegment()),
                new WorkItemKinds(GenericDriverKinds.BatchReload, PostgresDriverKinds.CopyStaging, GenericDriverKinds.DeleteInsert))
            : _queue.Enqueue(Replication, kind, Mapping);
        await _executor.ExecuteWorkerAsync(Replication, WorkerLanes.Uniform(1), CancellationToken.None);
        // a first pass with no position may queue the initial load; it runs in the same drain
        foreach (var run in _runs.GetMappingRunHistory(Replication, RunKind.Primary, Mapping).Concat(_runs.GetMappingRunHistory(Replication, RunKind.BulkLoad, Mapping)))
            if (run.Status != RunStatus.Succeeded)
                throw new Xunit.Sdk.XunitException($"the {run.RunKind} pass ended {run.Status}: {run.ErrorSummary}. Its log: " + string.Join(" | ", _logs.GetLogs(run.RunId).Select(e => e.Message)));
    }

    private string? Position(string database, string table) =>
        _watermarks.GetWatermark(Replication, Mapping, WatermarkKey.ForPair(new SourceTableRef
        {
            ConnectionName = database == East ? "pos_e01" : "pos_w01", Database = database, Schema = "pos", Table = table,
        }, new TableRef { ConnectionName = "warehouse", Database = "", Schema = "warehouse", Table = "orders" }, PostgresDialect.Instance));

    private Task<List<string>> CountsAsync() => RowsAsync("SELECT store_id || '|' || COUNT(*) FROM warehouse.orders GROUP BY store_id ORDER BY store_id");

    private async Task<List<string>> RowsAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString(Warehouse));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var rows = new List<string>();
        while (await reader.ReadAsync()) rows.Add(Convert.ToString(reader.GetValue(0), CultureInfo.InvariantCulture)!);
        return rows;
    }

    private string ConnectionString(string? database) => new NpgsqlConnectionStringBuilder(_server.ConnectionString) { Database = database ?? _server.Database }.ConnectionString;

    private async Task ExecuteAsync(string? database, params string[] statements)
    {
        await using var connection = new NpgsqlConnection(ConnectionString(database));
        await connection.OpenAsync();
        foreach (var sql in statements)
        {
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync();
        }
    }
}
