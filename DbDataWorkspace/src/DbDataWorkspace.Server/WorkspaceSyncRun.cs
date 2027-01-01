using System.Data.Common;
using System.Globalization;
using System.Text.Json.Nodes;
using DbDataKit.Authoring.Server;
using DbDataKit.Config.Git;
using DbDataKit.SampleData;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Core.Sql;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.DuckDb;
using DbDataKit.Sync.Drivers.Generic;
using DbDataKit.Sync.Engine;
using DbDataKit.Sync.Libraries;
using DbDataKit.Sync.Scripting;
using DbDataKit.Sync.State;
using DuckDB.NET.Data;
using LibGit2Sharp;
using StateDatabase = DbDataKit.Sync.State.StateDatabase;

namespace DbDataWorkspace.Server;

/// <summary>
/// Runs a replication of a sync draft on its sample source tables, with no live system: the tables are written into one DuckDB file, the replication is copied into a
/// temporary configuration whose source and target connections are DuckDB files, and Sync's engine (<see cref="RunExecutor"/>, its state in SQLite) runs each
/// mapping into the second file, whose rows are read back. The draft is only read.
/// <para>
/// The copy is built field by field: the table names, the column mappings, the source filter and the key. The filter and the column expressions are SQL, which
/// DuckDB runs as it runs a sample query: with external access off, so they reach no file or address outside the run's own two files. One DuckDB refuses is left
/// out and said so. The draft's C# scripts and hooks are never copied, because they would run in this process.
/// </para>
/// Design: Shared/src/DbDataKit.SampleData/README.md#sync-projects
/// </summary>
public static class WorkspaceSyncRun
{
    private const string Replication = "sample";
    private const string Source = "sample-source";
    private const string Target = "sample-target";
    private static readonly GitAuthor Author = new("DbDataWorkspace", "workspace@localhost");

    private sealed class TargetTable(string schema, string table, string connection)
    {
        public string Schema { get; } = schema;
        public string Table { get; } = table;
        public string Name => Schema + "." + Table;
        public string Connection { get; } = connection;
        public List<ColumnShape> Columns { get; } = [];
        public List<string> Key { get; set; } = [];
        public List<string> Mappings { get; } = [];
        public List<string> Notes { get; } = [];
        public List<string> Errors { get; } = [];
        public long Rows { get; set; }
        public List<object?[]> FirstRows { get; } = [];
    }

    private sealed record Plan(string Mapping, SyncSampleSource Source, TargetTable Target, List<ColumnMapping> Columns, string? Filter)
    {
        public string? Filter { get; set; } = Filter;
    }

