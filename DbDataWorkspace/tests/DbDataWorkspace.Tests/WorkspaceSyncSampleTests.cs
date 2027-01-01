using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Authoring.Server;
using DbDataWorkspace.Server;

namespace DbDataWorkspace.Tests;

/// <summary>
/// The sample source tables of a replication in a sync draft: each table the replication's mappings read, typed by the draft's <c>catalog-cache.yaml</c> and filled
/// from <c>samples/</c> or by the generator, in the Workspace server's own process (<see cref="WorkspaceSyncSamples"/>, the route <c>POST .../sync-sample</c>).
/// The draft below replicates <c>crm.dbo.orders</c> and <c>crm.dbo.customers</c> (SQL Server) into PostgreSQL.
/// </summary>
[Collection(ServerCollection.Name)]
public sealed class WorkspaceSyncSampleTests
{
    private const string Task = """
        schemaVersion: 2
        name: orders
        endpoints:
          source:
            connectionName: crm
            database: crm
          target:
            connectionName: dw
            database: dw
        scheduling:
          mode: Periodic
          cronExpression: "0 0 * * *"
        changeProcessing:
          reader:
            kind: MsSqlChangeTracking
          cache:
            kind: MsSqlStagingTable
          writer:
            kind: MsSqlMerge
        """;

    private static string MappingOf(string table) => $"""
        schemaVersion: 1
        name: {table}
        sources:
        - schema: dbo
          table: {table}
        targets:
        - schema: public
          table: {table}
        primaryKey:
        - id
        """;

    private const string Cache = """
        schema: catalog-cache/2
        generated_at: 2026-11-18T10:00:00Z
        connections:
          crm:
            engine: sqlserver
            read: {server: runners-eu, product: runner, channel: dev, at: 2026-11-18T10:00:00Z}
            databases:
              - {name: crm, schemas: [dbo]}
            tables:
              - database: crm
                schema: dbo
                name: orders
                kind: table
                columns:
                  - {name: id, type: int, nullable: false, key: true}
                  - {name: customer_id, type: int, nullable: true}
                  - {name: status, type: "nvarchar(20)", nullable: true}
                  - {name: amount, type: "decimal(18,2)", nullable: true}
              - database: crm
                schema: dbo
                name: customers
                kind: table
                columns:
                  - {name: id, type: int, nullable: false, key: true}
                  - {name: name, type: "nvarchar(100)", nullable: false}
        """;

