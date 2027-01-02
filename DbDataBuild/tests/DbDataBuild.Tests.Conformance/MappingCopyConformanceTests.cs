using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DbDataBuild.Cli;
using DbDataKit.Build.Apply;
using DbDataKit.Build.Core;
using DbDataKit.Build.Execution;
using DbDataKit.Build.Models;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Drivers.Generic;
using Xunit;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataBuild.Tests.Conformance;

/// <summary>
/// Rows from another database reach a Build project through a replication mapping of a Sync project, on SQL Server and PostgreSQL: a Build model refers to the mapping (`replication:`), a refresh runs the mapping
/// before the models that read its table (<see cref="SyncReplication"/> runs it with Sync's engine, as the Runner does), and a failed run skips them naming the mapping. These are the cases a copy step of a model
/// covered: one origin, an incremental read from a watermark, several databases into one table with a column naming each one's rows and a database whose table does not match left out, and one origin
/// into two databases.
/// Design: DbDataBuild/DESIGN.md#107-mapping-runs-in-a-refresh, DbDataSync/docs/replication-concepts.md#many-sources-into-one-table
/// </summary>
[Trait("Group", "apply")]
public class MappingCopyConformanceTests
{
    public static TheoryData<string, string> Directions => new() { { EngineNames.Postgres, EngineNames.SqlServer }, { EngineNames.SqlServer, EngineNames.Postgres } };

    public static TheoryData<string> Destinations => new() { EngineNames.SqlServer, EngineNames.Postgres };

    private const string SyncProject = "shop-sync";

    /// <summary>A column of a table: its name, its logical type as a model declares it, whether it may be NULL.</summary>
    private sealed record Column(string Name, string Type, bool Nullable = true);

    private static string Create(Engine e, string table, IEnumerable<Column> columns, params string[] key) =>
        $"CREATE TABLE {table} ({string.Join(", ", columns.Select(c => $"{e.QuoteIdent(c.Name)} {e.ColumnType(c.Type)}{(c.Nullable ? "" : " NOT NULL")}"))}"
        + (key.Length > 0 ? $", PRIMARY KEY ({string.Join(", ", key.Select(e.QuoteIdent))})" : "") + ")";

    private static Task SchemaAsync(Engine e, string schema) => e.ExecAsync(e.Name == EngineNames.Postgres ? $"CREATE SCHEMA {schema}" : $"EXEC('CREATE SCHEMA {schema}')");

    private static string Concat(Engine e, params string[] parts) => string.Join(e.Name == EngineNames.Postgres ? " || '|' || " : " + '|' + ", parts);

    private static string Text(Engine e, string column) => e.Name == EngineNames.Postgres ? $"COALESCE(CAST({column} AS VARCHAR(100)), '<null>')" : $"COALESCE(CAST({column} AS NVARCHAR(100)), '<null>')";

    /// <summary>
    /// A Build project whose models read the tables of replication mappings, built on the connections it names (each the test engine of that name, with its read and write login). The project holds the record
    /// of the mappings it refers to (`rendered/replications.json`), as the package the Workspace publishes to a Runner does: this is what a refresh on a Runner reads its models from.
    /// </summary>
    private sealed class MappingProject(IReadOnlyDictionary<string, Engine> connections) : IDisposable
    {
        public string Dir { get; } = Path.Combine(Path.GetTempPath(), "ddb-mapping-" + Guid.NewGuid().ToString("N"));

        private Func<string, string?> Env => v =>
            connections.FirstOrDefault(c => v == LoginSettings.VariableName(c.Key, Login.Read) || v == LoginSettings.VariableName(c.Key, Login.Write)).Value?.ConnectionString;

        public (int Exit, string Out, string Err) Cli(params string[] args)
        {
            var o = new StringWriter(); var e = new StringWriter();
            var exit = CliApp.Run([.. args, "--project", Dir], o, e, environment: Env);
            return (exit, o.ToString(), e.ToString());
        }

