using Apache.Arrow;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using Grpc.Core;

namespace DbDataKit.OdbcProxy.Tests;

public sealed class ProxyFixture : IAsyncLifetime
{
    public ProxyRig Rig { get; private set; } = null!;

    public async ValueTask InitializeAsync() => Rig = await ProxyRig.StartAsync();

    public async ValueTask DisposeAsync() => await Rig.DisposeAsync();
}

/// <summary>The proxy's protocol end to end: a TLS server on a loopback port with its suite certificate, a Runner's connection, and calls made by hand for what a connection never sends.</summary>
public sealed class ProxyTests(ProxyFixture fixture) : IClassFixture<ProxyFixture>
{
    private ProxyRig Rig => fixture.Rig;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private static async Task<List<RecordBatch>> ReadAll(IDatabaseResult result)
    {
        var batches = new List<RecordBatch>();
        await foreach (var batch in result.ReadBatchesAsync(Token)) batches.Add(batch);
        return batches;
    }

    [Fact]
    public async Task A_query_returns_its_rows_in_batches_with_parameters_bound()
    {
        // the sources here are DuckDB files, whose parameters are written $name; an ODBC source's are written @name
        await using var connection = await Rig.ConnectAsync("sales");
        await using var result = await connection.QueryAsync(
            new DatabaseCommand("SELECT id, region, amount FROM orders WHERE region = $region AND id <= $last ORDER BY id",
                new Dictionary<string, object?> { ["region"] = "east", ["last"] = 10000 }), batchRows: 1000, Token);

        Assert.Equal(["id", "region", "amount"], result.Schema.FieldsList.Select(f => f.Name));
        var batches = await ReadAll(result);
        Assert.True(batches.Count >= 5, $"{batches.Count} batches");
        Assert.All(batches, b => Assert.True(b.Length <= 1000));
        Assert.Equal(5000, batches.Sum(b => b.Length));
        Assert.Equal("east", ((StringArray)batches[0].Column(1)).GetString(0));
        Assert.Equal(2, ((Int32Array)batches[0].Column(0)).GetValue(0));
    }

    [Fact]
    public async Task The_batches_travel_compressed_with_zstd_by_default_and_a_caller_may_ask_for_lz4_or_none()
    {
        var query = new OdbcProxyQuery("sales", "SELECT id, region, amount FROM orders", BatchRows: 5000);
        using var calls = new RawCalls(Rig.Endpoint, await Rig.HandlerAsync());

        var plain = await calls.BodyBytesAsync(query, RawCalls.Headers(compression: "none"));
        var zstd = await calls.BodyBytesAsync(query, RawCalls.Headers());
        var lz4 = await calls.BodyBytesAsync(query, RawCalls.Headers(compression: "lz4"));

        Assert.True(zstd * 2 < plain, $"zstd sent {zstd} bytes of bodies, uncompressed {plain}");
        Assert.True(lz4 * 2 < plain, $"lz4 sent {lz4} bytes of bodies, uncompressed {plain}");

        // and the Runner's connection decodes the compressed batches
        await using var connection = await Rig.ConnectAsync("sales", compression: "zstd");
        await using var result = await connection.QueryAsync(new DatabaseCommand("SELECT id FROM orders"), 5000, Token);
        Assert.Equal(20000, (await ReadAll(result)).Sum(b => b.Length));
    }

    [Theory]
    [InlineData("INSERT INTO orders VALUES (0, 'north', 1)")]
    [InlineData("DELETE FROM orders")]
    [InlineData("{call refresh_orders}")]
    [InlineData("{? = call refresh_orders(?)}")]
    [InlineData("SELECT * INTO orders_copy FROM orders")]
    [InlineData("SELECT 1; DELETE FROM orders")]
    [InlineData("SELECT 1; SELECT 2")]
    [InlineData("WITH x AS (SELECT 1 AS a) UPDATE orders SET amount = 0")]
    [InlineData("CREATE TABLE t (a INT)")]
    public async Task A_statement_that_is_not_one_SELECT_is_refused_naming_the_rule(string sql)
    {
        await using var connection = await Rig.ConnectAsync("sales");

        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.QueryAsync(new DatabaseCommand(sql), cancellationToken: Token));

