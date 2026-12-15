using Apache.Arrow;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Web.Trust;
using Grpc.Core;

namespace DbDataKit.OdbcProxy.Tests;

public sealed class ProxyFixture : IAsyncLifetime
{
    public ProxyRig Rig { get; private set; } = null!;

    public async ValueTask InitializeAsync() => Rig = await ProxyRig.StartAsync();

    public async ValueTask DisposeAsync() => await Rig.DisposeAsync();
}

/// <summary>The proxy's protocol end to end: a TLS server on a loopback port, the group's connection, and calls made by hand for what a connection never sends.</summary>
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
        await using var connection = Rig.Connect("sales");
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
        using var calls = new RawCalls(Rig.Endpoint, Rig.GroupCertificate);
        var grant = Rig.Grant("sales");

        var plain = await calls.BodyBytesAsync(query, RawCalls.Headers(grant, compression: "none"));
        var zstd = await calls.BodyBytesAsync(query, RawCalls.Headers(grant));
        var lz4 = await calls.BodyBytesAsync(query, RawCalls.Headers(grant, compression: "lz4"));

        Assert.True(zstd * 2 < plain, $"zstd sent {zstd} bytes of bodies, uncompressed {plain}");
        Assert.True(lz4 * 2 < plain, $"lz4 sent {lz4} bytes of bodies, uncompressed {plain}");

        // and the group's connection decodes the compressed batches
        await using var connection = Rig.Connect("sales", compression: "zstd");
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
        await using var connection = Rig.Connect("sales");

        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.QueryAsync(new DatabaseCommand(sql), cancellationToken: Token));

        Assert.Equal(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, OdbcProxyRules.NotASelect), refused.Failure);
        Assert.Contains("one SELECT", refused.Message, StringComparison.Ordinal);
        Assert.IsType<RpcException>(refused.InnerException);

        // nothing reached the source
        await using var check = Rig.Connect("sales");
        await using var count = await check.QueryAsync(new DatabaseCommand("SELECT count(*) FROM orders"), cancellationToken: Token);
        Assert.Equal(20000L, ((Int64Array)(await ReadAll(count))[0].Column(0)).GetValue(0));
    }

    [Fact]
    public async Task A_write_or_a_statement_is_refused_on_the_connection_and_the_proxy_takes_no_upload()
    {
        await using var connection = Rig.Connect("sales");
        var statement = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.ExecuteAsync(new DatabaseCommand("DELETE FROM orders"), Token));
        Assert.Equal(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, OdbcProxyRules.ReadOnly), statement.Failure);
        var write = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.WriteAsync(new DatabaseTable(null, "orders"), AsyncEnumerable.Empty<RecordBatch>(), Token));
        Assert.Equal(OdbcProxyRules.ReadOnly, write.Failure.Code);

        using var calls = new RawCalls(Rig.Endpoint, Rig.GroupCertificate);
        var action = await Assert.ThrowsAsync<RpcException>(async () =>
        {
            using var call = calls.Client.DoAction(new Apache.Arrow.Flight.FlightAction("execute-nonquery", OdbcProxyProtocol.Serialize(new OdbcProxyQuery("sales", "DELETE FROM orders"))), RawCalls.Headers(Rig.Grant("sales")));
            while (await call.ResponseStream.MoveNext(Token)) { }
        });
        Assert.Equal(StatusCode.PermissionDenied, action.StatusCode);
        Assert.Equal(OdbcProxyRules.ReadOnly, action.Trailers.GetValue(OdbcProxyProtocol.RuleHeader));
    }

    [Fact]
    public async Task A_source_that_is_not_read_only_is_not_served()
    {
        await using var connection = Rig.Connect("writable");
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.QueryAsync(new DatabaseCommand("SELECT 1"), cancellationToken: Token));
        Assert.Equal(OdbcProxyRules.ReadOnly, refused.Failure.Code);
    }

    [Fact]
    public async Task A_caller_without_a_credential_for_the_source_is_refused()
    {
        // a credential for another source
        await using (var connection = Rig.Connect("sales", grant: Rig.Grant("hr")))
        {
            var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.QueryAsync(new DatabaseCommand("SELECT id FROM orders"), cancellationToken: Token));
            Assert.Equal(new ConnectionApiFailure(ConnectionApiFailureKind.Login, OdbcProxyRules.CredentialRefused), refused.Failure);
            Assert.DoesNotContain("hr", refused.Message, StringComparison.Ordinal);
        }

        // a credential for another proxy
        await using (var connection = Rig.Connect("sales", grant: Rig.Grant("sales", proxy: "another-proxy")))
            Assert.Equal(OdbcProxyRules.CredentialRefused, (await Assert.ThrowsAsync<ConnectionApiException>(() => connection.QueryAsync(new DatabaseCommand("SELECT 1"), cancellationToken: Token))).Failure.Code);

        // no credential at all
        using var calls = new RawCalls(Rig.Endpoint, Rig.GroupCertificate);
        var none = await calls.QueryFailsAsync(new OdbcProxyQuery("sales", "SELECT 1"), RawCalls.Headers(grant: null));
        Assert.Equal(StatusCode.Unauthenticated, none.StatusCode);
        Assert.Equal(OdbcProxyRules.NoCredential, none.Trailers.GetValue(OdbcProxyProtocol.RuleHeader));

        // the catalog is guarded the same way
        await using (var connection = Rig.Connect("sales", grant: Rig.Grant("hr")))
            await Assert.ThrowsAsync<ConnectionApiException>(async () => { await foreach (var _ in connection.ReadCatalogAsync(cancellationToken: Token)) { } });
    }

    [Fact]
    public async Task The_consoles_own_credential_reads_nothing()
    {
        // the console's own token to the proxy, as it would send it to manage it
        var token = new ConsoleTokenIssuer(ProxyRig.ConsoleId, Rig.ConsoleKey).Issue(new ConsoleTokenRequest(ProxyRig.ProxyId, ProxyRig.ConsoleId, "the console", ServerRole.Admin, IsConsole: true));
        var consoleCertificate = Certificates.Make("console");
        using var calls = new RawCalls(Rig.Endpoint, consoleCertificate);
        var asGrant = await calls.QueryFailsAsync(new OdbcProxyQuery("sales", "SELECT 1"), RawCalls.Headers(token));
        Assert.Equal(StatusCode.PermissionDenied, asGrant.StatusCode);
        Assert.Equal(OdbcProxyRules.CredentialRefused, asGrant.Trailers.GetValue(OdbcProxyProtocol.RuleHeader));

        var headers = RawCalls.Headers(grant: null);
        headers.Add("authorization", "Bearer " + token);
        var asBearer = await calls.QueryFailsAsync(new OdbcProxyQuery("sales", "SELECT 1"), headers);
        Assert.Equal(OdbcProxyRules.NoCredential, asBearer.Trailers.GetValue(OdbcProxyProtocol.RuleHeader));

        // the console holds the group's credential it signed, but not the group's key: over its own certificate the credential reads nothing
        await using var withConsoleCertificate = new OdbcProxyConnection(Rig.Endpoint, "sales", consoleCertificate, Rig.Grant("sales"));
        var stolen = await Assert.ThrowsAsync<ConnectionApiException>(() => withConsoleCertificate.QueryAsync(new DatabaseCommand("SELECT id FROM orders"), cancellationToken: Token));
        Assert.Equal(OdbcProxyRules.CredentialRefused, stolen.Failure.Code);
    }

    [Fact]
    public async Task A_caller_with_no_certificate_does_not_get_past_the_handshake()
    {
        using var calls = new RawCalls(Rig.Endpoint, clientCertificate: null);
        var refused = await calls.QueryFailsAsync(new OdbcProxyQuery("sales", "SELECT 1"), RawCalls.Headers(Rig.Grant("sales")));
        // the handshake fails, so the call never reaches the proxy's checks: no rule is named, and how the client reports it depends on the platform's TLS
        Assert.Contains(refused.StatusCode, new[] { StatusCode.Unavailable, StatusCode.Internal });
        Assert.Null(refused.Trailers.GetValue(OdbcProxyProtocol.RuleHeader));
    }

    [Fact]
    public async Task A_proxy_whose_certificate_is_not_the_pinned_one_is_not_called()
    {
        var elsewhere = Rig.Endpoint with { CertificateFingerprint = OdbcProxyGrant.Fingerprint(Certificates.Make("impostor")) };
        await using var connection = new OdbcProxyConnection(elsewhere, "sales", Rig.GroupCertificate, Rig.Grant("sales"));
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.QueryAsync(new DatabaseCommand("SELECT 1"), cancellationToken: Token));
        Assert.Equal(new ConnectionApiFailure(ConnectionApiFailureKind.Tls, "odbc-proxy-certificate"), refused.Failure);
    }

    [Fact]
    public async Task A_call_of_another_protocol_version_is_refused_naming_both()
    {
        using var calls = new RawCalls(Rig.Endpoint, Rig.GroupCertificate);
        var refused = await calls.QueryFailsAsync(new OdbcProxyQuery("sales", "SELECT 1"), RawCalls.Headers(Rig.Grant("sales"), version: 2));
        Assert.Equal(StatusCode.FailedPrecondition, refused.StatusCode);
        Assert.Equal(OdbcProxyRules.Version, refused.Trailers.GetValue(OdbcProxyProtocol.RuleHeader));
        Assert.Contains("version 1", refused.Status.Detail, StringComparison.Ordinal);
        Assert.Contains("version 2", refused.Status.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_source_that_fails_reaches_the_caller_as_its_classified_kind_and_code_without_its_text()
    {
        await using var connection = Rig.Connect("sales");
        var failed = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.QueryAsync(new DatabaseCommand("SELECT regoin FROM orders"), cancellationToken: Token));

        Assert.DoesNotContain("regoin", failed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("odbc-proxy-", failed.Failure.Code, StringComparison.Ordinal);
        var call = Assert.IsType<RpcException>(failed.InnerException);
        Assert.NotNull(call.Trailers.GetValue(DbDataKit.Connections.FlightSql.FailureTrailers.KindHeader));
    }

    [Fact]
    public async Task A_source_the_proxy_does_not_serve_is_refused_after_the_credential()
    {
        await using var connection = Rig.Connect("finance");
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.QueryAsync(new DatabaseCommand("SELECT 1"), cancellationToken: Token));
        Assert.Equal(new ConnectionApiFailure(ConnectionApiFailureKind.NotFound, OdbcProxyRules.UnknownSource), refused.Failure);
    }

    [Fact]
    public async Task The_catalog_describes_the_sources_tables_with_their_columns_and_key()
    {
        await using var connection = Rig.Connect("sales");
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
        await using var connection = Rig.Connect("sales");
        var facts = await connection.ReadServerFactsAsync(Token);
        Assert.Equal("DuckDB", facts.ProductName);
        Assert.False(string.IsNullOrEmpty(facts.ProductVersion));
    }
}