    private static string Draft(bool cache = true, (string Path, string Text)[]? files = null)
    {
        var root = Directory.CreateTempSubdirectory("ddw-sync-sample-").FullName;
        void Write(string path, string text)
        {
            var full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text.ReplaceLineEndings("\n") + "\n");
        }
        Write("config/connections/crm.yaml", "schema: connection/1\nname: crm\nengine: sqlserver\naddress:\n  host: crm.example.com\n  database: crm");
        Write("config/connections/dw.yaml", "schema: connection/1\nname: dw\nengine: postgres\naddress:\n  host: dw.example.com\n  database: dw");
        Write("config/replications/orders/task.yaml", Task);
        Write("config/replications/orders/table-mappings/orders.yaml", MappingOf("orders"));
        Write("config/replications/orders/table-mappings/customers.yaml", MappingOf("customers"));
        foreach (var (path, text) in files ?? []) Write(path, text);
        if (cache) Write("catalog-cache.yaml", Cache);
        return root;
    }

    private static JsonNode Table(JsonObject answer, string name) => answer["tables"]!.AsArray().Single(t => (string)t!["table"]! == name)!;

    [Fact]
    public async Task Each_source_table_is_typed_by_the_cache_and_filled_from_its_table_file_or_generated()
    {
        var root = Draft(files: [("samples/dbo/customers.yaml", "columns: [id, name]\nrows:\n  - [1, Ada]\n  - [2, Ben]")]);
        try
        {
            var answer = await WorkspaceSyncSamples.RunAsync(root, "orders", 7, 20, 50);

            Assert.True((bool)answer["ok"]!, answer.ToJsonString());
            var customers = Table(answer, "dbo.customers");
            Assert.Equal("samples/dbo/customers.yaml", (string)customers["file"]!);
            Assert.Equal(2, (long)customers["count"]!);
            Assert.Equal(["Ada", "Ben"], customers["rows"]!.AsArray().Select(r => (string)r![1]!));
            var orders = Table(answer, "dbo.orders");
            Assert.Null(orders["file"]);
            Assert.Equal(20, (long)orders["count"]!);
            Assert.Equal("crm", (string)orders["connection"]!);
            Assert.Equal(["id", "customer_id", "status", "amount"], orders["columns"]!.AsArray().Select(c => (string)c!["name"]!));
            Assert.Equal(["INTEGER", "INTEGER", "VARCHAR", "DECIMAL(18,2)"], orders["columns"]!.AsArray().Select(c => (string)c!["type"]!));
            Assert.False((bool)orders["columns"]![0]!["nullable"]!);
            Assert.Equal(orders["rows"]!.ToJsonString(), Table(await WorkspaceSyncSamples.RunAsync(root, "orders", 7, 20, 50), "dbo.orders")["rows"]!.ToJsonString());
            Assert.NotEqual(orders["rows"]!.ToJsonString(), Table(await WorkspaceSyncSamples.RunAsync(root, "orders", 8, 20, 50), "dbo.orders")["rows"]!.ToJsonString());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task A_draft_with_no_catalog_cache_is_asked_to_refresh_it()
    {
        var root = Draft(cache: false);
        try
        {
            var answer = await WorkspaceSyncSamples.RunAsync(root, "orders", 1, 10, 50);

            Assert.False((bool)answer["ok"]!);
            Assert.Contains("Refresh the catalog", (string)answer["error"]!);
            Assert.Empty(answer["tables"]!.AsArray());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task The_replication_runs_on_the_sample_rows_and_the_target_holds_them()
    {
        var mapped = MappingOf("customers") + "\ncolumnMappings:\n- {sourceColumn: id, targetColumn: customer_id}\n- {sourceColumn: name, targetColumn: full_name, transform: 'upper({{column}})'}";
        var root = Draft(files:
        [
            ("samples/dbo/customers.yaml", "columns: [id, name]\nrows:\n  - [1, Ada]\n  - [2, Ben]"),
            ("config/replications/orders/table-mappings/customers.yaml", mapped.Replace("primaryKey:\n- id", "primaryKey:\n- id", StringComparison.Ordinal)),
        ]);
        try
        {
            var answer = await WorkspaceSyncSamples.RunAsync(root, "orders", 7, 20, 50);

            Assert.True((bool)answer["ok"]!, answer.ToJsonString());
            var targets = answer["targets"]!.AsArray();
            var customers = targets.Single(t => (string)t!["table"]! == "public.customers")!;
            Assert.Empty(customers["errors"]!.AsArray());
            Assert.Equal("dw", (string)customers["connection"]!);
            Assert.Equal(["customer_id", "full_name"], customers["columns"]!.AsArray().Select(c => (string)c!["name"]!));
            Assert.Equal(["1|ADA", "2|BEN"], customers["rows"]!.AsArray().Select(r => $"{r![0]}|{r[1]}"));
            Assert.Contains(customers["notes"]!.AsArray(), n => ((string)n!).Contains("run in DuckDB", StringComparison.Ordinal));
            var orders = targets.Single(t => (string)t!["table"]! == "public.orders")!;
            Assert.Empty(orders["errors"]!.AsArray());
            Assert.True(20 == (long)orders["count"]!, answer.ToJsonString());
            Assert.Equal(Table(answer, "dbo.orders")["rows"]!.ToJsonString(), orders["rows"]!.ToJsonString());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task A_run_copies_each_cached_type_and_nulls()
    {
        var typed = Cache + """

                  - database: crm
                    schema: dbo
                    name: wide
                    kind: table
                    columns:
                      - {name: id, type: bigint, nullable: false, key: true}
                      - {name: flag, type: bit, nullable: true}
                      - {name: ratio, type: float, nullable: true}
                      - {name: born, type: date, nullable: true}
                      - {name: at, type: datetime2, nullable: true}
                      - {name: zoned, type: datetimeoffset, nullable: true}
                      - {name: money, type: money, nullable: true}
            """;
        var root = Draft(files: [("config/replications/orders/table-mappings/wide.yaml", MappingOf("wide"))]);
        try
        {
            File.WriteAllText(Path.Combine(root, "catalog-cache.yaml"), typed.ReplaceLineEndings("\n") + "\n");

            var answer = await WorkspaceSyncSamples.RunAsync(root, "orders", 3, 40, 50);

            Assert.True((bool)answer["ok"]!, answer.ToJsonString());
            var wide = answer["targets"]!.AsArray().Single(t => (string)t!["table"]! == "public.wide")!;
            Assert.Empty(wide["errors"]!.AsArray());
            Assert.Equal(Table(answer, "dbo.wide")["rows"]!.ToJsonString(), wide["rows"]!.ToJsonString());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task A_filter_narrows_the_target_and_hooks_are_not_run()
    {
        var bound = MappingOf("orders").Replace("table: orders\ntargets", "table: orders\n  filter: id <= 3\ntargets", StringComparison.Ordinal)
            + "\nhooks:\n  beforeLoad:\n  - {sql: \"DROP TABLE nothing\", connection: target}";
        var root = Draft(files: [("config/replications/orders/table-mappings/orders.yaml", bound)]);
        try
        {
            var answer = await WorkspaceSyncSamples.RunAsync(root, "orders", 7, 5, 50);

            var orders = answer["targets"]!.AsArray().Single(t => (string)t!["table"]! == "public.orders")!;
            Assert.Empty(orders["errors"]!.AsArray());
            Assert.True(3 == (long)orders["count"]!, answer.ToJsonString());
            Assert.Contains("orders: the mapping's scripts and hooks are not run.", orders["notes"]!.AsArray().Select(n => (string)n!));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task SQL_that_DuckDB_refuses_is_left_out_and_reads_no_file_of_the_machine()
    {
        var secret = Path.Combine(Directory.CreateTempSubdirectory("ddw-sync-secret-").FullName, "secret.txt");
        File.WriteAllText(secret, "not-for-a-sample");
        var read = $"(SELECT content FROM read_text('{secret.Replace('\\', '/')}'))";
        var mapped = MappingOf("customers").Replace("table: customers\ntargets", $"table: customers\n  filter: ISNULL(name, '') <> ''\ntargets", StringComparison.Ordinal)
            + $"\ncolumnMappings:\n- {{sourceColumn: id, targetColumn: id}}\n- {{sourceColumn: name, targetColumn: name, transform: \"{read}\"}}";
        var root = Draft(files: [("config/replications/orders/table-mappings/customers.yaml", mapped)]);
        try
        {
            var answer = await WorkspaceSyncSamples.RunAsync(root, "orders", 7, 5, 50);

            var customers = answer["targets"]!.AsArray().Single(t => (string)t!["table"]! == "public.customers")!;
            Assert.Empty(customers["errors"]!.AsArray());
            Assert.Equal(5, (long)customers["count"]!);
            Assert.DoesNotContain("not-for-a-sample", answer.ToJsonString(), StringComparison.Ordinal);
            var notes = customers["notes"]!.AsArray().Select(n => (string)n!).ToList();
            Assert.Contains(notes, n => n.StartsWith("customers: the expression of the column name is not applied, because DuckDB refuses it", StringComparison.Ordinal));
            Assert.Contains(notes, n => n.StartsWith("customers: the source filter is not applied, because DuckDB refuses it", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(root, true);
            Directory.Delete(Path.GetDirectoryName(secret)!, true);
        }
    }

    [Fact]
    public async Task A_replication_that_cannot_be_read_keeps_its_source_sample_and_says_why()
    {
        var root = Draft(files: [("config/replications/orders/task.yaml", "schemaVersion: 2\nname: orders\nendpoints:\n  source:\n    connectionName: crm\n    database: crm")]);
        try
        {
            var answer = await WorkspaceSyncSamples.RunAsync(root, "orders", 1, 5, 50);

            Assert.True((bool)answer["ok"]!, answer.ToJsonString());
            Assert.Equal(2, answer["tables"]!.AsArray().Count);
            Assert.Empty(answer["targets"]!.AsArray());
            Assert.Contains("changeProcessing", (string)answer["runError"]!);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Two_mappings_of_one_table_share_its_sample_and_a_query_mapping_is_skipped()
    {
        var root = Draft(files:
        [
            ("config/replications/orders/table-mappings/orders-copy.yaml", MappingOf("orders").Replace("name: orders", "name: orders-copy", StringComparison.Ordinal)),
            ("config/replications/orders/table-mappings/open.yaml", "schemaVersion: 1\nname: open\nsources:\n- query: SELECT id FROM dbo.orders\ntargets:\n- schema: public\n  table: open_orders\nprimaryKey:\n- id"),
        ]);
        try
        {
            var read = SyncSampleSources.Of(root, "orders");

            Assert.Empty(read.Problems);
            var orders = read.Sources.Single(s => s.Name == "dbo.orders");
            Assert.Equal(["orders-copy", "orders"], orders.Mappings);
            Assert.Equal(2, read.Sources.Count);
            Assert.Contains(read.Skipped, s => s.StartsWith("open: it reads a query", StringComparison.Ordinal));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task A_table_the_cache_does_not_hold_names_its_mapping_file()
    {
        var root = Draft(files: [("config/replications/orders/table-mappings/lines.yaml", MappingOf("lines"))]);
        try
        {
            var answer = await WorkspaceSyncSamples.RunAsync(root, "orders", 1, 10, 50);

            Assert.False((bool)answer["ok"]!);
            Assert.Contains("config/replications/orders/table-mappings/lines.yaml: the source table dbo.lines is not in catalog-cache.yaml", (string)answer["error"]!);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task The_route_answers_the_sample_of_a_sync_draft_and_refuses_another_kind()
    {
        await using var server = await WorkspaceHarness.StartAsync();
        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"crm","kind":"sync"}""")).Response.StatusCode);
        var id = (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/crm/drafts", """{"name":"draft"}""")).Body!["id"]!;
        foreach (var (path, text) in new[]
        {
            ("config/connections/crm.yaml", "schema: connection/1\nname: crm\nengine: sqlserver\naddress:\n  host: crm.example.com\n  database: crm"),
            ("config/replications/sales/task.yaml", Task.Replace("name: orders", "name: sales", StringComparison.Ordinal)),
            ("config/replications/sales/table-mappings/customers.yaml", MappingOf("customers")),
            ("catalog-cache.yaml", Cache),
        })
        {
            var body = new JsonObject { ["content"] = text.ReplaceLineEndings("\n") + "\n" }.ToJsonString();
            var written = await server.AsAda(HttpMethod.Put, $"/api/v1/workspaces/crm/drafts/{id}/files/{path}", body);
            Assert.True(written.Response.IsSuccessStatusCode, written.Body?.ToJsonString());
        }

        var sampled = await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/crm/drafts/{id}/projects/crm/sync-sample", """{"replication":"sales","seed":3,"scale":5}""");
        var bad = await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/crm/drafts/{id}/projects/crm/sync-sample", """{"replication":"../x"}""");

        Assert.Equal(HttpStatusCode.OK, sampled.Response.StatusCode);
        Assert.True((bool)sampled.Body!["ok"]!, sampled.Body.ToJsonString());
        Assert.Equal(5, (long)Table(sampled.Body.AsObject(), "dbo.customers")["count"]!);
        Assert.Equal(HttpStatusCode.BadRequest, bad.Response.StatusCode);

        Assert.Equal(HttpStatusCode.Created, (await server.AsAdmin(HttpMethod.Post, "/api/v1/workspaces", """{"id":"mdm","kind":"store"}""")).Response.StatusCode);
        var store = (string)(await server.AsAda(HttpMethod.Post, "/api/v1/workspaces/mdm/drafts", """{"name":"draft"}""")).Body!["id"]!;
        var refused = await server.AsAda(HttpMethod.Post, $"/api/v1/workspaces/mdm/drafts/{store}/projects/mdm/sync-sample", """{"replication":"orders"}""");
        Assert.Equal(HttpStatusCode.Conflict, refused.Response.StatusCode);
    }
}