        public void Write(string rel, string text)
        {
            var path = Path.Combine(Dir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            TestFiles.WriteAllText(path, text);
        }

        /// <summary>A model that reads the table <paramref name="mapping"/> writes, through <paramref name="on"/>, and the record of the mapping with the table's columns and key.</summary>
        public void Refer(SyncReplication sync, string mapping, string schema, string table, IEnumerable<Column> columns, IReadOnlyList<string> key, IReadOnlyList<string> slots, params string[] on)
        {
            var reference = $"{sync.Project}/{sync.Replication}/{mapping}";
            Write($"models/{schema}/{table}.yml", $"replication: {reference}\nconnections: [{string.Join(", ", on)}]\n");
            Write(RecordedReplications.Path, RecordedReplications.Write([new ReplicationMapping(reference, sync.Project, sync.Project, sync.Replication, mapping, slots, schema, table,
                [.. columns.Select(c => new ColumnDefinition(c.Name, c.Type, c.Nullable))], key)]));
        }

        /// <summary>The tracking tables on <paramref name="tracking"/>, the compiled project, and a deploy to each connection: the models are created and loaded from the mapping's table as it is.</summary>
        public void Deploy(string tracking, params string[] to)
        {
            Ok(Cli("connection", "init", tracking, "--apply"), "init");
            Ok(Cli("project", "compile"), "compile");
            foreach (var connection in to)
            {
                var plan = Cli("connection", "deploy", connection, "--write-plan");
                Ok(plan, "plan " + connection);
                Ok(Cli("connection", "deploy", "--apply-plan", Path.Combine(Dir, Regex.Match(plan.Out, @"plan:\s+(\S+\.plan\.yml)").Groups[1].Value)), "deploy " + connection);
            }
        }

        /// <summary>`connection refresh` of a plan with the mappings run by <paramref name="sync"/>, as a refresh on a Runner runs them: the exit code and the JSON document's `data`.</summary>
        public (int Exit, JsonNode Data) Refresh(SyncReplication sync, string connection, string plan, params string[] more)
        {
            using var runs = MappingRuns.Use(sync.RunAsync);
            var (exit, output, error) = Cli(["connection", "refresh", connection, plan, "--format", "json", .. more]);
            var data = JsonNode.Parse(output)?["data"] ?? throw new Xunit.Sdk.XunitException($"refresh gave no document ({exit}):\n{output}\n{error}");
            return (exit, data);
        }

        public void Dispose() { try { Directory.Delete(Dir, true); } catch (IOException) { } }
    }

    private static void Ok((int Exit, string Out, string Err) r, string what) => Assert.True(r.Exit == 0, $"{what} failed ({r.Exit}):\n{r.Out}\n{r.Err}");

    /// <summary>Each result of a refresh as `name state status`, the mapping run by its reference: the order the refresh ran them in.</summary>
    private static List<string> Results(JsonNode data) =>
        [.. data["results"]!.AsArray().Select(r => $"{(string?)r!["mapping"] ?? (string)r["model"]!} {(string)r["status"]!}")];

    private static JsonNode Result(JsonNode data, string name) =>
        data["results"]!.AsArray().Single(r => ((string?)r!["mapping"] ?? (string)r["model"]!) == name)!;

    private static readonly Column[] Events = [new("id", "BIGINT", false), new("day", "DATE", false), new("v", "VARCHAR(20)"), new("price", "DECIMAL(18, 3)"), new("ver", "BIGINT", false)];

    private const string Summary = "name: dst.summary\nkind: full\ncolumns:\n  - {name: day, type: DATE, nullable: false}\n  - {name: n, type: BIGINT}\nrefresh: { hourly: default }\n";

