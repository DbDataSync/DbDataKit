using DbDataKit.Jobs;
using DbDataKit.Jobs.Api;
using DbDataKit.Sync.Core.Config;
using DbDataKit.Sync.Core.Secrets;
using DbDataKit.Sync.Drivers.Abstractions;
using DbDataKit.Sync.State;
using DbDataKit.Sync.Engine.Runner;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace DbDataKit.Sync.Engine.Tests.Runner;

/// <summary>The parts of the set's trial that need no engine: how a bound connection stands in for the definition's, the row limit, and a state that never moves a position.</summary>
public sealed class TrialTests
{
    private static ConnectionConfig Defined(string driver = DriverIds.MsSql) => new()
    {
        Name = "dw", DriverType = driver, Host = "sql-prod", Port = 1433, Database = "dw", AuthMode = AuthMode.SqlAuth, UserId = "svc_read",
        CredentialSecretRef = SecretRefs.ForConnection("dw"), RunUserId = "svc_run", RunCredentialSecretRef = SecretRefs.ForConnectionRun("dw"),
        Properties = new Dictionary<string, string> { ["TrustServerCertificate"] = "true" },
    };

    private static ConnectionGrant Grant(string engine = DbDataKit.Dialect.EngineNames.SqlServer, string authMode = "sql", string? user = "svc_test", string? password = "pw", string? host = "sql-test", string? database = "dw_test", string? connectionString = null) => new()
    {
        Slot = "conn_dw", Connection = "dw-test", Engine = engine, Host = host, Port = 14330, Database = database!, ConnectionString = connectionString, AuthMode = authMode, User = user, Password = password,
    };

    [Fact]
    public void ABoundConnection_TakesTheGrantsAddressAndLogin_AndKeepsTheDefinitionsDriverAndProperties()
    {
        var connection = ChannelConnections.Bound("dw", "conn_dw", Defined(), Grant());

        Assert.Equal(("sql-test", (int?)14330, "dw_test", "svc_test", AuthMode.SqlAuth), (connection.Host, connection.Port, connection.Database, connection.UserId, connection.AuthMode));
        Assert.Equal(SecretRefs.ForConnection("dw"), connection.CredentialSecretRef);
        Assert.False(connection.HasRunLogin);
        Assert.Equal(DriverIds.MsSql, connection.DriverType);
        Assert.Equal("true", connection.Properties["TrustServerCertificate"]);
    }

    [Fact]
    public void ABindingByConnectionString_NeverKeepsTheDefinitionsDatabase()
    {
        var grant = Grant(host: null, database: "", connectionString: "Server=sql-test;Database=dw_test");

        var connection = ChannelConnections.Bound("dw", "conn_dw", Defined(), grant);

        // the bound string's database, not `dw`: a channel bound to a test database never reaches the definition's
        Assert.Null(connection.Database);
        Assert.Equal("dw_test", connection.TableDatabase());
    }

    [Fact]
    public void AConnectionBoundToAnotherEngine_OrWithNoPassword_OrWithATokenLogin_IsRefusedNamingTheSlot()
    {
        var engine = Assert.Throws<TaskFailureException>(() => ChannelConnections.Bound("dw", "conn_dw", Defined(), Grant(engine: DbDataKit.Dialect.EngineNames.Postgres)));
        Assert.Equal("The connection 'dw' (slot 'conn_dw') is bound to 'dw-test' in this channel, and it is a postgres connection, and the replication's connection is sqlserver.", engine.Message);

        var password = Assert.Throws<TaskFailureException>(() => ChannelConnections.Bound("dw", "conn_dw", Defined(), Grant(password: null)));
        Assert.Contains("no user and password", password.Message);

        var token = Assert.Throws<TaskFailureException>(() => ChannelConnections.Bound("dw", "conn_dw", Defined(), Grant(authMode: "token")));
        Assert.Contains("signs in with a token login", token.Message);

        var address = Assert.Throws<TaskFailureException>(() => ChannelConnections.Bound("dw", "conn_dw", Defined(), Grant(host: null)));
        Assert.Contains("names no host and no connection string", address.Message);
        Assert.All(new[] { engine, password, token, address }, e => Assert.Equal(TaskFailureKind.Permanent, e.Kind));
    }

    [Fact]
    public void AnIntegratedLogin_CarriesNoUserOrSecret()
    {
        var connection = ChannelConnections.Bound("dw", "conn_dw", Defined(), Grant(authMode: "integrated", user: null, password: null));

        Assert.Equal(AuthMode.IntegratedAuth, connection.AuthMode);
        Assert.Null(connection.UserId);
        Assert.Null(connection.CredentialSecretRef);
    }

    [Fact]
    public async Task AtMost_StopsReadingOnceItHasItsRows()
    {
        var read = 0;
        async IAsyncEnumerable<ChangeRow> Rows()
        {
            var schema = new ChangeSchema(["Id"]);
            for (var i = 0; i < 1000; i++)
            {
                read++;
                await Task.Yield();
                yield return new ChangeRow(ChangeOperation.Insert, schema, [i]);
            }
        }

        var taken = new List<ChangeRow>();
        await foreach (var row in Rows().AtMost(5, CancellationToken.None)) taken.Add(row);

        Assert.Equal([0, 1, 2, 3, 4], taken.Select(r => (int)r.Values[0]!));
        Assert.Equal(5, read);
        await foreach (var _ in Rows().AtMost(0, CancellationToken.None)) Assert.Fail("a limit of 0 takes no row");
    }

    [Fact]
    public void TheTrialsState_RecordsEachPassesOutcome_AndRefusesEveryCallThatWouldReadOrMoveAPosition()
    {
        var state = new TrialRunnerState(NullLogger.Instance);
        var run = Guid.NewGuid();
        state.CompleteRun(run, RunStatus.Succeeded, 10, 10, null);

        var outcome = state.TakeOutcome(run)!;
        Assert.Equal((RunStatus.Succeeded, 10L, 10L), (outcome.Status, outcome.RowsRead, outcome.RowsWritten));
        Assert.Null(state.TakeOutcome(run));
        Assert.True(state.TryAcquireLock("orders", RunKind.BulkLoad, "lines", run));
        Assert.Throws<InvalidOperationException>(() => state.GetWatermark("orders", "lines", "src"));
        Assert.Throws<InvalidOperationException>(() => state.SetWatermark("orders", "lines", "src", "42"));
        Assert.Throws<InvalidOperationException>(() => state.RequestInitialLoad("orders", "lines", "src", "42", null));
        Assert.Throws<InvalidOperationException>(() => state.TryClaimNext("orders", "w", RunLane.BulkLoad));
    }
}
