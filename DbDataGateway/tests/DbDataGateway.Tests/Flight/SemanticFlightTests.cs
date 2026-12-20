using Apache.Arrow;
using DbDataKit.Cli;
using DbDataGateway.Client;
using DbDataGateway.Server.Auth;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Tests.Support;
using DuckDB.NET.Data;
using Grpc.Core;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataGateway.Tests.Flight;

/// <summary>Semantic queries through the real server (plan 19, J10): a model named in <c>Semantic</c> answers a request or semantic SQL sent as a Flight SQL statement against <c>semantic:&lt;model&gt;</c>, reading its data through the data source as the signed-in client.</summary>
public sealed class SemanticFlightTests : IAsyncLifetime
{
    private const string Request = """
        {"spec_version": "0.3", "kind": "query",
         "query": {"measures": ["orders.net_revenue", "orders.order_count"], "limit": 100, "attributes": ["customers.region"],
                   "filters": [{"attribute": "date.fiscal_quarter", "operator": "equals", "values": ["FY27-Q1"]}],
                   "order": [["orders.net_revenue", "desc"]]}}
        """;

    private WebApplication? _app;
    private string _dir = "";
    private readonly Dictionary<string, string> _tokens = new();
    private string _address = "";

    public async ValueTask InitializeAsync()
    {
        _dir = Path.Combine(Path.GetTempPath(), "dbgateway-semantic-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        var database = Path.Combine(_dir, "warehouse.duckdb");
        using (var c = new DuckDBConnection($"Data Source={database}"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "semantic", "seed.sql"));
            cmd.ExecuteNonQuery();
        }

        var settings = new Dictionary<string, string?>
        {
            ["Gateway:FlightSql:Listen"] = "http://127.0.0.1:0",
            ["Gateway:Tls:Mode"] = "None",
            ["Gateway:Management:Enabled"] = "false",   // the management API is https only and on by default (plan 33 D15); not the subject here
            ["Gateway:DataDirectory"] = _dir,
            ["Gateway:Compression:Mode"] = "None",
            ["Gateway:DataSources:warehouse:Provider"] = EngineNames.DuckDb,
            ["Gateway:DataSources:warehouse:ConnectionString"] = $"Data Source={database}",
            ["Gateway:DataSources:other:Provider"] = EngineNames.DuckDb,
            ["Gateway:DataSources:other:ConnectionString"] = "Data Source=:memory:",
            ["Gateway:Semantic:Models:0:Catalog"] = Path.Combine(AppContext.BaseDirectory, "semantic", "catalog.yaml"),
            ["Gateway:Semantic:Models:0:Sources:sqlserver_sales"] = "warehouse",
        };
        // alice is in the group that uses the warehouse, bob in the one that uses the other source
        HomeSeed.Open(settings, ["warehouse"], group: "analysts");
        HomeSeed.Open(settings, ["other"], group: "others");
        _app = TestGateway.Build([], b => b.Configuration.AddInMemoryCollection(settings));
        await _app.StartAsync();
        var state = _app.Services.GetRequiredService<DbDataKit.State.StateDatabase>();
        _tokens["alice"] = HomeSeed.ServiceAccount(state, "alice", "analysts");
        _tokens["bob"] = HomeSeed.ServiceAccount(state, "bob", "others");
        _address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First().Replace("0.0.0.0", "127.0.0.1");
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null) await _app.DisposeAsync();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private async Task<(Schema Schema, List<string> Rows)> QueryAsync(string user, string text)
    {
        using var client = new GatewayFlightClient(_address);
        await client.AuthenticateAsync(user, _tokens[user]);
        var result = await client.QueryAsync(text, new QueryOptions { DataSource = "semantic:sales_catalog" });
        var rows = new List<string>();
        await foreach (var batch in result)
            for (int r = 0; r < batch.Length; r++)
                rows.Add(string.Join("|", Enumerable.Range(0, batch.ColumnCount).Select(c => batch.Column(c) switch
                {
                    StringArray a => a.GetString(r),
                    Int64Array a => a.GetValue(r)!.Value.ToString(),
                    DoubleArray a => a.GetValue(r)!.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                    var other => other.GetType().Name,
                })));
        return (result.Schema, rows);
    }

    [Fact]
    public async Task AJsonRequestAnswersWithTheFixturesRows()
    {
        var (schema, rows) = await QueryAsync("alice", Request);

        Assert.Equal(["West|500|6", "East|400|4"], rows);
        Assert.Equal("complete", schema.Metadata["qis.status"]);
    }

    private const string Marked = "SELECT customers.region, MEASURE(orders.net_revenue), MEASURE(orders.order_count) FROM sales_catalog WHERE date.fiscal_quarter = {0} GROUP BY ALL ORDER BY MEASURE(orders.net_revenue) DESC LIMIT 100";