    /// <summary>
    /// The mapping `events` of one origin: `src.events` on <paramref name="origin"/> into `dst.events` on <paramref name="destination"/>, with the reader, cache and writer of <paramref name="processing"/>; the
    /// project reads `dst.events` and builds `dst.summary` from it, in the plan `hourly`.
    /// </summary>
    private static async Task<(Engine From, Engine To, SyncReplication Sync, MappingProject Project)> OneOriginAsync(string origin, string destination, ChangeProcessingConfig processing)
    {
        var from = EngineEnv.Require(origin);
        var to = EngineEnv.Require(destination);
        await from.StartAsync();
        await to.StartAsync();
        await SchemaAsync(from, "src");
        await SchemaAsync(to, "dst");
        await from.ExecAsync(Create(from, "src.events", Events, "id"));
        await from.ExecAsync("INSERT INTO src.events VALUES (1, '2026-03-01', N'café ☕', 12345.678, 1), (2, '2026-03-02', N'b', -0.001, 2), (3, '2026-03-02', NULL, NULL, 3)"
            .Replace("N'", origin == EngineNames.Postgres ? "'" : "N'", StringComparison.Ordinal));
        await to.ExecAsync(Create(to, "dst.events", Events, "id"));

        var sync = new SyncReplication(SyncProject, "events", processing);
        sync.AddConnection("shop", from);
        sync.AddConnection("warehouse", to);
        await sync.SaveMappingAsync(new TableMappingConfig
        {
            Name = "events",
            Sources = [new SourceTableSpec { ConnectionName = "shop", Schema = "src", Table = "events" }],
            Targets = [new TableSpec { ConnectionName = "warehouse", Schema = "dst", Table = "events" }],
            ColumnMappings = [.. Events.Select(c => new ColumnMapping { SourceColumn = c.Name, TargetColumn = c.Name })],
        }, from, to);

        var project = new MappingProject(new Dictionary<string, Engine> { [destination] = to });
        project.Write("dbdatabuild.yml", $"defaults: {{connections: [{destination}]}}\ntracking: {{ connection: {destination} }}\nrefresh:\n  plans:\n    hourly: {{ on_failure: continue }}\n" + Sensitive(destination));
        project.Refer(sync, "events", "dst", "events", Events, ["id"], ["warehouse"], destination);
        project.Write("models/dst/summary.yml", Summary);
        project.Write("models/dst/summary.sql", "SELECT day, COUNT(*) AS n FROM dst.events GROUP BY day\n");
        return (from, to, sync, project);
    }

    private static string Sensitive(string name) => name == EngineNames.Postgres ? "string_semantics:\n  case: sensitive\n  trailing_space: significant\n  collations:\n    default: { duckdb: NFC, postgres: C }\n" : "";

    private static Task<List<string>> EventRowsAsync(Engine e) =>
        e.RowsAsync($"SELECT {Concat(e, Text(e, "id"), Text(e, "v"), Text(e, "price"))} FROM dst.events ORDER BY id");