    /// <summary>
    /// The target tables of <paramref name="replication"/> after a run on the sample rows in <paramref name="sourceFile"/> (made by <see cref="ModelSamples.Run"/> with
    /// <paramref name="sources"/> as its shapes): <c>[{table, connection, mappings, count, columns, rows, notes, errors}]</c>, each with its first <paramref name="limit"/> rows.
    /// A mapping that cannot run gives its table an error and the others still run. <paramref name="folder"/> is an empty folder the run may write in.
    /// </summary>
    public static async Task<JsonArray> RunAsync(
        string root, string replication, IReadOnlyList<SyncSampleSource> sources, string sourceFile, string folder, int limit, CancellationToken cancellationToken)
    {
        var secrets = SecretStore.ForProviders([]);
        var draft = ConfigRepository.ReadOnly(Path.Combine(root, "config"), secrets);
        var targetFile = Path.Combine(folder, "sample_target.duckdb");
        var tables = new List<TargetTable>();
        var plans = new List<Plan>();
        var task = draft.LoadReplicationTask(replication);
        var general = new List<string>();
        if (task.Scripts.Count > 0 || task.Hooks.Count > 0) general.Add("The replication's scripts and hooks are not run.");

        foreach (var (source, name) in sources.SelectMany(s => s.Mappings.Select(m => (Source: s, Name: m))).OrderBy(p => p.Name, StringComparer.Ordinal))
        {
            TableMappingConfig mapping;
            TableRef to;
            try
            {
                mapping = draft.LoadTableMapping(replication, name);
                if (mapping.Targets.Count != 1) { Failed($"{name}: a run on sample rows writes one target table, and the mapping names {mapping.Targets.Count}."); continue; }
                to = EndpointResolution.ResolveTarget(task, mapping.Targets[0]);
            }
            catch (Exception ex) when (ex is FileNotFoundException or ConfigValidationException or InvalidDataException or YamlDotNet.Core.YamlException)
            {
                // recovery: one mapping that does not load gives its own row an error, and the others still run
                Failed($"{name}: {ex.Message}");
                continue;
            }
            if (to.Table.Length == 0) { Failed($"{name}: the target names no table."); continue; }

            var table = tables.FirstOrDefault(t => t.Connection == to.ConnectionName && string.Equals(t.Name, to.Schema + "." + to.Table, StringComparison.OrdinalIgnoreCase));
            if (table is null) tables.Add(table = new TargetTable(to.Schema, to.Table, to.ConnectionName));
            table.Mappings.Add(name);
            foreach (var note in general.Where(g => !table.Notes.Contains(g))) table.Notes.Add(note);
            var columns = Columns(mapping, source, table);
            if (columns.Count == 0) { table.Errors.Add($"{name}: no column of {source.Name} is mapped to the target."); continue; }

            var sourceKey = mapping.PrimaryKey.Count > 0 ? mapping.PrimaryKey : source.Columns.Where(c => c.Key).Select(c => c.Name).ToList();
            var key = sourceKey.Select(k => columns.FirstOrDefault(c => string.Equals(c.SourceColumn, k, StringComparison.OrdinalIgnoreCase))?.TargetColumn).ToList();
            if (table.Mappings.Count == 1 && key.All(k => k is not null)) table.Key = [.. key.OfType<string>()];
            var writer = (mapping.WriterOverride ?? task.ChangeProcessing.Writer).Kind;
            if (writer is not (GenericDriverKinds.ChangeApply or GenericDriverKinds.DeleteInsert))
                table.Notes.Add($"{name}: the writer {writer} is not run; the rows are written as {(table.Key.Count > 0 ? "upserts on the key" : "a replacement of the table")}, with no history or deletion columns.");
            plans.Add(new Plan(name, source, table, columns, mapping.Sources[0].Filter));

            void Failed(string message)
            {
                var failed = new TargetTable("", name, "");
                failed.Mappings.Add(name);
                failed.Errors.Add(message);
                tables.Add(failed);
            }
        }

        if (plans.Count > 0)
        {
            await CheckExpressionsAsync(plans, sourceFile, cancellationToken);
            await CreateTargetsAsync(targetFile, tables.Where(t => plans.Any(p => p.Target == t)), cancellationToken);
            await RunMappingsAsync(plans, sourceFile, targetFile, folder, secrets, cancellationToken);
            await ReadAsync(targetFile, tables.Where(t => plans.Any(p => p.Target == t)), limit, cancellationToken);
        }

        return new JsonArray([.. tables.Select(t => (JsonNode?)new JsonObject
        {
            ["table"] = t.Schema.Length == 0 ? t.Table : t.Name,
            ["connection"] = t.Connection,
            ["mappings"] = new JsonArray([.. t.Mappings.Select(m => (JsonNode?)m)]),
            ["count"] = t.Rows,
            ["columns"] = new JsonArray([.. t.Columns.Select(c => (JsonNode?)new JsonObject { ["name"] = c.Name, ["type"] = c.Type, ["nullable"] = c.Nullable })]),
            ["rows"] = new JsonArray([.. t.FirstRows.Select(r => (JsonNode?)new JsonArray([.. r.Select(v => (JsonNode?)(v is null ? null : JsonValue.Create(ModelSamples.Text(v))))]))]),
            ["notes"] = new JsonArray([.. t.Notes.Select(n => (JsonNode?)n)]),
            ["errors"] = new JsonArray([.. t.Errors.Select(e => (JsonNode?)e)]),
        })]);
    }