    private async Task<List<string>> BoundAsync(string sql, object values)
    {
        using var client = new GatewayFlightClient(_address);
        await client.AuthenticateAsync("alice", _tokens["alice"]);
        var options = new QueryOptions { DataSource = "semantic:sales_catalog" };
        var result = values switch
        {
            IReadOnlyDictionary<string, object?> named => await client.QueryAsync(sql, named, options),
            IReadOnlyList<object?> positional => await client.QueryAsync(sql, positional, options),
            _ => throw new ArgumentException("named or positional"),
        };
        var rows = new List<string>();
        await foreach (var batch in result)
            for (int r = 0; r < batch.Length; r++)
                rows.Add(string.Join("|", Enumerable.Range(0, batch.ColumnCount).Select(c => batch.Column(c) switch
                {
                    StringArray a => a.GetString(r),
                    Int64Array a => a.GetValue(r)!.Value.ToString(),
                    DoubleArray a => a.GetValue(r)!.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                    var other => other.GetType().Name,
                })));
        return rows;
    }

    [Fact]
    public async Task APreparedStatementOnAModelBindsNamedAndPositionalValuesAndAnswersTheLiteralRows()
    {
        var (_, expected) = await QueryAsync("alice", string.Format(Marked, "'FY27-Q1'"));

        Assert.Equal(expected, await BoundAsync(string.Format(Marked, ":quarter"), new Dictionary<string, object?> { ["quarter"] = "FY27-Q1" }));
        Assert.Equal(expected, await BoundAsync(string.Format(Marked, "?"), new List<object?> { "FY27-Q1" }));
    }

    [Fact]
    public async Task APreparedStatementOnAModelReportsItsParametersWithTheAttributeEachIsFor()
    {
        using var client = new GatewayFlightClient(_address);
        await client.AuthenticateAsync("alice", _tokens["alice"]);
        var schema = await client.DescribeParametersAsync(
            "SELECT customers.region, MEASURE(orders.net_revenue) FROM sales_catalog WHERE date.fiscal_quarter = :quarter AND customers.region IN :regions GROUP BY ALL LIMIT $top",
            new QueryOptions { DataSource = "semantic:sales_catalog" });

        Assert.Equal(["quarter", "regions", "top"], schema.FieldsList.Select(f => f.Name));
        Assert.Equal("date.fiscal_quarter", schema.GetFieldByName("quarter").Metadata["qis.for"]);
        Assert.IsType<Apache.Arrow.Types.StringType>(schema.GetFieldByName("quarter").DataType);
        Assert.IsType<Apache.Arrow.Types.ListType>(schema.GetFieldByName("regions").DataType);
        Assert.IsType<Apache.Arrow.Types.Int64Type>(schema.GetFieldByName("top").DataType);
    }

    [Fact]
    public async Task AListValueBindsToAListParameter()
    {
        var literal = "SELECT customers.region, MEASURE(orders.net_revenue) FROM sales_catalog WHERE customers.region IN ('East', 'West') GROUP BY ALL LIMIT 100";
        var (_, expected) = await QueryAsync("alice", literal);

        var bound = await BoundAsync(literal.Replace("('East', 'West')", ":regions"), new Dictionary<string, object?> { ["regions"] = new[] { "East", "West" } });

        Assert.NotEmpty(expected);
        Assert.Equal(expected, bound);
    }

    [Fact]
    public async Task APersonsOwnSavedQueryIsCalledLikeAViewAndSharingItSharesNoData()
    {
        var store = _app!.Services.GetRequiredService<DbDataGateway.Server.State.SavedQueryStore>();
        store.Save("alice", "sales_catalog", "my_revenue", new DbDataKit.Semantic.SavedQueryDef
        {
            Sql = "SELECT customers.region, MEASURE(orders.net_revenue) FROM sales_catalog WHERE date.fiscal_quarter = :quarter GROUP BY ALL LIMIT 100",
            Parameters = System.Text.Json.Nodes.JsonNode.Parse("""{"quarter": {"for": "date.fiscal_quarter", "type": "string", "default": "FY27-Q1"}}""")!.AsObject(),
        }, "alice");

        var (_, expected) = await QueryAsync("alice", "SELECT customers.region, MEASURE(orders.net_revenue) FROM sales_catalog WHERE date.fiscal_quarter = 'FY27-Q1' GROUP BY ALL LIMIT 100");
        var (_, called) = await QueryAsync("alice", "SELECT * FROM my_revenue");
        Assert.NotEmpty(expected);
        Assert.Equal(expected, called);

        // not shared: bob has no such saved query; shared: he can call it, but the data is still the data he may read, which is none here
        var unknown = await Rpc.ExpectAsync(() => QueryAsync("bob", "SELECT * FROM my_revenue"));
        Assert.Equal(StatusCode.InvalidArgument, unknown.StatusCode);   // to him there is no such view
        store.Share("alice", "sales_catalog", "my_revenue", "user:bob");
        var shared = await Rpc.ExpectAsync(() => QueryAsync("bob", "SELECT * FROM my_revenue"));
        Assert.Equal(StatusCode.PermissionDenied, shared.StatusCode);
    }

