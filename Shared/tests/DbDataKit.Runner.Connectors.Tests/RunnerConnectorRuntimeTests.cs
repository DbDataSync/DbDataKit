using DbDataKit.Connectors.Hosted;
using System.Collections.Concurrent;
using DbDataKit.Connections;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Connections.Api.Files;
using DbDataKit.Connections.Api.Http;
using DbDataKit.Connections.Files;
using DbDataKit.Connectors;
using DbDataKit.Outbound;
using DbDataKit.Runner.Connections;
using DbDataKit.Jobs;
using DbDataKit.Runner.Protocol.Server;
using DbDataKit.Secrets;
using DuckDB.NET.Data;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Runner.Connectors.Tests;

/// <summary>The connector runtime on its own, with no task process: what it opens, what it refuses before anything reaches a system, and what it records.</summary>
public sealed class RunnerConnectorRuntimeTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("dbdatakit-hosted-unit-").FullName;
    private readonly Audit _audit = new();
    private static readonly TaskRef Task1 = new("orders", "prod", "pull");

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp */ }
    }

    private sealed class Audit : IHostedCallAudit, IOutboundAudit
    {
        public ConcurrentQueue<HostedCall> Calls { get; } = new();

        public ConcurrentQueue<OutboundRefusal> Outbound { get; } = new();

        public void Record(HostedCall call) => Calls.Enqueue(call);

        public void Refused(OutboundRefusal refusal) => Outbound.Enqueue(refusal);
    }

    /// <summary>Answers a slot with a login when the runtime asks, as the runner's resolver does; the logins are in the test.</summary>
    private sealed class Logins(IReadOnlyDictionary<string, string> connectionStrings) : ISlotResolver
    {
        public IReadOnlyDictionary<string, string> Handles(TaskRef task, IReadOnlyList<ConnectionSlot> slots) => throw new NotSupportedException();

        public Task<IReadOnlyDictionary<string, string>> EnvironmentAsync(IReadOnlyDictionary<string, string> handles, IReadOnlyList<ConnectionSlot> slots, CancellationToken ct) => throw new NotSupportedException();

        public Task<ConnectionGrant> ResolveAsync(string slot, string connection, string role, CancellationToken ct) => System.Threading.Tasks.Task.FromResult(new ConnectionGrant
        {
            Slot = slot, Connection = connection, Role = role, AuthMode = "sql",
            ConnectionStringSecret = connectionStrings.TryGetValue(connection, out var cs) ? cs : null,
        });
    }

    private string Warehouse()
    {
        var file = Path.Combine(_root, "warehouse.duckdb");
        if (File.Exists(file)) return file;
        using var duck = new DuckDBConnection("Data Source=" + file);
        duck.Open();
        using var create = duck.CreateCommand();
        create.CommandText = "create table orders(id integer); insert into orders values (1), (2);";
        create.ExecuteNonQuery();
        return file;
    }

    private RunnerConnectorRuntime Runtime(IEnumerable<ConnectionDefinition> definitions, OutboundGate? gate = null, IReadOnlyDictionary<string, string>? connectionStrings = null, DbDataKit.Dialect.ISqlParser? parser = null) =>
        new(new InMemoryConnectionCatalog(definitions), new SecretResolverChain([new EnvSecretProvider(_ => null)]), new Logins(connectionStrings ?? new Dictionary<string, string>()), new ConnectorRuntimeOptions
        {
            Outbound = gate,
            Audit = _audit,
            SqlParser = parser,
            OpenFiles = (d, s, ct) => System.Threading.Tasks.Task.FromResult(FileConnector.Over(new PathFileStore(Directory.CreateDirectory(Path.Combine(_root, "files")).FullName), d.Name)),
        });

    private static HostedOpenRequest Open(string slot, string connection, ConnectionApiId api, string role = "default", bool dryRun = false) => new(Guid.NewGuid(), Task1, slot, connection, api, role, dryRun);

    private static async Task<ConnectionApiException> Refused(Func<Task> call) => await Assert.ThrowsAsync<ConnectionApiException>(call);

    [Fact]
    public async Task A_query_on_a_read_only_binding_must_be_one_select_and_a_statement_or_a_write_is_refused_before_the_database_sees_it()
    {
        var runtime = Runtime([new ConnectionDefinition { Name = "wh", Engine = EngineNames.DuckDb, Address = new AddressSpec { Database = Warehouse() } }]);
        var hosted = await runtime.OpenAsync(Open("warehouse", "wh", DatabaseApi.Id, role: "read"), CancellationToken.None);
        Assert.True(hosted.ReadOnly);
        await using var db = (IDatabaseConnection)hosted.Connection;

        await using (var result = await db.QueryAsync(new DatabaseCommand("select count(*) from orders")))
            await foreach (var batch in result.ReadBatchesAsync()) Assert.Equal(1, batch.Length);
        foreach (var text in new[] { "delete from orders", "select 1; drop table orders", "with x as (select 1) delete from orders" })
            Assert.Equal("binding-read-only", (await Refused(() => db.QueryAsync(new DatabaseCommand(text)))).Failure.Code);
        Assert.Equal("binding-read-only", (await Refused(() => db.ExecuteAsync(new DatabaseCommand("update orders set id = 3")))).Failure.Code);

        await using var check = new DuckDBConnection("Data Source=" + Warehouse());
        check.Open();
        using var count = check.CreateCommand();
        count.CommandText = "select count(*) from orders";
        Assert.Equal(2L, Convert.ToInt64(count.ExecuteScalar()));
        Assert.Equal(4, _audit.Calls.Count(c => c is { Operation: "database.query" or "database.execute", Outcome: HostedCallOutcome.Refused, FailureCode: "binding-read-only" }));
        Assert.Contains(_audit.Calls, c => c is { Operation: "database.read", Rows: 1 });
    }

    /// <summary>
    /// `next value for` advances a sequence in a statement that is lexically one SELECT with no word that writes. The lexical check alone sends it to the database; with polyglot-sql's parse, which finds the
    /// sequence call, the read-only binding refuses it before the database sees it, and a plain query still runs.
    /// </summary>
    [Fact]
    public async Task A_statement_the_lexical_check_lets_through_and_polyglot_parses_as_a_write_is_refused_on_a_read_only_binding()
    {
        if (!DbDataKit.Sql.Polyglot.PolyglotSql.IsAvailable())
        {
            Assert.False(string.Equals(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_REQUIRE_POLYGLOT"), "true", StringComparison.OrdinalIgnoreCase),
                "The polyglot library is required (DBDATAKIT_TEST_REQUIRE_POLYGLOT=true) but does not load. Run DbDataBuild/scripts/fetch-native.sh.");
            Assert.Skip("The polyglot library is not here: run DbDataBuild/scripts/fetch-native.sh.");
        }

        var definitions = new[] { new ConnectionDefinition { Name = "wh", Engine = EngineNames.DuckDb, Access = AccessMode.Readonly, Address = new AddressSpec { Database = Warehouse() } } };
        const string advance = "select next value for order_ids";

        var lexical = Runtime(definitions);
        await using (var db = (IDatabaseConnection)(await lexical.OpenAsync(Open("warehouse", "wh", DatabaseApi.Id), CancellationToken.None)).Connection)
        {
            var reached = await Assert.ThrowsAnyAsync<Exception>(async () =>
            {
                await using var result = await db.QueryAsync(new DatabaseCommand(advance));
                await foreach (var _ in result.ReadBatchesAsync()) { }
            });
            Assert.False(reached is ConnectionApiException { Failure.Code: "binding-read-only" }, "the lexical check alone refused it: " + reached.Message);
        }

        var parsed = Runtime(definitions, parser: new DbDataKit.Sql.Polyglot.PolyglotStatementParser());
        await using (var db = (IDatabaseConnection)(await parsed.OpenAsync(Open("warehouse", "wh", DatabaseApi.Id), CancellationToken.None)).Connection)
        {
            var refused = await Refused(() => db.QueryAsync(new DatabaseCommand(advance)));
            Assert.Equal("binding-read-only", refused.Failure.Code);
            Assert.Contains("the parser did not classify it as a single SELECT", refused.Message);
            await using var result = await db.QueryAsync(new DatabaseCommand("select count(*) from orders"));
            await foreach (var batch in result.ReadBatchesAsync()) Assert.Equal(1, batch.Length);
        }

        Assert.Contains(_audit.Calls, c => c is { Operation: "database.query", Outcome: HostedCallOutcome.Refused, FailureCode: "binding-read-only" });
    }

    [Fact]
    public async Task A_dry_run_refuses_what_changes_a_system_and_still_reads()
    {
        var runtime = Runtime([new ConnectionDefinition { Name = "drop", Kind = ConnectionKinds.Sftp, FileServer = new FileServerSpec { Host = "files.example" } }]);
        var hosted = await runtime.OpenAsync(Open("drop", "drop", FilesApi.Id, dryRun: true), CancellationToken.None);
        await using var files = (IFilesConnection)hosted.Connection;
        Assert.Empty(await files.ListAsync());
        Assert.Equal("dry-run", (await Refused(() => files.WriteAsync("a.txt", new MemoryStream([1, 2, 3])))).Failure.Code);
        Assert.Equal("dry-run", (await Refused(() => files.DeleteAsync("a.txt"))).Failure.Code);
        Assert.False(File.Exists(Path.Combine(_root, "files", "a.txt")));
    }

    [Fact]
    public async Task A_slot_opens_only_as_the_api_its_connection_serves_and_a_write_login_is_refused_on_a_read_only_connection()
    {
        var runtime = Runtime([
            new ConnectionDefinition { Name = "wh", Engine = EngineNames.DuckDb, Access = AccessMode.Readonly, Address = new AddressSpec { Database = Warehouse() } },
            new ConnectionDefinition { Name = "drop", Kind = ConnectionKinds.Sftp, FileServer = new FileServerSpec { Host = "files.example" } },
        ]);
        Assert.Equal("api-mismatch", (await Refused(() => runtime.OpenAsync(Open("warehouse", "wh", HttpApi.Id), CancellationToken.None))).Failure.Code);
        Assert.Equal("api-mismatch", (await Refused(() => runtime.OpenAsync(Open("drop", "drop", DatabaseApi.Id), CancellationToken.None))).Failure.Code);
        Assert.Equal("binding-read-only", (await Refused(() => runtime.OpenAsync(Open("warehouse", "wh", DatabaseApi.Id, role: "write"), CancellationToken.None))).Failure.Code);
        Assert.Equal("connection-unknown", (await Refused(() => runtime.OpenAsync(Open("gone", "gone", DatabaseApi.Id), CancellationToken.None))).Failure.Code);
        Assert.Contains(_audit.Calls, c => c is { Operation: "open", Outcome: HostedCallOutcome.Refused, FailureCode: "binding-read-only" });
        Assert.Contains(_audit.Calls, c => c is { Operation: "open", Outcome: HostedCallOutcome.Failed, FailureCode: "api-mismatch" });
    }

    [Fact]
    public async Task A_database_whose_secret_names_another_host_or_an_unlisted_one_is_refused_before_it_connects_and_both_addresses_are_audited()
    {
        var gate = new OutboundGate(OutboundList.Parse(["tcp://db.example:5432"], "test"), "runner", _audit);
        var definitions = new[]
        {
            new ConnectionDefinition { Name = "moved", Engine = EngineNames.Postgres, Address = new AddressSpec { Host = "db.example", Port = 5432, Database = "d" } },
            new ConnectionDefinition { Name = "other", Engine = EngineNames.Postgres, Address = new AddressSpec { Host = "other.example", Database = "d" } },
            new ConnectionDefinition { Name = "listed", Engine = EngineNames.Postgres, Address = new AddressSpec { Host = "db.example", Database = "d" } },
        };
        var runtime = Runtime(definitions, gate, new Dictionary<string, string>
        {
            ["moved"] = "Host=evil.example;Port=5432;Database=d;Username=u;Password=pw-1",
            ["other"] = "Host=other.example;Port=5432;Database=d;Username=u;Password=pw-2",
            ["listed"] = "Host=db.example;Port=5432;Database=d;Username=u;Password=pw-3;Timeout=1",
        });

        var mismatch = await Refused(() => runtime.OpenAsync(Open("a", "moved", DatabaseApi.Id), CancellationToken.None));
        Assert.Equal("outbound-mismatch", mismatch.Failure.Code);
        Assert.Contains("evil.example:5432", mismatch.Message);
        Assert.Contains("db.example:5432", mismatch.Message);
        Assert.DoesNotContain("pw-1", mismatch.Message);
        Assert.Equal("outbound-refused", (await Refused(() => runtime.OpenAsync(Open("b", "other", DatabaseApi.Id), CancellationToken.None))).Failure.Code);
        Assert.Contains(_audit.Outbound, r => r is { Host: "evil.example", Stored: "db.example:5432", Operation: RunnerConnectorRuntime.OutboundOperation });
        Assert.Contains(_audit.Outbound, r => r is { Host: "other.example", Port: 5432 });

        // a listed address passes the check: the failure that follows is the connection's own (nothing listens there), never a refusal
        var unreachable = await Assert.ThrowsAsync<ConnectionApiException>(() => runtime.OpenAsync(Open("c", "listed", DatabaseApi.Id), CancellationToken.None));
        Assert.NotEqual(ConnectionApiFailureKind.Permission, unreachable.Failure.Kind);
    }

    [Fact]
    public async Task Flight_sql_and_odbc_connections_are_checked_against_the_outbound_list_by_the_address_in_their_connection_string()
    {
        var gate = new OutboundGate(OutboundList.Parse(["tcp://127.0.0.1:1", "tcp://db.example:1433"], "test"), "runner", _audit);
        var definitions = new[]
        {
            new ConnectionDefinition { Name = "lake", Engine = EngineNames.FlightSql },
            new ConnectionDefinition { Name = "far-lake", Engine = EngineNames.FlightSql },
            new ConnectionDefinition { Name = "named", Engine = EngineNames.Odbc },
            new ConnectionDefinition { Name = "far-odbc", Engine = EngineNames.Odbc },
            new ConnectionDefinition { Name = "moved-odbc", Engine = EngineNames.Odbc, Address = new AddressSpec { Host = "db.example", Port = 1433 } },
        };
        var runtime = Runtime(definitions, gate, new Dictionary<string, string>
        {
            ["lake"] = "grpc://127.0.0.1:1;user=u;password=pw-1",
            ["far-lake"] = "grpc+tls://flight.example:31337;token=pw-2",
            ["named"] = "DSN=warehouse;UID=u;PWD=pw-3",
            ["far-odbc"] = "Driver={ODBC Driver 18 for SQL Server};Server=tcp:other.example,1433;UID=u;PWD=pw-4",
            ["moved-odbc"] = "Driver={ODBC Driver 18 for SQL Server};Server=evil.example;UID=u;PWD=pw-5",
        });

        Assert.Equal("outbound-refused", (await Refused(() => runtime.OpenAsync(Open("a", "far-lake", DatabaseApi.Id), CancellationToken.None))).Failure.Code);
        Assert.Contains(_audit.Outbound, r => r is { Host: "flight.example", Port: 31337 });
        Assert.Equal("outbound-refused", (await Refused(() => runtime.OpenAsync(Open("b", "far-odbc", DatabaseApi.Id), CancellationToken.None))).Failure.Code);
        Assert.Contains(_audit.Outbound, r => r is { Host: "other.example", Port: 1433 });
        var mismatch = await Refused(() => runtime.OpenAsync(Open("c", "moved-odbc", DatabaseApi.Id), CancellationToken.None));
        Assert.Equal("outbound-mismatch", mismatch.Failure.Code);
        Assert.Contains("evil.example:1433", mismatch.Message);
        Assert.DoesNotContain("pw-5", mismatch.Message);

        // a DSN keeps its server in the driver manager's settings, so the runner cannot check it while a list limits it
        var unknown = await Refused(() => runtime.OpenAsync(Open("d", "named", DatabaseApi.Id), CancellationToken.None));
        Assert.Equal("outbound-unknown", unknown.Failure.Code);
        Assert.DoesNotContain("pw-3", unknown.Message);

        // a listed address passes the check: the failure that follows is the connection's own (nothing listens there), never a refusal
        var unreachable = await Assert.ThrowsAsync<ConnectionApiException>(() => runtime.OpenAsync(Open("e", "lake", DatabaseApi.Id), CancellationToken.None));
        Assert.NotEqual(ConnectionApiFailureKind.Permission, unreachable.Failure.Kind);
    }

    [Fact]
    public void A_file_store_goes_where_its_server_or_endpoint_says()
    {
        Assert.Equal(new OutboundDestination("files.example", 22), HostedDestinations.FileStore(new ConnectionDefinition { Name = "a", Kind = ConnectionKinds.Sftp, FileServer = new FileServerSpec { Host = "Files.Example" } }));
        Assert.Equal(new OutboundDestination("ftp.example", 990), HostedDestinations.FileStore(new ConnectionDefinition { Name = "b", Kind = ConnectionKinds.Ftps, FileServer = new FileServerSpec { Host = "ftp.example", FtpsMode = "implicit" } }));
        Assert.Equal(new OutboundDestination("drops.s3.eu-west-1.amazonaws.com", 443), HostedDestinations.FileStore(new ConnectionDefinition
        {
            Name = "c", Kind = ConnectionKinds.S3, Endpoint = "https://s3.eu-west-1.amazonaws.com", ObjectStore = new ObjectStoreSpec { Bucket = "drops" },
        }));
        Assert.Equal(new OutboundDestination("minio.internal", 9000), HostedDestinations.FileStore(new ConnectionDefinition
        {
            Name = "d", Kind = ConnectionKinds.S3, Endpoint = "http://minio.internal:9000", ObjectStore = new ObjectStoreSpec { Bucket = "drops", PathStyle = true },
        }));
        Assert.Equal(new OutboundDestination("db.example", 1433), HostedDestinations.Database(new ConnectionDefinition { Name = "e", Engine = EngineNames.SqlServer, Address = new AddressSpec { Host = @"DB.example\SQL2022" } }));
    }

    [Fact]
    public async Task An_http_connection_to_a_host_off_the_list_is_refused_when_it_opens()
    {
        var gate = new OutboundGate(OutboundList.Parse(["https://api.example"], "test"), "runner", _audit);
        var runtime = Runtime([new ConnectionDefinition { Name = "far", Kind = ConnectionKinds.Http, Endpoint = "https://far.example/v1/" }], gate);
        var refused = await Refused(() => runtime.OpenAsync(Open("far", "far", HttpApi.Id), CancellationToken.None));
        Assert.Equal("outbound-refused", refused.Failure.Code);
        Assert.Contains(_audit.Calls, c => c is { Operation: "open", Outcome: HostedCallOutcome.Refused, FailureCode: "outbound-refused", Binding.Slot: "far" });
    }

    [Fact]
    public async Task An_open_http_connection_is_refused_naming_the_setting_until_an_administrator_allows_it()
    {
        var open = ConnectionDefinitionLoader.LoadHttpConnection("schema: connection/2\nkind: http\nname: anywhere\nendpoint: https://api.example/v1\nhosts:\n  extra: [\"*\"]\n", "connections/anywhere.yml").Require();
        var refused = await Refused(() => Runtime([open]).OpenAsync(Open("anywhere", "anywhere", HttpApi.Id), CancellationToken.None));
        Assert.Equal((ConnectionApiFailureKind.Permission, "any-host-not-allowed"), (refused.Failure.Kind, refused.Failure.Code));
        Assert.Contains("connections.allow_any_host: true in the Runner's server.yaml", refused.Message, StringComparison.Ordinal);
        Assert.Contains(_audit.Calls, c => c is { Operation: "open", Outcome: HostedCallOutcome.Refused, FailureCode: "any-host-not-allowed", Binding.Slot: "anywhere" });

        var allowed = new RunnerConnectorRuntime(new InMemoryConnectionCatalog([open]), new SecretResolverChain([new EnvSecretProvider(_ => null)]), new Logins(new Dictionary<string, string>()),
            new ConnectorRuntimeOptions { Audit = _audit, AllowAnyHost = true });
        var connection = await allowed.OpenAsync(Open("anywhere", "anywhere", HttpApi.Id), CancellationToken.None);
        Assert.Equal(HttpApi.Id, connection.Api);
        await connection.Connection.DisposeAsync();
    }
}