    /// <summary>The columns of one mapping that the run copies, by name: every source column where the mapping lists none. Adds them to the target table and notes what is left out.</summary>
    private static List<ColumnMapping> Columns(TableMappingConfig mapping, SyncSampleSource source, TargetTable table)
    {
        var asked = mapping.ColumnMappings.Count > 0
            ? mapping.ColumnMappings
            : [.. source.Columns.Select(c => new ColumnMapping { SourceColumn = c.Name, TargetColumn = c.Name })];
        var columns = new List<ColumnMapping>();
        foreach (var asking in asked)
        {
            if (asking.Relationship is not null)
            {
                table.Notes.Add($"{mapping.Name}: the column {asking.TargetColumn} comes from the relationship {asking.Relationship}, which has no sample rows, and is left out.");
                continue;
            }
            var read = source.Columns.FirstOrDefault(c => string.Equals(c.Name, asking.SourceColumn, StringComparison.OrdinalIgnoreCase));
            if (read is null)
            {
                table.Errors.Add($"{mapping.Name}: the source column {asking.SourceColumn} is not in {source.Name}.");
                continue;
            }
            if (columns.Any(c => string.Equals(c.TargetColumn, asking.TargetColumn, StringComparison.OrdinalIgnoreCase))) continue;
            columns.Add(new ColumnMapping { SourceColumn = read.Name, TargetColumn = asking.TargetColumn, Transform = asking.Transform });
            if (!table.Columns.Any(c => string.Equals(c.Name, asking.TargetColumn, StringComparison.OrdinalIgnoreCase)))
                table.Columns.Add(new ColumnShape(asking.TargetColumn, ModelSamples.DuckDbType(read.Canonical), Nullable: true));
        }
        if (mapping.Scripts.Count > 0 || mapping.Hooks.Count > 0) table.Notes.Add($"{mapping.Name}: the mapping's scripts and hooks are not run.");
        return columns;
    }

    /// <summary>
    /// Asks DuckDB about each column expression and source filter against the source table, without running a pass: one it accepts runs in the pass, and the
    /// expression's column takes the type DuckDB gives it; one it refuses (a function of the source's engine only, a file it may not read) is left out and noted.
    /// </summary>
    private static async Task CheckExpressionsAsync(IEnumerable<Plan> plans, string sourceFile, CancellationToken cancellationToken)
    {
        await using var source = Open(sourceFile);
        var dialect = DuckDbDialect.Instance;
        foreach (var plan in plans)
        {
            var from = dialect.QualifyTable(plan.Source.Schema, plan.Source.Table);
            var applied = false;
            foreach (var column in plan.Columns.Where(c => !string.IsNullOrWhiteSpace(c.Transform)))
            {
                var expression = column.Transform!.Replace(ColumnMapping.ColumnToken, dialect.QuoteIdentifier(column.SourceColumn), StringComparison.Ordinal);
                var (type, refusal) = await DescribeAsync(source, $"SELECT {expression} AS value FROM {from}", cancellationToken);
                if (refusal is not null)
                {
                    column.Transform = null;
                    plan.Target.Notes.Add($"{plan.Mapping}: the expression of the column {column.TargetColumn} is not applied, because DuckDB refuses it: {refusal}");
                    continue;
                }
                applied = true;
                var at = plan.Target.Columns.FindIndex(c => string.Equals(c.Name, column.TargetColumn, StringComparison.OrdinalIgnoreCase));
                plan.Target.Columns[at] = plan.Target.Columns[at] with { Type = type! };
            }
            if (!string.IsNullOrWhiteSpace(plan.Filter))
            {
                var (_, refusal) = await DescribeAsync(source, $"SELECT * FROM {from} WHERE ({plan.Filter})", cancellationToken);
                if (refusal is null) applied = true;
                else
                {
                    plan.Filter = null;
                    plan.Target.Notes.Add($"{plan.Mapping}: the source filter is not applied, because DuckDB refuses it: {refusal}");
                }
            }
            else plan.Filter = null;
            if (applied) plan.Target.Notes.Add($"{plan.Mapping}: the source filter and column expressions run in DuckDB, not in the source's engine.");
        }
    }