    [SkippableTheory, MemberData(nameof(Directions))]
    public async Task A_mapping_of_one_origin_runs_in_a_refresh_before_the_model_that_reads_its_table_and_a_failed_run_skips_that_model_naming_the_mapping(string origin, string destination)
    {
        var (from, to, sync, project) = await OneOriginAsync(origin, destination, new ChangeProcessingConfig
        {
            Reader = new ReaderConfig { Kind = GenericDriverKinds.BatchReload },
            Cache = new CacheConfig { Kind = GenericDriverKinds.StagingTable },
            Writer = new WriterConfig { Kind = GenericDriverKinds.DeleteInsert },
        });
        await using var _from = from;
        await using var _to = to;
        using var _sync = sync;
        using var _project = project;

        project.Deploy(destination, destination);
        Assert.Empty(await EventRowsAsync(to));                                                                   // a deploy runs no mapping: the table is as the replication left it
        var loads = File.ReadAllText(Path.Combine(project.Dir, "rendered", destination, "loads.yml"));
        Assert.Contains("reference: \"shop-sync/events/events\"", loads, StringComparison.Ordinal);

        // the refresh runs the mapping, then the summary on the rows it wrote; values and NULLs arrive as the origin holds them
        var (exit, data) = project.Refresh(sync, destination, "hourly");
        Assert.True(exit == 0, data.ToJsonString());
        Assert.Equal(["shop-sync/events/events ok", "dst.summary ok"], Results(data));
        Assert.Equal(1, sync.Passes);
        var arrived = await EventRowsAsync(to);
        Assert.Equal(3, arrived.Count);
        Assert.StartsWith("1|café ☕|12345.678", arrived[0], StringComparison.Ordinal);
        Assert.Equal("3|<null>|<null>", arrived[2]);
        Assert.Equal(["3"], await to.RowsAsync("SELECT CAST(SUM(n) AS VARCHAR(10)) FROM dst.summary"));

        // a dry run starts nothing and says what it would run
        var (_, dry) = project.Refresh(sync, destination, "hourly", "--dry-run");
        Assert.Contains("would run the task `events`", (string)Result(dry, "shop-sync/events/events")["detail"]!, StringComparison.Ordinal);
        Assert.Equal(1, sync.Passes);

        // the origin's table is gone: the mapping's run fails, the summary is skipped naming the mapping, and the table keeps what it had
        await from.ExecAsync(origin == EngineNames.Postgres ? "ALTER TABLE src.events RENAME TO events_gone" : "EXEC sp_rename 'src.events', 'events_gone'");
        var (failedExit, failed) = project.Refresh(sync, destination, "hourly");
        Assert.Equal(1, failedExit);
        Assert.Equal("failed", (string)failed["outcome"]!);
        Assert.Equal(["shop-sync/events/events failed", "dst.summary skipped: upstream failed"], Results(failed));
        Assert.Contains("the run of the mapping `shop-sync/events/events`, whose table it reads, failed", (string)Result(failed, "dst.summary")["detail"]!, StringComparison.Ordinal);
        Assert.Equal(arrived, await EventRowsAsync(to));

        // the table is back with a new row: the next refresh runs the mapping again and the summary after it
        await from.ExecAsync(origin == EngineNames.Postgres ? "ALTER TABLE src.events_gone RENAME TO events" : "EXEC sp_rename 'src.events_gone', 'events'");
        await from.ExecAsync("INSERT INTO src.events VALUES (4, '2026-03-05', 'd', 1, 4)");
        var (againExit, again) = project.Refresh(sync, destination, "hourly");
        Assert.True(againExit == 0, again.ToJsonString());
        Assert.Equal(4, (await EventRowsAsync(to)).Count);
        Assert.Equal(["4"], await to.RowsAsync("SELECT CAST(SUM(n) AS VARCHAR(10)) FROM dst.summary"));
    }

    [SkippableTheory, MemberData(nameof(Directions))]
    public async Task An_incremental_mapping_reads_only_the_rows_whose_watermark_moved_past_its_position(string origin, string destination)
    {
        var (from, to, sync, project) = await OneOriginAsync(origin, destination, new ChangeProcessingConfig
        {
            Reader = new ReaderConfig { Kind = GenericDriverKinds.Watermark, Options = { ["watermarkColumn"] = "ver" } },
            Cache = new CacheConfig { Kind = GenericDriverKinds.StagingTable },
            Writer = new WriterConfig { Kind = GenericDriverKinds.ChangeApply },
        });
        await using var _from = from;
        await using var _to = to;
        using var _sync = sync;
        using var _project = project;

        project.Deploy(destination, destination);
        var (exit, data) = project.Refresh(sync, destination, "hourly");
        Assert.True(exit == 0, data.ToJsonString());
        Assert.Equal(3, (await EventRowsAsync(to)).Count);

        // a new row and a change that move the watermark are read; a change that does not move it, and a delete, are not: only what the watermark says changed since the position is read
        await from.ExecAsync("INSERT INTO src.events VALUES (4, '2026-03-05', 'd', 1, 10)");
        await from.ExecAsync("UPDATE src.events SET v = 'b2', ver = 11 WHERE id = 2");
        await from.ExecAsync("UPDATE src.events SET v = 'a2' WHERE id = 1");
        await from.ExecAsync("DELETE FROM src.events WHERE id = 3");
        var (nextExit, next) = project.Refresh(sync, destination, "hourly");
        Assert.True(nextExit == 0, next.ToJsonString());
        Assert.Equal(["shop-sync/events/events ok", "dst.summary ok"], Results(next));
        var rows = await EventRowsAsync(to);
        Assert.Equal(["1|café ☕", "2|b2", "3|<null>", "4|d"], rows.Select(r => string.Join('|', r.Split('|').Take(2))).ToList());
        Assert.Equal(["4"], await to.RowsAsync("SELECT CAST(SUM(n) AS VARCHAR(10)) FROM dst.summary"));
    }

