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
/// One shop database on PostgreSQL into two targets, a warehouse and a reporting database, by one mapping read incrementally by watermark. Each pair of the source and a target
/// keeps its own position: a target that fails leaves the other's pass and position going, and catches up from its own position once it is back. A reader that discards the
/// changes behind a position (a logical slot that advances) is refused when the mapping runs, naming it.
/// Design: DbDataSync/docs/replication-concepts.md#one-source-into-several-targets
/// Needs PostgreSQL (<c>DBDATAKIT_TEST_POSTGRES</c>).
/// </summary>
[Trait("Category", "Integration")]
public sealed class FanOutPostgresTests : IAsyncLifetime
{
    private static readonly GitAuthor Author = new("Test", "test@example.com");
    private const string Replication = "shop";
    private const string Mapping = "orders";

    private readonly string _root = Directory.CreateTempSubdirectory("dbdatasync-fan-out-pg-").FullName;
    private readonly NpgsqlConnectionStringBuilder _server = new(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_POSTGRES") ?? TestEngines.Postgres.ConnectionString);
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..10];
    private string Shop => "fanout_shop_" + _suffix;
    private string Warehouse => "fanout_dw_" + _suffix;
    private string Reporting => "fanout_rep_" + _suffix;

    private ConfigRepository _config = null!;
    private TaskRunStore _runs = null!;
    private WorkQueueStore _queue = null!;
    private ChangeWatermarkStore _watermarks = null!;
    private LogWriter _logs = null!;
    private RunExecutor _executor = null!;

    public async ValueTask InitializeAsync()
    {
        Repository.Init(_root);
        foreach (var database in new[] { Shop, Warehouse, Reporting })
            await ExecuteAsync(null, $"CREATE DATABASE \"{database}\"");
        await ExecuteAsync(Shop, "CREATE SCHEMA pos", "CREATE TABLE pos.orders (id integer PRIMARY KEY, amount numeric(10,2) NOT NULL, ver integer NOT NULL)",
            "INSERT INTO pos.orders SELECT i, i * 1.25, i FROM generate_series(1, 20) AS i");
        await ExecuteAsync(Warehouse, "CREATE SCHEMA warehouse", "CREATE TABLE warehouse.orders (id integer PRIMARY KEY, amount numeric(10,2) NOT NULL)");
        // the reporting table has types of its own: its columns are read from its own catalog, not the warehouse's cached in the file
        await ExecuteAsync(Reporting, "CREATE TABLE public.orders (id bigint PRIMARY KEY, amount numeric(12,2) NOT NULL)");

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

        foreach (var (name, database) in new[] { ("shop", Shop), ("warehouse", Warehouse), ("reports", Reporting) })
            _config.SaveConnection(new ConnectionInput
            {
                Name = name, DriverType = DriverIds.Postgres, Host = _server.Host, Port = _server.Port, Database = database, AuthMode = AuthMode.SqlAuth,
                UserId = _server.Username, Password = _server.Password, Properties = new Dictionary<string, string> { ["SSL Mode"] = "Disable" },
            }, Author);
        SaveTask(new ReaderConfig { Kind = GenericDriverKinds.Watermark, Options = { ["watermarkColumn"] = "ver" } });

        var driver = new PostgresDriver();
        await using var shop = new NpgsqlConnection(ConnectionString(Shop));
        await shop.OpenAsync();
        var sourceColumns = await driver.ListColumnsAsync(shop, Shop, "pos", "orders", CancellationToken.None);
        await using var warehouse = new NpgsqlConnection(ConnectionString(Warehouse));
        await warehouse.OpenAsync();
        var targetColumns = await driver.ListColumnsAsync(warehouse, Warehouse, "warehouse", "orders", CancellationToken.None);
        _config.SaveTableMapping(Replication, new TableMappingConfig
        {
            Name = Mapping,
            Sources = [new SourceTableSpec { ConnectionName = "shop", Schema = "pos", Table = "orders" }],
            Targets =
            [
                new TableSpec { ConnectionName = "warehouse", Schema = "warehouse", Table = "orders" },
                new TableSpec { Name = "reporting", ConnectionName = "reports", Schema = "public", Table = "orders" },
            ],
            ColumnMappings = [new ColumnMapping { SourceColumn = "id", TargetColumn = "id" }, new ColumnMapping { SourceColumn = "amount", TargetColumn = "amount" }],
            SourceColumns = [.. sourceColumns.Select(c => new CachedColumn(c.Name, c.NativeType, c.IsNullable, c.IsPrimaryKey, c.IsIdentity))],
            TargetColumns = [.. targetColumns.Select(c => new CachedColumn(c.Name, c.NativeType, c.IsNullable, c.IsPrimaryKey, c.IsIdentity, c.KeyOrdinal))],
        }, Author);
    }