    private static async Task<(string? Type, string? Refusal)> DescribeAsync(DuckDBConnection db, string query, CancellationToken cancellationToken)
    {
        try
        {
            await using var command = db.CreateCommand();
            command.CommandText = "DESCRIBE " + query;
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            return await reader.ReadAsync(cancellationToken) ? (reader.GetString(1), null) : (null, "it gives no column.");
        }
        catch (DbException ex)
        {
            // recovery: the draft's SQL is the source engine's and DuckDB may not read it; the run goes on without it and says so
            return (null, ex.Message.Split('\n')[0].Trim());
        }
    }

    private static DuckDBConnection Open(string file)
    {
        var connection = new DuckDBConnection(DuckDbDriver.BuildConnectionString(Connection(Target, file)));
        connection.Open();
        return connection;
    }

    private static ConnectionConfig Connection(string name, string file) =>
        new() { Name = name, DriverType = DriverIds.DuckDb, AuthMode = AuthMode.None, ConnectionString = file, Properties = Properties() };

    // what a sample run's DuckDB runs under (TableQueryRunner.LockedSettings): no file or address outside the file opened, no extension fetched or loaded
    private static Dictionary<string, string> Properties() =>
        new() { ["enable_external_access"] = "false", ["autoinstall_known_extensions"] = "false", ["autoload_known_extensions"] = "false", ["lock_configuration"] = "true" };