    private static readonly Column[] ShopOrders = [new("id", "BIGINT", false), new("ordered_on", "DATE", false), new("channel", "VARCHAR(10)"), new("amount", "DECIMAL(12, 2)", false)];

    [SkippableTheory, MemberData(nameof(Destinations))]
    public async Task Several_shops_fill_one_table_each_row_naming_its_shop_a_shop_whose_table_does_not_match_is_left_out_and_a_pass_replaces_only_a_shops_own_rows(string destination)
    {
        // three shop databases: E01 and W01 name their table their own way, N01's table lacks `channel`
        var east = EngineEnv.Require(EngineNames.Postgres);
        var west = EngineEnv.Require(EngineNames.Postgres);
        var north = EngineEnv.Require(EngineNames.Postgres);
        var to = EngineEnv.Require(destination);
        await using var _east = east;
        await using var _west = west;
        await using var _north = north;
        await using var _to = to;
        foreach (var shop in new[] { east, west, north }) { await shop.StartAsync(); await SchemaAsync(shop, "pos"); }
        await to.StartAsync();
        await east.ExecAsync(Create(east, "pos.orders", ShopOrders, "id"));
        await east.ExecAsync("INSERT INTO pos.orders VALUES (1, '2026-03-01', 'web', 10.00), (2, '2026-03-01', 'store', 5.25), (3, '2026-03-02', 'web', 7.00)");
        await west.ExecAsync(Create(west, "pos.orders_w", ShopOrders, "id"));
        await west.ExecAsync("INSERT INTO pos.orders_w VALUES (1, '2026-03-01', 'web', 20.50), (2, '2026-03-02', 'phone', 1.00)");
        await north.ExecAsync(Create(north, "pos.orders", ShopOrders.Where(c => c.Name != "channel"), "id"));
        await north.ExecAsync("INSERT INTO pos.orders VALUES (1, '2026-03-01', 3.00)");
        Column[] warehouseColumns = [new("store_id", "VARCHAR(10)", false), .. ShopOrders];
        await SchemaAsync(to, "warehouse");
        await to.ExecAsync(Create(to, "warehouse.orders", warehouseColumns, "store_id", "id"));

        using var sync = new SyncReplication(SyncProject, "shops", new ChangeProcessingConfig
        {
            // each shop's pass reads its table and replaces its own rows (the scope of its name in the source column)
            Reader = new ReaderConfig { Kind = GenericDriverKinds.BatchReload },
            Cache = new CacheConfig { Kind = GenericDriverKinds.StagingTable },
            Writer = new WriterConfig { Kind = GenericDriverKinds.DeleteInsert },
        });
        sync.AddConnection("pos_e01", east);
        sync.AddConnection("pos_w01", west);
        sync.AddConnection("pos_n01", north);
        sync.AddConnection("warehouse", to);
        await sync.SaveMappingAsync(new TableMappingConfig
        {
            Name = "orders",
            Sources =
            [
                new SourceTableSpec { Name = "E01", ConnectionName = "pos_e01", Schema = "pos", Table = "orders" },
                new SourceTableSpec { Name = "W01", ConnectionName = "pos_w01", Schema = "pos", Table = "orders_w" },
                new SourceTableSpec { Name = "N01", ConnectionName = "pos_n01", Schema = "pos", Table = "orders" },
            ],
            SourceColumn = new SourceColumnConfig { Name = "store_id", Type = "varchar(10)" },
            OnMismatch = SourceMismatch.Skip,
            Targets = [new TableSpec { ConnectionName = "warehouse", Schema = "warehouse", Table = "orders" }],
            ColumnMappings = [.. ShopOrders.Select(c => new ColumnMapping { SourceColumn = c.Name, TargetColumn = c.Name })],
        }, east, to);

        using var project = new MappingProject(new Dictionary<string, Engine> { [destination] = to });
        project.Write("dbdatabuild.yml", $"defaults: {{connections: [{destination}]}}\ntracking: {{ connection: {destination} }}\nrefresh:\n  plans:\n    hourly: {{ on_failure: continue }}\n" + Sensitive(destination));
        project.Refer(sync, "orders", "warehouse", "orders", warehouseColumns, ["store_id", "id"], ["warehouse"], destination);
        project.Write("models/marts/by_store.yml", "name: marts.by_store\nkind: full\ngrain: [store_id]\nlint_ignore: [DDB-236]\nrefresh: { hourly: default }\ncolumns:\n"
            + "  - {name: store_id, type: \"VARCHAR(10)\", nullable: false}\n  - {name: orders, type: BIGINT, nullable: false}\n  - {name: amount, type: \"DECIMAL(38, 2)\"}\n");
        project.Write("models/marts/by_store.sql", "SELECT store_id, COUNT(*) AS orders, SUM(amount) AS amount FROM warehouse.orders GROUP BY store_id\n");
        project.Deploy(destination, destination);

        var (exit, data) = project.Refresh(sync, destination, "hourly");
        Assert.True(exit == 0, data.ToJsonString());
        Assert.Equal(["shop-sync/shops/orders ok", "marts.by_store ok"], Results(data));
        // the same order number in two shops is two rows, told apart by the shop's name; N01 is left out with a warning, and the others are loaded
        Assert.Equal(["E01|3|22.25", "W01|2|21.50"], await to.RowsAsync($"SELECT {Concat(to, Text(to, "store_id"), Text(to, "orders"), Text(to, "amount"))} FROM marts.by_store ORDER BY store_id"));
        Assert.Contains(sync.LatestLog("orders"), l => l.Contains("the source 'N01' is left out", StringComparison.Ordinal) && l.Contains("channel", StringComparison.Ordinal));

        // an order deleted at W01: the next pass replaces W01's rows and leaves E01's as they are
        await west.ExecAsync("DELETE FROM pos.orders_w WHERE id = 2");
        await east.ExecAsync("UPDATE pos.orders SET amount = 11.00 WHERE id = 1");
        var (nextExit, next) = project.Refresh(sync, destination, "hourly");
        Assert.True(nextExit == 0, next.ToJsonString());
        Assert.Equal(["E01|3|23.25", "W01|1|20.50"], await to.RowsAsync($"SELECT {Concat(to, Text(to, "store_id"), Text(to, "orders"), Text(to, "amount"))} FROM marts.by_store ORDER BY store_id"));
    }

