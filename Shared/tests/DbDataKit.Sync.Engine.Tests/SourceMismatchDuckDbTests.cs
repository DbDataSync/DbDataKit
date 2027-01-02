using DbDataKit.Config.Git;
using DbDataKit.Runner;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.DuckDb;
using DbDataKit.Sync.Drivers.Generic;
using DbDataKit.Sync.Engine.Runner;
using DbDataKit.Sync.Libraries;
using DbDataKit.Sync.Provisioning;
using DbDataKit.Sync.State;
using DuckDB.NET.Data;
using LibGit2Sharp;

namespace DbDataKit.Sync.Engine.Tests;

/// <summary>
/// Two sources into one table where one database lacks mapped columns, on DuckDB files with no server: <c>onMismatch: fail</c> stops the run naming the source and the column, <c>skip</c> leaves
/// that source out with a warning, and a column's default fills it. The preflight says the same.
/// Design: DbDataSync/docs/replication-concepts.md#a-source-that-does-not-match
/// </summary>
public sealed class SourceMismatchDuckDbTests : IDisposable
{
    private static readonly GitAuthor Author = new("Test", "test@example.com");

    private readonly string _root = Directory.CreateTempSubdirectory("dbdatasync-mismatch-").FullName;
    private readonly ConfigRepository _config;
    private readonly TaskRunStore _runs;
    private readonly WorkQueueStore _queue;
    private readonly LogWriter _logs;
    private readonly RunExecutor _executor;
    private readonly DriverRegistry _drivers = new();

    private string East => Path.Combine(_root, "east.duckdb");
    private string West => Path.Combine(_root, "west.duckdb");
    private string Warehouse => Path.Combine(_root, "warehouse.duckdb");

    public SourceMismatchDuckDbTests()
    {
        Repository.Init(_root);
        var secrets = SecretStore.ForProviders([new InMemorySecretProvider()]);
        _config = new ConfigRepository(Path.Combine(_root, "config"), new GitCommitService(_root), secrets);
        var state = new StateDatabase(Path.Combine(_root, "state.db"));
        _runs = new TaskRunStore(state);
        _queue = new WorkQueueStore(state);
        _logs = new LogWriter(state);
        _drivers.Register(new DuckDbDriver());
        _executor = new RunExecutor(
            _config, _drivers, secrets, new LibraryRegistry(_root).LoadAll(), _root,
            new StoreRunnerState(_runs, _queue, new RunLockStore(state), new ChangeWatermarkStore(state), new VerificationResultStore(state), _logs, new BulkLoadBatchStore(state)),
            new LocalRunnerConfig(_config, Author),
            Scripting.ForTests(_config, _root),
            Path.Combine(_root, "state.db"));
    }

    public void Dispose()
    {
        _logs.Dispose();
        GitTempDirectory.DeleteRecursively(_root);
    }

    [Fact]
    public async Task A_source_that_lacks_a_column_stops_the_run_naming_it_and_the_sources_after_it_are_not_read()
    {
        await SeedAsync();
        await SaveAsync(onMismatch: null);

        var run = await PassAsync();

        Assert.Equal(RunStatus.Failed, run.Status);
        Assert.Contains("the source 'store_west' does not match: main.pos_orders lacks the column 'region'", run.ErrorSummary);
        // the sources run in order: east was written before west stopped the run, and north, listed after west, was not read
        Assert.Equal(["store_east|1|10.00|N"], await RowsAsync());
    }

    [Fact]
    public async Task With_skip_the_source_is_left_out_with_a_warning_and_the_others_go_on()
    {
        await SeedAsync();
        await SaveAsync(onMismatch: "skip");

        var run = await PassAsync();

        Assert.True(run.Status == RunStatus.Succeeded, Said(run));
        Assert.Contains(_logs.GetLogs(run.RunId), e => e.Level == LogSeverity.Warning
            && e.Message.Contains("the source 'store_west' is left out: main.pos_orders lacks the column 'region' (onMismatch: skip)", StringComparison.Ordinal));
        Assert.Equal(["store_east|1|10.00|N", "store_north|3|3.00|S"], await RowsAsync());
    }

    [Theory]
    [InlineData("unknown", false, "unknown")]
    [InlineData(null, true, "NULL")]
    public async Task With_a_default_the_source_is_loaded_with_it(string? value, bool isNull, string written)
    {
        await SeedAsync();
        await SaveAsync(onMismatch: null, region: c => { c.Default = value; c.DefaultNull = isNull; });

        var run = await PassAsync();

        Assert.True(run.Status == RunStatus.Succeeded, Said(run));
        Assert.Equal(["store_east|1|10.00|N", "store_north|3|3.00|S", $"store_west|2|2.00|{written}"], await RowsAsync());
    }

