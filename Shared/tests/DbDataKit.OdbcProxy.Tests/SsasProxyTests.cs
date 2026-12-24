using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Semantic;
using DbDataKit.Semantic.Abstractions;
using DbDataKit.Semantic.Ssas;

namespace DbDataKit.OdbcProxy.Tests;

/// <summary>
/// An Analysis Services source of the proxy, with a runner that answers from memory in place of ADOMD.NET (which needs Windows and a server): DAX, MDX and DMV queries are run and come back as Arrow batches; an XMLA or TMSL
/// command is refused naming the rule; a source whose account may process or change the database is refused naming what it may do; the executor of a Gateway's model reads a source through the proxy.
/// </summary>
public sealed class SsasProxyTests : IAsyncLifetime
{
    private sealed class FakeRunner(string? writes = null) : ISsasQueryRunner
    {
        public List<string> Ran { get; } = [];

        public int Probes { get; private set; }

        public Task<SsasResult> RunAsync(string connectionString, string text, TimeSpan? timeout, int maxRows, CancellationToken cancellationToken)
        {
            Ran.Add(text);
            return Task.FromResult(new SsasResult(["Region", "Amount", "When"], [["West", 12.0, new DateTime(2026, 1, 5)], ["East", 7.5, new DateTime(2026, 1, 6)], ["North", null, null]]));
        }

        public Task<string?> WritePermissionAsync(string connectionString, CancellationToken cancellationToken)
        {
            Probes++;
            return Task.FromResult(writes);
        }
    }

    private static OdbcProxySource Source(string name = "budget") => new(name, new ConnectionContext
    {
        Definition = new ConnectionDefinition { Name = name, Engine = SsasSource.Engine, Access = AccessMode.Readonly, ConnectionString = "Data Source=ssas1.lab.test;Catalog=qis_budget" },
    });

    private ProxyRig _rig = null!;
    private readonly FakeRunner _runner = new();

    public async ValueTask InitializeAsync() => _rig = await ProxyRig.StartAsync(10, Source(), ssas: _runner);

    public async ValueTask DisposeAsync() => await _rig.DisposeAsync();

    private static async Task<(List<string> Columns, List<object?[]> Rows)> Read(IDatabaseConnection connection, string text)
    {
        await using var result = await connection.QueryAsync(new DatabaseCommand(text));
        var rows = new List<object?[]>();
        await foreach (var batch in result.ReadBatchesAsync())
            for (var r = 0; r < batch.Length; r++) rows.Add([.. Enumerable.Range(0, batch.ColumnCount).Select(c => batch.Column(c) is Apache.Arrow.TimestampArray t ? (object?)t.GetTimestamp(r) : ArrowRows.Value(batch.Column(c), r))]);
        return ([.. result.Schema.FieldsList.Select(f => f.Name)], rows);
    }

    [Theory]
    [InlineData("EVALUATE Budget")]
    [InlineData("DEFINE MEASURE Budget[x] = 1 EVALUATE ROW(\"x\", [x])")]
    [InlineData("SELECT [Measures].[Amount] ON 0 FROM [Model]")]
    [InlineData("SELECT * FROM $SYSTEM.DISCOVER_SESSIONS")]
    [InlineData("-- a comment\nEVALUATE Budget")]
    public async Task A_dax_mdx_or_dmv_query_is_run_and_its_rows_come_back_as_arrow(string text)
    {
        await using var connection = await _rig.ConnectAsync("budget");
        var (columns, rows) = await Read(connection, text);
        Assert.Equal(["Region", "Amount", "When"], columns);
        Assert.Equal(3, rows.Count);
        Assert.Equal("West", rows[0][0]);
        Assert.Equal(12.0, rows[0][1]);
        Assert.Null(rows[2][1]);
        Assert.Contains(text, _runner.Ran);
    }

    [Theory]
    [InlineData("<Batch xmlns=\"http://schemas.microsoft.com/analysisservices/2003/engine\"><Process><Object><DatabaseID>x</DatabaseID></Object></Process></Batch>", "XMLA")]
    [InlineData("{\"refresh\":{\"type\":\"full\",\"objects\":[{\"database\":\"qis_budget\"}]}}", "TMSL")]
    [InlineData("CREATE MEMBER CURRENTCUBE.[Measures].[x] AS 1", "starts with 'CREATE'")]
    [InlineData("  ", "empty")]
    public async Task An_xmla_or_tmsl_command_or_any_other_statement_is_refused_naming_the_rule_and_never_reaches_the_server(string text, string reason)
    {
        await using var connection = await _rig.ConnectAsync("budget");
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => Read(connection, text));
        Assert.Equal(OdbcProxyRules.NotAQuery, refused.Failure.Code);
        Assert.Contains(reason, refused.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(text, _runner.Ran);
    }