    public async ValueTask DisposeAsync()
    {
        _logs?.Dispose();
        NpgsqlConnection.ClearAllPools();
        foreach (var database in new[] { Shop, Warehouse, Reporting })
        {
            try { await ExecuteAsync(null, $"DROP DATABASE IF EXISTS \"{database}\" WITH (FORCE)"); }
            catch (NpgsqlException) { /* a test database left behind is untidy, not wrong: its name is unique to the run */ }
        }
        GitTempDirectory.DeleteRecursively(_root);
    }

    [Fact]
    public async Task One_shop_fills_two_targets_each_from_its_own_position_and_a_failing_target_does_not_stop_the_other()
    {
        var first = await PassAsync();
        Assert.True(first.Status == RunStatus.Succeeded, Said(first));
        Assert.Equal(("20", "20"), (await CountAsync(Warehouse, "warehouse.orders"), await CountAsync(Reporting, "public.orders")));
        Assert.Equal(("20", "20"), (Position("warehouse", "warehouse"), Position("reports", "public")));
        Assert.Equal("6.25", await ScalarAsync(Reporting, "SELECT amount::text FROM public.orders WHERE id = 5"));

        // the reporting table is away: its pass fails and names it, the warehouse's pass goes on and moves its position, and the reporting position stays
        await ExecuteAsync(Reporting, "ALTER TABLE public.orders RENAME TO orders_away");
        await ExecuteAsync(Shop, "INSERT INTO pos.orders SELECT i, 2.00, i FROM generate_series(21, 25) AS i", "UPDATE pos.orders SET amount = 99.00, ver = 26 WHERE id = 5");
        var second = await PassAsync();
        Assert.Equal(RunStatus.Failed, second.Status);
        Assert.Contains("the target 'reporting' failed", Said(second), StringComparison.Ordinal);
        Assert.Equal(("25", "99.00"), (await CountAsync(Warehouse, "warehouse.orders"), await ScalarAsync(Warehouse, "SELECT amount::text FROM warehouse.orders WHERE id = 5")));
        Assert.Equal(("26", "20"), (Position("warehouse", "warehouse"), Position("reports", "public")));

        // back again: the reporting pass reads from its own position and catches up
        await ExecuteAsync(Reporting, "ALTER TABLE public.orders_away RENAME TO orders");
        var third = await PassAsync();
        Assert.True(third.Status == RunStatus.Succeeded, Said(third));
        Assert.Equal(("25", "99.00"), (await CountAsync(Reporting, "public.orders"), await ScalarAsync(Reporting, "SELECT amount::text FROM public.orders WHERE id = 5")));
        Assert.Equal(("26", "26"), (Position("warehouse", "warehouse"), Position("reports", "public")));
    }