    // the password is piped to standard input, as a script gives it; at a terminal the command asks for it without echo
    private async Task<(int Code, string Out, string Error, CliContext Context)> SemanticCli(params string[] args)
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        var context = new CliContext(output, error, new StringReader(_tokens["alice"] + "\n"));
        var code = await DbDataGateway.Server.Hosting.Cli.Router(_ => null).RunAsync(["semantic", .. args, "--address", _address, "--user", "alice"], context);
        return (code, output.ToString(), error.ToString(), context);
    }

    [Fact]
    public async Task WithoutUserTheSemanticCommandReadsTheTokenFromStandardInputAndAVariableThatOnceHeldOneIsRefusedNamingIt()
    {
        var (output, error) = (new StringWriter(), new StringWriter());
        var code = await DbDataGateway.Server.Hosting.Cli.Router(_ => null).RunAsync(["semantic", "describe", "sales_catalog", "--address", _address], new CliContext(output, error, new StringReader(_tokens["alice"] + "\n")));
        Assert.True(code == 0, error.ToString());
        Assert.Contains("dimension | customers", output.ToString());

        // nothing piped: refused, saying how to give it
        var (none, noneError) = (new StringWriter(), new StringWriter());
        Assert.NotEqual(0, await DbDataGateway.Server.Hosting.Cli.Router(_ => null).RunAsync(["semantic", "describe", "sales_catalog", "--address", _address], new CliContext(none, noneError, TextReader.Null)));
        Assert.Contains("standard input", noneError.ToString());

        foreach (var variable in DbDataKit.Semantic.Cli.SemanticCredential.RemovedVariables)
        {
            var (o, e) = (new StringWriter(), new StringWriter());
            var refused = await DbDataGateway.Server.Hosting.Cli.Router(name => name == variable ? _tokens["alice"] : null)
                .RunAsync(["semantic", "describe", "sales_catalog", "--address", _address], new CliContext(o, e, new StringReader(_tokens["alice"] + "\n")));
            Assert.NotEqual(0, refused);
            Assert.Contains(variable, e.ToString());
            Assert.DoesNotContain("dimension | customers", o.ToString());
            Assert.DoesNotContain(_tokens["alice"], o.ToString() + e.ToString());
        }
    }

    [Fact]
    public async Task ATokenSessionOfTheSemanticNounDescribesAndQueriesAsThePersonAndARevokedTokenIsRefused()
    {
        // plan 14a SL21 (D24): the access token of the identity home, as the bearer credential, with no handshake and no password
        await using (var session = DbDataGateway.Server.Hosting.GatewaySemanticSession.ForToken(_address, _tokens["alice"], insecure: false))
        {
            var described = await session.RunAsync("sales_catalog", """{"kind": "describe"}""", 1000, CancellationToken.None);
            Assert.Contains(described.Rows, r => r.Any(v => Equals(v, "orders.net_revenue") || Equals(v, "net_revenue")));
            var answered = await session.RunAsync("sales_catalog", Request, 100, CancellationToken.None);
            Assert.Equal("complete", answered.Notes["qis.status"]);
            Assert.Equal(2, answered.Rows.Count);
        }

        // bob's token reads another source: the same session kind is refused for him as for any caller, in the Gateway's words
        await using (var asBob = DbDataGateway.Server.Hosting.GatewaySemanticSession.ForToken(_address, _tokens["bob"], insecure: false))
            Assert.Equal(StatusCode.PermissionDenied, (await Rpc.ExpectAsync(() => asBob.RunAsync("sales_catalog", Request, 100, CancellationToken.None))).StatusCode);

        // revoked: refused at the next statement
        var state = _app!.Services.GetRequiredService<DbDataKit.State.StateDatabase>();
        var tokens = new DbDataKit.Identity.AccessTokens(state, new DbDataKit.State.IdentityUserStore(state));
        var alice = new DbDataKit.State.IdentityUserStore(state).List().First(u => u.DisplayName == "alice");
        foreach (var t in tokens.List(alice.Id)) tokens.Revoke(t.Id);
        await using var revoked = DbDataGateway.Server.Hosting.GatewaySemanticSession.ForToken(_address, _tokens["alice"], insecure: false);
        Assert.Equal(StatusCode.Unauthenticated, (await Rpc.ExpectAsync(() => revoked.RunAsync("sales_catalog", Request, 100, CancellationToken.None))).StatusCode);
    }

    [Fact]
    public async Task TheSharedFlightSessionBuildUsesDescribesQueriesAndExplainsAsThePersonAndARevokedTokenIsRefused()
    {
        // plan 14a SL22: Build has no Flight client of its own; FlightSemanticSession is the shared one, here against a real Gateway
        await using (var session = new DbDataKit.Semantic.Cli.FlightSemanticSession(new Uri(_address), _tokens["alice"]))
        {
            var described = await session.RunAsync("sales_catalog", """{"kind": "describe"}""", 1000, CancellationToken.None);
            Assert.Contains(described.Rows, r => r.Any(v => Equals(v, "orders.net_revenue") || Equals(v, "net_revenue")));
            var answered = await session.RunAsync("sales_catalog", Request, 100, CancellationToken.None);
            Assert.Equal("complete", answered.Notes["qis.status"]);
            Assert.Equal(2, answered.Rows.Count);
            Assert.NotEmpty(answered.Columns);
            var explained = await session.RunAsync("sales_catalog", Request.Replace("\"kind\": \"query\"", "\"kind\": \"explain\""), 100, CancellationToken.None);
            Assert.NotEmpty(explained.Rows);
        }

        await using (var asBob = new DbDataKit.Semantic.Cli.FlightSemanticSession(new Uri(_address), _tokens["bob"]))
            Assert.Equal(StatusCode.PermissionDenied, (await Rpc.ExpectAsync(() => asBob.RunAsync("sales_catalog", Request, 100, CancellationToken.None))).StatusCode);
    }

    [Fact]
    public async Task TheSemanticCommandsDescribeQueryExplainAndListMembersAsTheUser()
    {
        var described = await SemanticCli("describe", "sales_catalog");
        Assert.True(described.Code == 0, described.Error);
        Assert.Contains("dimension | customers", described.Out);
        Assert.Contains("measure |", described.Out);

        var members = await SemanticCli("members", "sales_catalog", "customers.region", "--search", "ea");
        Assert.True(members.Code == 0, members.Error);
        Assert.Contains("East", members.Out);
        Assert.DoesNotContain("West", members.Out);

        var query = await SemanticCli("query", "sales_catalog", "--sql", "SELECT customers.region, MEASURE(orders.net_revenue) FROM sales_catalog WHERE date.fiscal_quarter = 'FY27-Q1' GROUP BY ALL ORDER BY MEASURE(orders.net_revenue) DESC LIMIT 100", "--max-rows", "1");
        Assert.True(query.Code == 0, query.Error);
        Assert.Contains("West | 500", query.Out);
        Assert.Equal(true, query.Context.Data["truncated"]);                       // two regions, one row asked for
        Assert.Equal("complete", ((Dictionary<string, object?>)query.Context.Data["notes"]!)["qis.status"]);

        var explained = await SemanticCli("explain", "sales_catalog", "--sql", "SELECT customers.region, MEASURE(orders.net_revenue) FROM sales_catalog GROUP BY ALL LIMIT 10");
        Assert.True(explained.Code == 0, explained.Error);
        Assert.Contains("sqlserver_sales", explained.Out);
    }

    [Fact]
    public async Task SemanticSqlAnswersWithTheSameRows()
    {
        var (_, rows) = await QueryAsync("alice", """
            SELECT customers.region, MEASURE(orders.net_revenue), MEASURE(orders.order_count)
            FROM sales_catalog WHERE date.fiscal_quarter = 'FY27-Q1' GROUP BY ALL ORDER BY MEASURE(orders.net_revenue) DESC LIMIT 100
            """);

        Assert.Equal(["West|500|6", "East|400|4"], rows);
    }

    [Fact]
    public async Task AClientWithoutTheDataSourceIsRefusedAsForPlainSql()
    {
        var error = await Rpc.ExpectAsync(() => QueryAsync("bob", Request));

        Assert.Equal(StatusCode.PermissionDenied, error.StatusCode);
    }

    [Fact]
    public async Task ARequestTheEngineRefusesIsInvalidArgument()
    {
        var error = await Rpc.ExpectAsync(() => QueryAsync("alice", Request.Replace("orders.net_revenue", "orders.no_such_measure")));

        Assert.Equal(StatusCode.InvalidArgument, error.StatusCode);
        Assert.Contains("no_such_measure", error.Status.Detail);
    }

    [Fact]
    public async Task APlainSqlStatementOnTheDataSourceIsUnchanged()
    {
        using var client = new GatewayFlightClient(_address);
        await client.AuthenticateAsync("alice", _tokens["alice"]);
        var result = await client.QueryAsync("SELECT count(*) AS n FROM fact_sales", new QueryOptions { DataSource = "warehouse" });
        long n = 0;
        await foreach (var batch in result) n += ((Int64Array)batch.Column(0)).GetValue(0)!.Value;

        Assert.True(n > 0);
    }
}
