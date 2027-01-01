using DbDataKit.Config.Git;
using DbDataKit.Connections;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Jobs;
using DbDataKit.Jobs.Api;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.Drivers.Generic;
using DbDataKit.Sync.Engine.Runner;
using DbDataKit.Sync.TestSupport;
using LibGit2Sharp;
using Xunit;
using AuthMode = DbDataKit.Sync.Core.Config.AuthMode;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Sync.Engine.Tests.Runner;

/// <summary>
/// A Sync source read through the ODBC proxy (Design: DbDataRunner/README.md#how-a-sync-sets-tasks-open-their-connections): the replication's connection is bound to an <c>odbc</c> connection with an <c>odbc_proxy</c>
/// section, the Runner opens it for the task as a database connection, and the set's reader reads it through that. A DuckDB file stands in for the Windows data source behind the proxy.
/// </summary>
public sealed class OdbcProxySourceTests : IAsyncLifetime
{
    private const string ProxyDefinition = "schema: connection/2\nname: sales-access\nengine: odbc\naccess: readonly\nodbc_proxy: { proxy: winsrv01, source: sales }\n";
    private static readonly GitAuthor Author = new("Test", "test@example.com");
    private readonly string _root = Directory.CreateTempSubdirectory("dbdatasync-odbc-proxy-").FullName;
    private string ConfigRoot => Path.Combine(_root, "config");
    private string SourceFile => Path.Combine(_root, "sales.duckdb");
    private readonly List<string> _hosted = [];

    public async ValueTask InitializeAsync()
    {
        Repository.Init(_root);
        var config = new ConfigRepository(ConfigRoot, new GitCommitService(_root), SecretStore.ForProviders(new InMemorySecretProvider()));
        config.SaveConnection(new ConnectionInput { Name = "legacy", DriverType = DriverIds.Odbc, OdbcProxy = new OdbcProxySpec { Proxy = "winsrv01", Source = "sales" }, AuthMode = AuthMode.None }, Author);

        await using var seed = await DbDataKit.Connectors.DatabaseConnector.OpenAsync(Context(AccessMode.Readwrite));
        await seed.ExecuteAsync(new DatabaseCommand("CREATE TABLE orders (id INTEGER PRIMARY KEY, customer VARCHAR NOT NULL, amount DECIMAL(10,2))"));
        await seed.ExecuteAsync(new DatabaseCommand("INSERT INTO orders VALUES (1, 'Ada', 12.50), (2, 'Grace', 7.25), (3, 'Edsger', NULL)"));
    }

    public ValueTask DisposeAsync()
    {
        GitTempDirectory.DeleteRecursively(_root);
        return ValueTask.CompletedTask;
    }

    private ConnectionContext Context(AccessMode access) => new()
    {
        Definition = new ConnectionDefinition { Name = "sales", Engine = EngineNames.DuckDb, Access = access, Address = new AddressSpec { Database = SourceFile } },
    };

    private static ConnectionGrant Grant() => new() { Slot = "legacy", Connection = "sales-access", Engine = EngineNames.Odbc, ReadOnly = true, Definition = ProxyDefinition };

    /// <summary>What the Runner does for a slot bound to a proxy connection: it opens the connection itself and hands the task the open connection.</summary>
    private async Task<IDatabaseConnection> OpenHostedAsync(string slot, CancellationToken ct)
    {
        _hosted.Add(slot);
        return await DbDataKit.Connectors.DatabaseConnector.OpenAsync(Context(AccessMode.Readonly), cancellationToken: ct);
    }