    [Fact]
    public async Task A_table_that_is_not_there_is_a_source_that_does_not_match()
    {
        await SeedAsync();
        await ExecuteAsync(West, "DROP TABLE pos_orders;");
        await SaveAsync(onMismatch: "skip");

        var run = await PassAsync();

        Assert.True(run.Status == RunStatus.Succeeded, Said(run));
        Assert.Contains(_logs.GetLogs(run.RunId), e => e.Message.Contains("the table main.pos_orders is not there", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_preflight_reports_the_same_three_ways()
    {
        await SeedAsync();
        await SaveAsync(onMismatch: null);
        var found = await PreflightAsync();
        Assert.True(found.Count(f => f.Severity == Preflight.Error) == 1, string.Join(" | ", found.Select(f => $"{f.Severity}: {f.Message}")));
        var error = found.Single(f => f.Severity == Preflight.Error);
        Assert.Contains("The source 'store_west' of the mapping 'orders' does not match: west.main.pos_orders lacks the column 'region'.", error.Message);

        await SaveAsync(onMismatch: "skip");
        var skipped = await PreflightAsync();
        Assert.DoesNotContain(skipped, f => f.Severity == Preflight.Error);
        Assert.Contains(skipped, f => f.Severity == Preflight.Warning && f.Message.Contains("The source 'store_west' is left out of each run", StringComparison.Ordinal));

        await SaveAsync(onMismatch: null, region: c => c.Default = "unknown");
        var filled = await PreflightAsync();
        Assert.DoesNotContain(filled, f => f.Severity == Preflight.Error);
        Assert.Contains(filled, f => f.Message.Contains("lacks columns the mapping copies; they are filled: 'region' with 'unknown'", StringComparison.Ordinal));
    }

    private async Task<IReadOnlyList<PreflightFinding>> PreflightAsync()
    {
        var connections = new DuckDbConnections(_config, _drivers);
        var provisioner = new MappingProvisioner(_config, connections, new NothingAfterApply(), new MappingColumnReader(new DriverColumns(connections)), _drivers);
        var parts = await new SetPreflight(_config, connections, provisioner).CheckAsync("stores", CancellationToken.None);
        return [.. parts.SelectMany(p => p.Findings)];
    }

    private async Task SeedAsync()
    {
        await ExecuteAsync(East, "CREATE TABLE IF NOT EXISTS orders (id INTEGER PRIMARY KEY, amount DECIMAL(10,2), region VARCHAR);", "INSERT INTO orders VALUES (1, 10.00, 'N');");
        await ExecuteAsync(West, "CREATE TABLE IF NOT EXISTS pos_orders (id INTEGER PRIMARY KEY, amount DECIMAL(10,2));", "INSERT INTO pos_orders VALUES (2, 2.00);");
        await ExecuteAsync(Path.Combine(_root, "north.duckdb"), "CREATE TABLE IF NOT EXISTS north_orders (id INTEGER PRIMARY KEY, amount DECIMAL(10,2), region VARCHAR);", "INSERT INTO north_orders VALUES (3, 3.00, 'S');");
        await ExecuteAsync(Warehouse, "CREATE TABLE IF NOT EXISTS orders (store_id VARCHAR(20) NOT NULL, id INTEGER NOT NULL, amount DECIMAL(10,2), region VARCHAR, PRIMARY KEY (store_id, id));");
    }

    private async Task<TaskRunRecord> PassAsync()
    {
        var runId = _queue.Enqueue("stores", RunKind.Primary, "orders");
        await _executor.ExecuteWorkerAsync("stores", WorkerLanes.Uniform(1), CancellationToken.None);
        return _runs.GetRun(runId)!;
    }

    private string Said(TaskRunRecord run) => $"the pass ended {run.Status}: {run.ErrorSummary} {run.ErrorDetail} " + string.Join(" | ", _logs.GetLogs(run.RunId).Select(e => e.Message));

    private async Task SaveAsync(string? onMismatch, Action<ColumnMapping>? region = null)
    {
        foreach (var (name, file) in new[] { ("east", East), ("west", West), ("north", Path.Combine(_root, "north.duckdb")), ("warehouse", Warehouse) })
            _config.SaveConnection(new ConnectionInput { Name = name, DriverType = DriverIds.DuckDb, AuthMode = AuthMode.None, ConnectionString = file }, Author);
        _config.SaveReplicationTask(new ReplicationTaskConfig
        {
            Name = "stores",
            Scheduling = new SchedulingConfig { Mode = ScheduleMode.Periodic },
            ChangeProcessing = new ChangeProcessingConfig
            {
                Reader = new ReaderConfig { Kind = GenericDriverKinds.BatchReload },
                Cache = new CacheConfig { Kind = GenericDriverKinds.StagingTable },
                Writer = new WriterConfig { Kind = GenericDriverKinds.DeleteInsert },
            },
        }, Author);

        var columns = await new DuckDbColumnsOf(Warehouse).ReadAsync();
        var regionColumn = new ColumnMapping { SourceColumn = "region", TargetColumn = "region" };
        region?.Invoke(regionColumn);
        SourceTableSpec[] sources =
        [
            new SourceTableSpec { Name = "store_east", ConnectionName = "east", Database = "east", Schema = "main", Table = "orders" },
            new SourceTableSpec { Name = "store_west", ConnectionName = "west", Database = "west", Schema = "main", Table = "pos_orders" },
            new SourceTableSpec { Name = "store_north", ConnectionName = "north", Database = "north", Schema = "main", Table = "north_orders" },
        ];
        _config.SaveTableMapping("stores", new TableMappingConfig
        {
            Name = "orders",
            Sources = [.. sources],
            Targets = [new TableSpec { ConnectionName = "warehouse", Database = "warehouse", Schema = "main", Table = "orders" }],
            SourceColumn = new SourceColumnConfig { Name = "store_id", Type = "VARCHAR(20)" },
            OnMismatch = onMismatch,
            ColumnMappings =
            [
                new ColumnMapping { SourceColumn = "id", TargetColumn = "id" },
                new ColumnMapping { SourceColumn = "amount", TargetColumn = "amount" },
                regionColumn,
            ],
            SourceColumns = [new CachedColumn("id", "INTEGER", false, true, false, 1), new CachedColumn("amount", "DECIMAL(10,2)", true, false, false), new CachedColumn("region", "VARCHAR", true, false, false)],
            TargetColumns = columns,
        }, Author);
    }

    private static async Task ExecuteAsync(string file, params string[] statements)
    {
        await using var connection = new DuckDBConnection($"Data Source={file}");
        await connection.OpenAsync();
        foreach (var statement in statements)
        {
            await using var command = connection.CreateCommand();
            command.CommandText = statement;
            await command.ExecuteNonQueryAsync();
        }
    }

    private async Task<List<string>> RowsAsync()
    {
        await using var connection = new DuckDBConnection($"Data Source={Warehouse}");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT store_id, id, CAST(amount AS VARCHAR), COALESCE(region, 'NULL') FROM orders ORDER BY store_id, id";
        var rows = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            rows.Add($"{reader.GetString(0)}|{reader.GetInt32(1)}|{reader.GetString(2)}|{reader.GetString(3)}");
        return rows;
    }

    /// <summary>The target's columns as the column cache holds them.</summary>
    private sealed class DuckDbColumnsOf(string file)
    {
        public async Task<List<CachedColumn>> ReadAsync()
        {
            var driver = new DuckDbDriver();
            await using var connection = new DuckDBConnection($"Data Source={file}");
            await connection.OpenAsync();
            var columns = await driver.ListColumnsAsync(connection, "warehouse", "main", "orders", CancellationToken.None);
            return [.. columns.Select(c => new CachedColumn(c.Name, c.NativeType, c.IsNullable, c.IsPrimaryKey, c.IsIdentity, c.KeyOrdinal))];
        }
    }

    private sealed class DuckDbConnections(ConfigRepository config, DriverRegistry drivers) : IConnectionFactory
    {
        public async Task<(System.Data.Common.DbConnection Connection, IDriver Driver)> OpenAsync(string connectionName, CredentialRole role, CancellationToken cancellationToken)
        {
            var connection = config.LoadConnection(connectionName);
            var driver = drivers.Get(connection.DriverType);
            var open = driver.CreateConnection(connection, null);
            await open.OpenAsync(cancellationToken);
            return (open, driver);
        }
    }

    private sealed class DriverColumns(IConnectionFactory connections) : IColumnCatalog
    {
        public async Task<IReadOnlyList<ColumnMetadata>> ListColumnsAsync(string connectionName, string database, string schema, string table, CancellationToken cancellationToken)
        {
            var (connection, driver) = await connections.OpenAsync(connectionName, cancellationToken);
            await using (connection)
                return await driver.ListColumnsAsync(connection, database, schema, table, cancellationToken);
        }
    }
}
