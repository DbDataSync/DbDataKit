using Apache.Arrow;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.OdbcProxy.Tests;

/// <summary>
/// The proxy reading a real ODBC data source: SQL Server through Microsoft's ODBC Driver 18 (scripts/install-odbc.sh installs it), with the connection
/// string in DBDATAKIT_TEST_MSSQL_ODBC (testenv/testenv.sh up mssql, then testenv/testenv.sh env); skipped without it.
/// </summary>
public sealed class OdbcSourceTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_sql_server_source_is_read_through_its_odbc_driver_and_a_write_is_refused()
    {
        var connectionString = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_MSSQL_ODBC");
        Assert.SkipWhen(string.IsNullOrEmpty(connectionString), "Start SQL Server (testenv/testenv.sh up mssql) and set DBDATAKIT_TEST_MSSQL_ODBC (testenv/testenv.sh env).");

        var source = new OdbcProxySource("warehouse", new ConnectionContext
        {
            Definition = new ConnectionDefinition { Name = "warehouse", Engine = EngineNames.Odbc, Access = AccessMode.Readonly, Tls = new TlsSpec { TrustServerCertificate = true } },
            Login = new ResolvedLogin(LoginRole.Default, AuthMode.Sql, "env:DBDATAKIT_TEST_MSSQL_ODBC") { ConnectionString = DbDataKit.Secrets.SecretValue.From(connectionString!) },
        });
        await using var rig = await ProxyRig.StartAsync(rows: 10, extra: source);
        await using var connection = await rig.ConnectAsync("warehouse");

        await using (var result = await connection.QueryAsync(new DatabaseCommand("SELECT name FROM sys.databases WHERE name = @name",
            new Dictionary<string, object?> { ["name"] = "tempdb" }), cancellationToken: Token))
        {
            var rows = new List<string?>();
            await foreach (var batch in result.ReadBatchesAsync(Token))
                for (var i = 0; i < batch.Length; i++) rows.Add(((StringArray)batch.Column(0)).GetString(i));
            Assert.Equal(["tempdb"], rows);
        }

        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() =>
            connection.QueryAsync(new DatabaseCommand("SELECT name INTO #copied FROM sys.databases"), cancellationToken: Token));
        Assert.Equal(OdbcProxyRules.NotASelect, refused.Failure.Code);

        // the driver says how it quotes names, as the Gateway's dialect of an ODBC source needs
        var facts = await connection.ReadServerFactsAsync(Token);
        Assert.Contains("SQL Server", facts.ProductName, StringComparison.Ordinal);
        Assert.Equal("\"", facts.QuoteOpen);

        // the driver's failure reaches the caller as its kind and SQLSTATE and the id of the detail the proxy keeps, without the driver's words, which name the column
        var failed = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.QueryAsync(new DatabaseCommand("SELECT regoin FROM sys.databases"), cancellationToken: Token));
        Assert.StartsWith("The request or statement was not accepted. [42S22/207] (failure ", failed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("regoin", failed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("regoin", failed.InnerException!.Message, StringComparison.Ordinal);
    }
}