    [Fact]
    public async Task ASourceBoundToAnOdbcProxyConnection_IsReadThroughTheConnectionTheRunnerOpens()
    {
        var ct = TestContext.Current.CancellationToken;
        var (config, _) = await ChannelConnections.OpenAsync(ConfigRoot, ["legacy"], (_, _) => Task.FromResult(Grant()), ct, OpenHostedAsync);
        var connection = config.LoadConnection("legacy");
        Assert.Equal((DriverIds.Odbc, "winsrv01", (string?)null, AuthMode.None), (connection.DriverType, connection.OdbcProxy?.Proxy, connection.Host, connection.AuthMode));

        var driver = new OdbcProxyDriver();
        await using var source = driver.CreateConnection(connection, credential: null);
        await source.OpenAsync(ct);
        Assert.Equal(["legacy"], _hosted);
        Assert.True((await driver.TestAsync(source, ct)).Succeeded);

        var columns = await driver.ListColumnsAsync(source, "", "main", "orders", ct);
        Assert.Equal(["id", "customer", "amount"], columns.Select(c => c.Name));
        Assert.True(columns[0].IsPrimaryKey);

        var sourceColumns = columns.Select(c => new CachedColumn(c.Name, c.NativeType, c.IsNullable, c.IsPrimaryKey, c.IsIdentity)).ToList();
        var read = await driver.Readers.Single(r => r.Kind == GenericDriverKinds.BatchReload).ReadChangesAsync(
            source, new SourceTableRef { ConnectionName = "legacy", Database = "", Schema = "main", Table = "orders" }, previousWatermark: null, ReadIntent.InitialLoad,
            [new ColumnMapping { SourceColumn = "id", TargetColumn = "id" }, new ColumnMapping { SourceColumn = "customer", TargetColumn = "customer" }, new ColumnMapping { SourceColumn = "amount", TargetColumn = "amount" }],
            "orders", sourceColumns, [], new Dictionary<string, IReadOnlyList<CachedColumn>>(), new Dictionary<string, string>(), ct);
        var rows = new List<string>();
        await foreach (var row in read.Rows.WithCancellation(ct)) rows.Add(FormattableString.Invariant($"{row["id"]}|{row["customer"]}|{(row["amount"] is { } amount ? Convert.ToDecimal(amount, System.Globalization.CultureInfo.InvariantCulture).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : "")}"));

        Assert.Equal(["1|Ada|12.50", "2|Grace|7.25", "3|Edsger|"], rows.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AProxySourceTheTaskCannotAskTheRunnerToOpen_IsRefusedNamingTheSlot_AndTheDriverOpensNothingOfItsOwn()
    {
        var ct = TestContext.Current.CancellationToken;
        var refused = await Assert.ThrowsAsync<TaskFailureException>(() => ChannelConnections.OpenAsync(ConfigRoot, ["legacy"], (_, _) => Task.FromResult(Grant()), ct));
        Assert.Equal("The connection 'legacy' (slot 'legacy') is bound to 'sales-access' in this channel, and it is read through the ODBC proxy, which only the Runner opens, and this task cannot ask it to.", refused.Message);

        // the definition's own connection, outside a Runner task: the proxy holds the address and login, so there is nothing to open
        var own = ConfigRepository.ReadOnly(ConfigRoot, SecretStore.ForProviders()).LoadConnection("legacy");
        var unopened = Assert.Throws<NotSupportedException>(() => new OdbcProxyDriver().CreateConnection(own, null));
        Assert.Contains("reads only through the ODBC proxy, in a Runner task", unopened.Message);
    }

    [Fact]
    public void ABoundConnectionsDefinition_GivesItsTlsTimeoutsAndProperties()
    {
        var text = "schema: connection/2\nname: dw-test\nengine: sqlserver\naddress: { host: sql-test, port: 14330, database: dw_test }\nauth: { mode: integrated }\n"
            + "tls: { encrypt: true, verify: false }\ntimeouts: { command_s: 900 }\nproperties: { Packet Size: 8192 }\n";
        var grant = new ConnectionGrant { Slot = "conn_dw", Connection = "dw-test", Engine = EngineNames.SqlServer, Host = "sql-test", Port = 14330, Database = "dw_test", AuthMode = "integrated", Definition = text };
        var defined = new ConnectionConfig { Name = "dw", DriverType = DriverIds.MsSql, Host = "sql-prod", Database = "dw", AuthMode = AuthMode.IntegratedAuth, Properties = new() { ["applicationName"] = "sync" } };

        var bound = ChannelConnections.Bound("dw", "conn_dw", defined, grant);

        Assert.NotNull(bound.Bound);
        Assert.True(bound.BoundTls);
        Assert.Equal((true, false), (bound.Bound!.Tls.Encrypt, bound.Bound.Tls.Verify));
        Assert.Equal(((int?)null, (int?)900), (bound.ConnectTimeoutSeconds, bound.CommandTimeoutSeconds));
        Assert.Equal(("8192", "sync"), (bound.Properties["Packet Size"], bound.Properties["applicationName"]));
    }
}