    [Fact]
    public async Task A_source_whose_account_may_process_or_change_the_database_is_refused_naming_what_it_may_do()
    {
        var writing = new FakeRunner("process the database");
        await using var rig = await ProxyRig.StartAsync(10, Source("budget-writer"), ssas: writing);
        await using var connection = await rig.ConnectAsync("budget-writer");
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => Read(connection, "EVALUATE Budget"));
        Assert.Equal(OdbcProxyRules.ReadOnly, refused.Failure.Code);
        Assert.Contains("may process the database", refused.Message, StringComparison.Ordinal);
        Assert.Empty(writing.Ran);
    }

    [Fact]
    public async Task What_an_account_may_do_is_asked_once_for_the_queries_of_a_minute()
    {
        await using var connection = await _rig.ConnectAsync("budget");
        for (var i = 0; i < 3; i++) await Read(connection, "EVALUATE Budget");
        Assert.Equal(1, _runner.Probes);
    }

    [Fact]
    public async Task An_analysis_services_source_has_no_catalog_and_a_proxy_with_no_runner_refuses_one()
    {
        await using var connection = await _rig.ConnectAsync("budget");
        await Assert.ThrowsAsync<ConnectionApiException>(async () => { await foreach (var _ in connection.ReadCatalogAsync(new DatabaseCatalogRequest(null, null))) { } });
        await using var rig = await ProxyRig.StartAsync(10, Source("budget2"));
        await using var other = await rig.ConnectAsync("budget2");
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => Read(other, "EVALUATE Budget"));
        Assert.Contains("runs none", refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_account_that_may_not_process_is_told_the_database_is_not_there_and_one_that_may_is_told_the_table_is_not()
    {
        const string reader = "The JSON DDL request failed with the following error: Cannot execute the Refresh command: database 'qis_budget' cannot be found..";
        const string processor = "The JSON DDL request failed with the following error: Cannot execute the Refresh command: object 'Table' with path { \"Database\" : \"qis_budget\" , \"Table\" : \"dbdatakit-write-probe\" } cannot be located..";
        Assert.True(AdomdSsasRunner.CannotSeeDatabase(reader, "qis_budget"));
        Assert.False(AdomdSsasRunner.CannotSeeDatabase(processor, "qis_budget"));
        Assert.False(AdomdSsasRunner.CannotSeeDatabase(reader, "other"));
    }

    [Fact]
    public void A_model_s_connection_names_a_joined_proxy_and_its_source()
    {
        var target = OdbcProxyTarget.Parse("proxy=winsrv01;SOURCE=budget");
        Assert.Equal(("winsrv01", "budget"), (target.Proxy, target.Source));
        Assert.True(OdbcProxyTarget.IsProxy("proxy=winsrv01"));
        Assert.False(OdbcProxyTarget.IsProxy("Data Source=ssas1;Catalog=x"));
        Assert.Throws<FormatException>(() => OdbcProxyTarget.Parse("proxy=winsrv01"));
        Assert.Throws<FormatException>(() => OdbcProxyTarget.Parse("source=budget"));
        Assert.Throws<FormatException>(() => OdbcProxyTarget.Parse("proxy=winsrv01;source=budget;port=7881"));
    }

    [Theory]
    [InlineData("proxy=https://winsrv01:7881;source=budget", "`proxy` is no longer an address")]
    [InlineData("proxy=winsrv01;group=windows;source=budget", "`group` is no longer read")]
    [InlineData("proxy=winsrv01;certificate=sha256:aaaa;source=budget", "`certificate` is no longer read")]
    public void The_earlier_form_with_the_proxy_s_address_group_or_pin_is_refused_naming_the_key(string connection, string words)
    {
        var refused = Assert.Throws<FormatException>(() => OdbcProxyTarget.Parse(connection));
        Assert.Contains(words, refused.Message, StringComparison.Ordinal);
        Assert.Contains("proxy=<name>", refused.Message, StringComparison.Ordinal);
    }

    private sealed class Unused : ISourceExecutor
    {
        public bool RunsNativeText => false;

        public QueryRows Execute(CompiledQuery query, int maxRows) => throw new NotSupportedException("not DAX");

        public QueryRows ExecuteNativeText(string source, NativeQuery native, int maxRows) => throw new NotSupportedException("not DAX");
    }

    [Fact]
    public async Task The_executor_of_a_gateway_finds_the_joined_proxy_by_name_reads_the_dax_and_gives_its_rows_as_the_ssas_executor_does()
    {
        var target = new OdbcProxyTarget(ProxyRig.ProxyName, "budget");
        var executor = new ProxySsasExecutor(target, () => _rig.Gateway, () => _rig.Joined, new Unused(), onBehalfOf: "person:u-7");
        var rows = await Task.Run(() => executor.ExecuteNativeText("budget", new NativeQuery("dax", "EVALUATE Budget"), 100));
        Assert.Equal(["Region", "Amount", "When"], rows.Columns);
        Assert.Equal(3, rows.Rows.Count);
        Assert.Equal("West", rows.Rows[0]["Region"]);
        Assert.Equal(12L, rows.Rows[0]["Amount"]);          // a whole number is a long, as the ADOMD executor gives it
        Assert.Equal(7.5, rows.Rows[1]["Amount"]);
        Assert.Equal("2026-01-05", rows.Rows[0]["When"]);   // a date is an ISO string
        Assert.Throws<NotSupportedException>(() => executor.ExecuteNativeText("budget", new NativeQuery("dax", "{\"refresh\":{}}"), 100));
        // the proxy's instance id names it too
        var byId = new ProxySsasExecutor(target with { Proxy = ProxyRig.ProxyInstance }, () => _rig.Gateway, () => _rig.Joined, new Unused());
        Assert.Equal(3, (await Task.Run(() => byId.ExecuteNativeText("budget", new NativeQuery("dax", "EVALUATE Budget"), 100))).Rows.Count);
    }

    [Fact]
    public async Task A_gateway_of_a_group_the_policy_does_not_list_is_refused_naming_its_group()
    {
        var executor = new ProxySsasExecutor(new OdbcProxyTarget(ProxyRig.ProxyName, "budget"), () => _rig.OtherGateway, () => _rig.Joined, new Unused());
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => Task.Run(() => executor.ExecuteNativeText("budget", new NativeQuery("dax", "EVALUATE Budget"), 100)));
        Assert.Equal(OdbcProxyRules.NotAllowed, refused.Failure.Code);
        Assert.Contains(ProxyRig.OtherGatewayGroup, refused.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_proxy_that_has_not_joined_or_a_host_that_holds_no_certificate_or_list_is_refused_before_anything_connects()
    {
        var unknown = new ProxySsasExecutor(new OdbcProxyTarget("winsrv02", "budget"), () => _rig.Gateway, () => _rig.Joined, new Unused());
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => Task.Run(() => unknown.ExecuteNativeText("budget", new NativeQuery("dax", "EVALUATE Budget"), 1)));
        Assert.Equal(OdbcProxyEndpoint.UnknownProxy, refused.Failure.Code);
        Assert.Contains("no ODBC proxy named 'winsrv02' has joined the console (the joined proxies are winsrv01)", refused.Message, StringComparison.Ordinal);

        var noList = new ProxySsasExecutor(new OdbcProxyTarget(ProxyRig.ProxyName, "budget"), () => _rig.Gateway, () => null, new Unused());
        Assert.Contains("holds no policy from the console", (await Assert.ThrowsAsync<ConnectionApiException>(() => Task.Run(() => noList.ExecuteNativeText("budget", new NativeQuery("dax", "EVALUATE Budget"), 1)))).Message, StringComparison.Ordinal);

        var none = new ProxySsasExecutor(new OdbcProxyTarget(ProxyRig.ProxyName, "budget"), () => null, () => _rig.Joined, new Unused());
        Assert.Contains("holds no suite certificate", Assert.Throws<InvalidOperationException>(() => none.ExecuteNativeText("budget", new NativeQuery("dax", "EVALUATE Budget"), 1)).Message, StringComparison.Ordinal);
    }
}