        Assert.Equal(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, OdbcProxyRules.NotASelect), refused.Failure);
        Assert.Contains("one SELECT", refused.Message, StringComparison.Ordinal);
        Assert.IsType<RpcException>(refused.InnerException);

        // nothing reached the source
        await using var check = await Rig.ConnectAsync("sales");
        await using var count = await check.QueryAsync(new DatabaseCommand("SELECT count(*) FROM orders"), cancellationToken: Token);
        Assert.Equal(20000L, ((Int64Array)(await ReadAll(count))[0].Column(0)).GetValue(0));
    }

    [Fact]
    public async Task A_write_or_a_statement_is_refused_on_the_connection_and_the_proxy_takes_no_upload()
    {
        await using var connection = await Rig.ConnectAsync("sales");
        var statement = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.ExecuteAsync(new DatabaseCommand("DELETE FROM orders"), Token));
        Assert.Equal(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, OdbcProxyRules.ReadOnly), statement.Failure);
        var write = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.WriteAsync(new DatabaseTable(null, "orders"), AsyncEnumerable.Empty<RecordBatch>(), Token));
        Assert.Equal(OdbcProxyRules.ReadOnly, write.Failure.Code);

        using var calls = new RawCalls(Rig.Endpoint, await Rig.HandlerAsync());
        var action = await Assert.ThrowsAsync<RpcException>(async () =>
        {
            using var call = calls.Client.DoAction(new Apache.Arrow.Flight.FlightAction("execute-nonquery", OdbcProxyProtocol.Serialize(new OdbcProxyQuery("sales", "DELETE FROM orders"))), RawCalls.Headers());
            while (await call.ResponseStream.MoveNext(Token)) { }
        });
        Assert.Equal(StatusCode.PermissionDenied, action.StatusCode);
        Assert.Equal(OdbcProxyRules.ReadOnly, action.Trailers.GetValue(OdbcProxyProtocol.RuleHeader));
    }

    [Fact]
    public async Task A_source_that_is_not_read_only_is_not_served()
    {
        await using var connection = await Rig.ConnectAsync("writable");
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.QueryAsync(new DatabaseCommand("SELECT 1"), cancellationToken: Token));
        Assert.Equal(OdbcProxyRules.ReadOnly, refused.Failure.Code);
    }

    [Fact]
    public async Task A_runner_of_a_group_the_policy_does_not_list_for_the_source_is_refused_naming_the_source_and_its_group()
    {
        // the policy lets the other group read sales only through proxies of another group, and hr not at all
        foreach (var source in new[] { "sales", "hr" })
        {
            await using var connection = await Rig.ConnectAsync(source, by: Rig.Stranger);
            var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.QueryAsync(new DatabaseCommand("SELECT 1"), cancellationToken: Token));
            Assert.Equal(OdbcProxyRules.NotAllowed, refused.Failure.Code);
            Assert.Contains($"'{source}'", refused.Message, StringComparison.Ordinal);
            Assert.Contains(ProxyRig.OtherGroup, refused.Message, StringComparison.Ordinal);
        }

        // the catalog is guarded the same way
        await using (var connection = await Rig.ConnectAsync("hr", by: Rig.Stranger))
            await Assert.ThrowsAsync<ConnectionApiException>(async () => { await foreach (var _ in connection.ReadCatalogAsync(cancellationToken: Token)) { } });
    }

    [Fact]
    public async Task The_console_reads_no_source_since_only_a_server_reads_one()
    {
        await using var connection = await Rig.ConnectAsync("sales", by: Rig.Console);
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.QueryAsync(new DatabaseCommand("SELECT id FROM orders"), cancellationToken: Token));
        Assert.Equal(OdbcProxyRules.NotAllowed, refused.Failure.Code);
        Assert.Contains("a console reads no source", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_caller_with_no_certificate_is_refused_naming_the_rule()
    {
        using var calls = new RawCalls(Rig.Endpoint, RawCalls.Bare(clientCertificate: null, Rig.ProxyCertificate));
        var refused = await calls.QueryFailsAsync(new OdbcProxyQuery("sales", "SELECT 1"), RawCalls.Headers());
        Assert.Equal(StatusCode.Unauthenticated, refused.StatusCode);
        Assert.Equal(OdbcProxyRules.NoCertificate, refused.Trailers.GetValue(OdbcProxyProtocol.RuleHeader));
    }

    [Fact]
    public async Task A_caller_whose_certificate_is_of_another_suite_does_not_get_past_the_handshake()
    {
        using var other = new DbDataKit.Trust.LocalSuiteIssuer();
        using var credential = other.Peer(DbDataKit.Trust.SuiteName.Of(DbDataKit.Trust.LocalSuiteIssuer.TestDomain, "runner", ProxyRig.Group, "runner-1"), "127.0.0.1");
        using var calls = new RawCalls(Rig.Endpoint, RawCalls.Bare(credential.WithKey(), Rig.ProxyCertificate));
        var refused = await calls.QueryFailsAsync(new OdbcProxyQuery("sales", "SELECT 1"), RawCalls.Headers());
        // the handshake fails, so the call never reaches the proxy's checks: no rule is named, and how the client reports it depends on the platform's TLS
        Assert.Contains(refused.StatusCode, new[] { StatusCode.Unavailable, StatusCode.Internal });
        Assert.Null(refused.Trailers.GetValue(OdbcProxyProtocol.RuleHeader));
    }

    [Fact]
    public async Task A_proxy_of_another_group_than_the_connection_names_is_not_called()
    {
        await using var connection = await OdbcProxyConnection.OpenAsync(Rig.Caller, Rig.Endpoint with { Group = "elsewhere" }, "sales", ct: Token);
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.QueryAsync(new DatabaseCommand("SELECT 1"), cancellationToken: Token));
        Assert.Equal(new ConnectionApiFailure(ConnectionApiFailureKind.Tls, "odbc-proxy-certificate"), refused.Failure);
    }

    [Fact]
    public async Task A_call_of_another_protocol_version_is_refused_naming_both()
    {
        using var calls = new RawCalls(Rig.Endpoint, await Rig.HandlerAsync());
        var refused = await calls.QueryFailsAsync(new OdbcProxyQuery("sales", "SELECT 1"), RawCalls.Headers(version: 1));
        Assert.Equal(StatusCode.FailedPrecondition, refused.StatusCode);
        Assert.Equal(OdbcProxyRules.Version, refused.Trailers.GetValue(OdbcProxyProtocol.RuleHeader));
        Assert.Contains("version 2", refused.Status.Detail, StringComparison.Ordinal);
        Assert.Contains("version 1", refused.Status.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_source_that_fails_reaches_the_caller_as_its_classified_kind_and_code_without_its_text()
    {
        await using var connection = await Rig.ConnectAsync("sales");
        var failed = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.QueryAsync(new DatabaseCommand("SELECT regoin FROM orders"), cancellationToken: Token));

        Assert.DoesNotContain("regoin", failed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("odbc-proxy-", failed.Failure.Code, StringComparison.Ordinal);
        var classified = Assert.IsType<DbDataKit.Connections.ConnectionFailureException>(failed.InnerException);
        var call = Assert.IsType<RpcException>(classified.InnerException);
        Assert.NotNull(call.Trailers.GetValue(DbDataKit.Connections.FlightSql.FailureTrailers.KindHeader));

        // the proxy kept the detail by the id the words name, with the driver's text, for an administrator of the proxy
        var id = call.Trailers.GetValue(DbDataKit.Connections.FlightSql.FailureTrailers.IdHeader);
        Assert.NotNull(id);
        Assert.Contains($"(failure {id} of the ODBC proxy '{Rig.Endpoint.Address.Authority}')", failed.Message, StringComparison.Ordinal);
        Assert.Equal(id, classified.Failure.FailureId);
        var detail = Rig.Failures.Find(id);
        Assert.NotNull(detail);
        Assert.Contains(detail.Exceptions, e => e.Message.Contains("regoin", StringComparison.Ordinal));
        Assert.Contains("the source 'sales'", detail.Where, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failure_of_a_joined_proxy_names_the_proxy_by_its_name_and_its_words_reach_the_caller_s_own_detail()
    {
        var endpoint = OdbcProxyEndpoint.Of(Rig.Joined[0]);
        await using var connection = await OdbcProxyConnection.OpenAsync(Rig.Caller, endpoint, "sales", ct: Token);
        var failed = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.QueryAsync(new DatabaseCommand("SELECT regoin FROM orders"), cancellationToken: Token));
        Assert.Contains($"of the ODBC proxy '{ProxyRig.ProxyName}')", failed.Message, StringComparison.Ordinal);

        // the caller's own service keeps its detail of the failure with the words, which name the proxy's id
        var kept = DbDataKit.Failures.FailureDetail.From(failed, "a test");
        Assert.Contains($"of the ODBC proxy '{ProxyRig.ProxyName}')", kept.Words, StringComparison.Ordinal);
        Assert.DoesNotContain("regoin", kept.Words, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_source_the_proxy_does_not_serve_is_refused_after_the_policy()
    {
        await using var connection = await Rig.ConnectAsync("finance");
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.QueryAsync(new DatabaseCommand("SELECT 1"), cancellationToken: Token));
        Assert.Equal(new ConnectionApiFailure(ConnectionApiFailureKind.NotFound, OdbcProxyRules.UnknownSource), refused.Failure);
    }

    [Fact]
    public async Task The_catalog_describes_the_sources_tables_with_their_columns_and_key()
    {
        await using var connection = await Rig.ConnectAsync("sales");
        var entries = new List<DatabaseCatalogEntry>();
        await foreach (var entry in connection.ReadCatalogAsync(new DatabaseCatalogRequest(Table: "orders"), Token)) entries.Add(entry);

        var orders = Assert.Single(entries);
        Assert.Equal(DatabaseObjectKind.Table, orders.Kind);
        Assert.Equal(["id", "region", "amount"], orders.Columns.FieldsList.Select(f => f.Name));
        Assert.Equal(["id"], orders.PrimaryKey);
        Assert.NotNull(orders.Columns.GetFieldByName("amount").Metadata?[DatabaseApi.NativeTypeKey]);
    }

    [Fact]
    public async Task The_server_facts_say_what_the_sources_database_is()
    {
        await using var connection = await Rig.ConnectAsync("sales");
        var facts = await connection.ReadServerFactsAsync(Token);
        Assert.Equal("DuckDB", facts.ProductName);
        Assert.False(string.IsNullOrEmpty(facts.ProductVersion));
    }
}