    [Fact]
    public async Task Adding_a_second_target_leaves_the_first_targets_position_as_it_was_and_loads_only_the_new_target()
    {
        var mapping = _config.LoadTableMapping(Replication, Mapping);
        var reporting = mapping.Targets[1];
        mapping.Targets.RemoveAt(1);
        _config.SaveTableMapping(Replication, mapping, Author);
        var alone = await PassAsync();
        Assert.True(alone.Status == RunStatus.Succeeded, Said(alone));
        Assert.Equal(("20", "20", null), (await CountAsync(Warehouse, "warehouse.orders"), Position("warehouse", "warehouse"), Position("reports", "public")));

        // a mark only a reload would overwrite: the warehouse's row 1 differs from the source's
        await ExecuteAsync(Warehouse, "UPDATE warehouse.orders SET amount = 0 WHERE id = 1");
        mapping = _config.LoadTableMapping(Replication, Mapping);
        mapping.Targets.Add(reporting);
        _config.SaveTableMapping(Replication, mapping, Author);
        await ExecuteAsync(Shop, "INSERT INTO pos.orders VALUES (21, 3.00, 21)");
        var both = await PassAsync();
        Assert.True(both.Status == RunStatus.Succeeded, Said(both));
        Assert.Equal(("21", "0.00"), (await CountAsync(Warehouse, "warehouse.orders"), await ScalarAsync(Warehouse, "SELECT amount::text FROM warehouse.orders WHERE id = 1")));
        Assert.Equal(("21", "1.25"), (await CountAsync(Reporting, "public.orders"), await ScalarAsync(Reporting, "SELECT amount::text FROM public.orders WHERE id = 1")));
        Assert.Equal(("21", "21"), (Position("warehouse", "warehouse"), Position("reports", "public")));
    }

    [Fact]
    public async Task A_logical_slot_that_advances_is_refused_when_the_mapping_of_two_targets_runs_naming_the_mapping()
    {
        // the mapping was saved with a reader that leaves the changes in place; the replication's reader is changed afterwards
        SaveTask(new ReaderConfig { Kind = PostgresDriverKinds.LogicalSlot, Options = { [PgLogicalSlotReader.AdvanceSlotOption] = "true" } });
        var pass = await PassAsync();
        Assert.Equal(RunStatus.Failed, pass.Status);
        Assert.Contains("Table mapping 'orders' writes into 2 targets and reads changes with 'PgLogicalSlot' with advanceSlot on", pass.ErrorSummary, StringComparison.Ordinal);
        Assert.Equal(("0", "0"), (await CountAsync(Warehouse, "warehouse.orders"), await CountAsync(Reporting, "public.orders")));
    }

    private void SaveTask(ReaderConfig reader) =>
        _config.SaveReplicationTask(new ReplicationTaskConfig
        {
            Name = Replication,
            Scheduling = new SchedulingConfig { Mode = ScheduleMode.Periodic },
            ChangeProcessing = new ChangeProcessingConfig
            {
                Reader = reader,
                Cache = new CacheConfig { Kind = PostgresDriverKinds.CopyStaging },
                Writer = new WriterConfig { Kind = GenericDriverKinds.ChangeApply },
            },
        }, Author);

    private async Task<TaskRunRecord> PassAsync()
    {
        var runId = _queue.Enqueue(Replication, RunKind.Primary, Mapping);
        await _executor.ExecuteWorkerAsync(Replication, WorkerLanes.Uniform(1), CancellationToken.None);
        return _runs.GetRun(runId)!;
    }

    private string Said(TaskRunRecord run) => $"the pass ended {run.Status}: {run.ErrorSummary} {run.ErrorDetail} " + string.Join(" | ", _logs.GetLogs(run.RunId).Select(e => e.Message));

    private string? Position(string targetConnection, string targetSchema)
    {
        var source = new SourceTableRef { ConnectionName = "shop", Database = Shop, Schema = "pos", Table = "orders" };
        var target = new TableRef { ConnectionName = targetConnection, Database = "", Schema = targetSchema, Table = "orders" };
        return _watermarks.GetWatermark(Replication, Mapping, WatermarkKey.ForPair(source, target, PostgresDialect.Instance));
    }

    private async Task<string> CountAsync(string database, string table) => await ScalarAsync(database, $"SELECT COUNT(*) FROM {table}");

    private async Task<string> ScalarAsync(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString(database));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToString(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture)!;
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