    private static readonly Column[] Orders = [new("id", "BIGINT", false), new("amount", "DECIMAL(12, 2)", false), new("ver", "BIGINT", false)];

    [SkippableFact]
    public async Task One_origin_into_two_databases_fills_both_in_a_refresh_of_either_and_the_model_built_on_each_reads_its_own()
    {
        var shop = EngineEnv.Require(EngineNames.Postgres);
        var warehouse = EngineEnv.Require(EngineNames.SqlServer);
        var reports = EngineEnv.Require(EngineNames.Postgres);
        await using var _shop = shop;
        await using var _warehouse = warehouse;
        await using var _reports = reports;
        foreach (var e in new[] { shop, warehouse, reports }) await e.StartAsync();
        await SchemaAsync(shop, "src");
        await shop.ExecAsync(Create(shop, "src.orders", Orders, "id"));
        await shop.ExecAsync("INSERT INTO src.orders VALUES (1, 1.00, 1), (2, 2.50, 2), (3, 3.00, 3)");
        foreach (var target in new[] { warehouse, reports }) { await SchemaAsync(target, "dst"); await target.ExecAsync(Create(target, "dst.orders", Orders, "id")); }

        using var sync = new SyncReplication(SyncProject, "orders", new ChangeProcessingConfig
        {
            // a watermark leaves the changes for every reader, and each pair of the origin and a target keeps its own position
            Reader = new ReaderConfig { Kind = GenericDriverKinds.Watermark, Options = { ["watermarkColumn"] = "ver" } },
            Cache = new CacheConfig { Kind = GenericDriverKinds.StagingTable },
            Writer = new WriterConfig { Kind = GenericDriverKinds.ChangeApply },
        });
        sync.AddConnection("shop", shop);
        sync.AddConnection("warehouse", warehouse);
        sync.AddConnection("reports", reports);
        await sync.SaveMappingAsync(new TableMappingConfig
        {
            Name = "orders",
            Sources = [new SourceTableSpec { ConnectionName = "shop", Schema = "src", Table = "orders" }],
            Targets = [new TableSpec { ConnectionName = "warehouse", Schema = "dst", Table = "orders" }, new TableSpec { Name = "reporting", ConnectionName = "reports", Schema = "dst", Table = "orders" }],
            ColumnMappings = [.. Orders.Select(c => new ColumnMapping { SourceColumn = c.Name, TargetColumn = c.Name })],
        }, shop, warehouse);

        using var project = new MappingProject(new Dictionary<string, Engine> { [EngineNames.SqlServer] = warehouse, [EngineNames.Postgres] = reports });
        // one string profile for both engines, as the template of two engines says it (SQL Server's; the PostgreSQL connection overrides trailing spaces)
        project.Write("dbdatabuild.yml", "defaults: {connections: [sqlserver]}\ntracking: { connection: sqlserver }\nrefresh:\n  plans:\n    hourly: { on_failure: continue }\n"
            + "string_semantics:\n  case: sensitive\n  trailing_space: ignored\n  collations:\n    default: { duckdb: NFC, sqlserver: Latin1_General_100_CS_AS, postgres: C }\n");
        project.Write("connections/sqlserver.yaml", "schema: connection/1\nname: sqlserver\nengine: sqlserver\n");
        project.Write("connections/postgres.yaml", "schema: connection/1\nname: postgres\nengine: postgres\nextensions:\n  build:\n    string_semantics: { trailing_space: significant }\n");
        project.Refer(sync, "orders", "dst", "orders", Orders, ["id"], ["warehouse", "reports"], EngineNames.SqlServer, EngineNames.Postgres);
        project.Write("models/dst/totals.yml", "name: dst.totals\nkind: full\nconnections=: [sqlserver, postgres]\nrefresh: { hourly: default }\ncolumns:\n"
            + "  - {name: n, type: BIGINT, nullable: false}\n  - {name: amount, type: \"DECIMAL(38, 2)\"}\n");
        project.Write("models/dst/totals.sql", "SELECT COUNT(*) AS n, SUM(amount) AS amount FROM dst.orders\n");
        project.Deploy(EngineNames.SqlServer, EngineNames.SqlServer, EngineNames.Postgres);

        static Task<List<string>> Totals(Engine e) => e.RowsAsync($"SELECT {Concat(e, Text(e, "n"), Text(e, "amount"))} FROM dst.totals");
        static Task<List<string>> Rows(Engine e) => e.RowsAsync($"SELECT {Concat(e, Text(e, "id"), Text(e, "amount"))} FROM dst.orders ORDER BY id");

        // the refresh on the warehouse runs the mapping, which writes both databases; the reporting database's model waits for its own refresh
        var (exit, data) = project.Refresh(sync, EngineNames.SqlServer, "hourly");
        Assert.True(exit == 0, data.ToJsonString());
        Assert.Equal(["shop-sync/orders/orders ok", "dst.totals ok"], Results(data));
        Assert.Equal(["1|1.00", "2|2.50", "3|3.00"], await Rows(warehouse));
        Assert.Equal(["1|1.00", "2|2.50", "3|3.00"], await Rows(reports));
        Assert.Equal(["3|6.50"], await Totals(warehouse));
        Assert.Equal(["0|<null>"], await Totals(reports));

        // a change at the origin, and the reporting database's refresh: its own pair reads it, the warehouse's pair reads it too, and each model is built on its own database's rows
        await shop.ExecAsync("INSERT INTO src.orders VALUES (4, 4.00, 4)");
        var (reportsExit, reportsData) = project.Refresh(sync, EngineNames.Postgres, "hourly");
        Assert.True(reportsExit == 0, reportsData.ToJsonString());
        Assert.Equal(["shop-sync/orders/orders ok", "dst.totals ok"], Results(reportsData));
        Assert.Equal(await Rows(warehouse), await Rows(reports));
        Assert.Equal(["4|10.50"], await Totals(reports));
        Assert.Equal(["3|6.50"], await Totals(warehouse));
        Assert.Equal(2, sync.Passes);
    }
}