    private static async Task CreateTargetsAsync(string targetFile, IEnumerable<TargetTable> tables, CancellationToken cancellationToken)
    {
        await using var target = Open(targetFile);
        foreach (var table in tables)
        {
            var dialect = DuckDbDialect.Instance;
            var columns = table.Columns.Select(c => $"{dialect.QuoteIdentifier(c.Name)} {c.Type}").ToList();
            if (table.Key.Count > 0) columns.Add($"PRIMARY KEY ({string.Join(", ", table.Key.Select(dialect.QuoteIdentifier))})");
            await using var command = target.CreateCommand();
            command.CommandText = $"CREATE SCHEMA IF NOT EXISTS {dialect.QuoteIdentifier(table.Schema)}; CREATE TABLE {dialect.QualifyTable(table.Schema, table.Table)} ({string.Join(", ", columns)})";
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    private static async Task RunMappingsAsync(
        IReadOnlyList<Plan> plans, string sourceFile, string targetFile, string folder, SecretStore secrets, CancellationToken cancellationToken)
    {
        Repository.Init(folder);
        var config = new ConfigRepository(Path.Combine(folder, "config"), new GitCommitService(folder), secrets);
        var driver = new DuckDbDriver();
        foreach (var (name, file) in new[] { (Source, sourceFile), (Target, targetFile) })
            config.SaveConnection(new ConnectionInput { Name = name, DriverType = DriverIds.DuckDb, AuthMode = AuthMode.None, ConnectionString = file, Properties = Properties() }, Author);
        config.SaveReplicationTask(new ReplicationTaskConfig
        {
            Name = Replication,
            Scheduling = new SchedulingConfig { Mode = ScheduleMode.Periodic },
            ChangeProcessing = new ChangeProcessingConfig
            {
                Reader = new ReaderConfig { Kind = GenericDriverKinds.BatchReload },
                Cache = new CacheConfig { Kind = GenericDriverKinds.StagingTable },
                Writer = new WriterConfig { Kind = GenericDriverKinds.ChangeApply },
            },
        }, Author);

        var runnable = new List<Plan>();
        await using (var source = (DuckDBConnection)driver.CreateConnection(Connection(Source, sourceFile), null))
        await using (var target = (DuckDBConnection)driver.CreateConnection(Connection(Target, targetFile), null))
        {
            await source.OpenAsync(cancellationToken);
            await target.OpenAsync(cancellationToken);
            foreach (var plan in plans)
            {
                try
                {
                    var sourceColumns = await driver.ListColumnsAsync(source, "", plan.Source.Schema, plan.Source.Table, cancellationToken);
                    var targetColumns = await driver.ListColumnsAsync(target, "", plan.Target.Schema, plan.Target.Table, cancellationToken);
                    config.SaveTableMapping(Replication, new TableMappingConfig
                    {
                        Name = plan.Mapping,
                        Sources = [new SourceTableSpec { ConnectionName = Source, Database = "", Schema = plan.Source.Schema, Table = plan.Source.Table, Filter = plan.Filter }],
                        Targets = [new TableSpec { ConnectionName = Target, Database = "", Schema = plan.Target.Schema, Table = plan.Target.Table }],
                        ColumnMappings = plan.Columns,
                        SourceColumns = Cached(sourceColumns),
                        TargetColumns = Cached(targetColumns),
                        // a reload stages upserts, which need the target's key; without one the table is emptied and refilled
                        WriterOverride = plan.Target.Key.Count > 0 ? null : new WriterConfig { Kind = GenericDriverKinds.DeleteInsert },
                    }, Author);
                    runnable.Add(plan);
                }
                catch (Exception ex) when (ex is ConfigValidationException or DbException)
                {
                    // recovery: one mapping that cannot be set up gives its table an error, and the others still run
                    plan.Target.Errors.Add($"{plan.Mapping}: {ex.Message}");
                }
            }
        }

        var statePath = Path.Combine(folder, "state.db");
        var state = new StateDatabase(statePath);
        var runs = new TaskRunStore(state);
        var queue = new WorkQueueStore(state);
        using var logs = new LogWriter(state);
        var drivers = new DriverRegistry();
        drivers.Register(driver);
        var runnerState = new StoreRunnerState(runs, queue, new RunLockStore(state), new ChangeWatermarkStore(state), new VerificationResultStore(state), logs, new BulkLoadBatchStore(state));
        var executor = new RunExecutor(
            config, drivers, secrets, new LibraryRegistry(folder).LoadAll(), folder, runnerState, new LocalRunnerConfig(config, Author),
            new ScriptHost(config, new ScriptCompiler(new ScriptCacheDirectory(Path.Combine(folder, "script-cache")))), statePath);
        runnerState.UpsertTask(Replication, true);

        foreach (var plan in runnable)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var runId = queue.Enqueue(Replication, RunKind.Primary, plan.Mapping);
            var item = runnerState.TryClaimNext(Replication, "sample", RunLane.ChangeProcessing)
                ?? throw new InvalidOperationException($"The pass of '{plan.Mapping}' was queued and could not be claimed.");
            await executor.RunPlannedItemAsync(item, cancellationToken);
            var run = runs.GetRun(runId);
            if (run?.Status != RunStatus.Succeeded)
                plan.Target.Errors.Add($"{plan.Mapping}: {run?.ErrorSummary ?? $"the pass ended {run?.Status}"}");
        }
    }

    private static List<CachedColumn> Cached(IReadOnlyList<ColumnMetadata> columns) =>
        [.. columns.Select(c => new CachedColumn(c.Name, c.NativeType, c.IsNullable, c.IsPrimaryKey, c.IsIdentity))];

    private static async Task ReadAsync(string targetFile, IEnumerable<TargetTable> tables, int limit, CancellationToken cancellationToken)
    {
        await using var target = Open(targetFile);
        var dialect = DuckDbDialect.Instance;
        foreach (var table in tables)
        {
            var from = dialect.QualifyTable(table.Schema, table.Table);
            await using (var count = target.CreateCommand())
            {
                count.CommandText = $"SELECT count(*) FROM {from}";
                table.Rows = Convert.ToInt64(await count.ExecuteScalarAsync(cancellationToken), CultureInfo.InvariantCulture);
            }
            var names = table.Columns.Select(c => c.Name).ToList();
            await using var command = target.CreateCommand();
            // ordered by the key, then every column, so two runs with one seed show the same first rows
            var order = table.Key.Concat(names.Where(n => !table.Key.Contains(n, StringComparer.OrdinalIgnoreCase))).Select(dialect.QuoteIdentifier);
            command.CommandText = $"SELECT {string.Join(", ", names.Select(dialect.QuoteIdentifier))} FROM {from} ORDER BY {string.Join(", ", order)} LIMIT {limit.ToString(CultureInfo.InvariantCulture)}";
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                var row = new object?[names.Count];
                for (var i = 0; i < row.Length; i++) row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
                table.FirstRows.Add(row);
            }
        }
    }
}
