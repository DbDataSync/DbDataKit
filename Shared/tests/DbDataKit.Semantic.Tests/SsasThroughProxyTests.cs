using System.Net;
using DbDataKit.Connections;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.OdbcProxy;
using DbDataKit.Semantic.Abstractions;
using DbDataKit.Semantic.Ssas;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Semantic.Tests;

/// <summary>
/// A model's Analysis Services source read through the ODBC proxy, against the real server of the <c>semantic-ssas</c> job: a proxy on a loopback port runs the queries with ADOMD.NET, and the executor a Gateway uses for a connection that names a proxy
/// (<see cref="ProxySsasExecutor"/>) gets the rows the executor on ADOMD.NET gets. An XMLA command is refused naming the rule. The job's account is a server administrator, which can change the database, so the proxy
/// refuses the source as it does an account with that power; the read-through test takes the proxy's word for the account (a runner that says it reads only), and the account check itself is the lab's (testenv/windows-domain).
/// </summary>
public sealed class SsasThroughProxyTests
{
    private static readonly string? Ssas = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_SSAS");

    /// <summary>The real runner, with the question of what the account may do answered as given: the job's account is a server administrator.</summary>
    private sealed class Runner(ISsasQueryRunner inner, bool askServer) : ISsasQueryRunner
    {
        public Task<SsasResult> RunAsync(string connectionString, string text, TimeSpan? timeout, int maxRows, CancellationToken cancellationToken) => inner.RunAsync(connectionString, text, timeout, maxRows, cancellationToken);

        public Task<string?> WritePermissionAsync(string connectionString, CancellationToken cancellationToken) => askServer ? inner.WritePermissionAsync(connectionString, cancellationToken) : Task.FromResult<string?>(null);
    }

    private sealed class Unused : ISourceExecutor
    {
        public bool RunsNativeText => false;

        public QueryRows Execute(CompiledQuery query, int maxRows) => throw new NotSupportedException();

        public QueryRows ExecuteNativeText(string source, NativeQuery native, int maxRows) => throw new NotSupportedException();
    }

    /// <summary>
    /// A proxy of group <c>windows</c> joined as <c>winsrv01</c>, serving the job's database as <c>budget</c>, a Gateway of group <c>main</c> the policy lets read it and a Gateway of group
    /// <c>other</c> it does not, all with suite certificates of a test issuer.
    /// </summary>
    private static async Task<ProxyHandle> Start(ISsasQueryRunner runner)
    {
        var root = Directory.CreateTempSubdirectory("dbdatakit-ssas-proxy-").FullName;
        var suite = new LocalSuiteIssuer
        {
            Rules = TrustPolicy.Read("schema: trust-policy/1\nrules:\n  - caller: gateway/main\n    read_source: budget\n    proxy: proxy/windows\n", "trust-policy.yaml"),
        };
        async Task<SuiteTrustFolder> Admit(SuiteName name)
        {
            var directory = Directory.CreateDirectory(Path.Combine(root, name.Kind + "-" + name.Instance)).FullName;
            var folder = new SuiteTrustFolder(directory, new FileSuiteKeys(Path.Combine(directory, "keys.json")));
            await suite.AdmitAsync(folder, name, ["127.0.0.1", "localhost"], []);
            return folder;
        }
        var proxy = await Admit(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Proxy, "windows", "proxy-1"));
        var gateway = await Admit(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Gateway, "main", "gateway-1"));
        var other = await Admit(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Gateway, "other", "gateway-2"));
        suite.Publish(proxy, gateway, other);

        var definition = new ConnectionDefinition { Name = "budget", Engine = SsasSource.Engine, Access = AccessMode.Readonly, ConnectionString = Ssas + ";Catalog=qis_budget" };
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => OdbcProxyListener.Listen(k, 0, new SuiteListener(proxy, () => null), IPAddress.Loopback));
        builder.Services.AddOdbcProxy(new OdbcProxyAccess(proxy),
            new OdbcProxySourceList([new OdbcProxySource("budget", new ConnectionContext { Definition = definition })]), new OdbcProxyServerOptions { Ssas = runner });
        var app = builder.Build();
        app.MapOdbcProxy();
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single().Replace("[::]", "127.0.0.1", StringComparison.Ordinal);
        return new ProxyHandle(app, suite, root, new OdbcProxyEndpoint(new Uri(address), "windows"), new SuiteClient(gateway), new SuiteClient(other),
            [new JoinedProxy("winsrv01", "proxy-1", "windows", new Uri(address))]);
    }

    private static bool Skipped()
    {
        if (Ssas is not null) return false;
        Assert.False(Environment.GetEnvironmentVariable("DBDATAKIT_TEST_REQUIRE_SSAS") == "true", "DBDATAKIT_TEST_SSAS is not set, and the job requires Analysis Services.");
        return true;
    }

    [Fact]
    public async Task A_query_through_the_proxy_gets_the_rows_the_executor_on_adomd_gets_and_an_xmla_command_is_refused()
    {
        if (Skipped()) return;
        SsasExecutor.DeployModel(Ssas!, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "conformance", "ssas", "model.tmsl.json")));
        await using var proxy = await Start(new Runner(new AdomdSsasRunner(), askServer: false));
        const string dax = "EVALUATE SUMMARIZECOLUMNS ( 'Customer'[Region], \"b\", [Budget Amount] ) ORDER BY 'Customer'[Region]";
        var direct = new SsasExecutor(Ssas + ";Catalog=qis_budget", new Unused()).ExecuteNativeText("budget", new NativeQuery("dax", dax), 1000);
        var target = OdbcProxyTarget.Parse("proxy=winsrv01;source=budget");
        var through = await Task.Run(() => new ProxySsasExecutor(target, () => proxy.Caller, () => proxy.Joined, new Unused()).ExecuteNativeText("budget", new NativeQuery("dax", dax), 1000));

        Assert.NotEmpty(direct.Rows);
        Assert.Equal(direct.Columns, through.Columns);
        Assert.Equal(direct.Rows.Count, through.Rows.Count);
        for (var i = 0; i < direct.Rows.Count; i++)
            foreach (var column in direct.Columns)
                Assert.Equal(Convert.ToString(direct.Rows[i][column], System.Globalization.CultureInfo.InvariantCulture), Convert.ToString(through.Rows[i][column], System.Globalization.CultureInfo.InvariantCulture));

        await using var connection = await OdbcProxyConnection.OpenAsync(proxy.Caller, proxy.Endpoint, "budget");
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(async () =>
        {
            await using var result = await connection.QueryAsync(new DatabaseCommand("{\"refresh\":{\"type\":\"calculate\",\"objects\":[{\"database\":\"qis_budget\"}]}}"));
            await foreach (var _ in result.ReadBatchesAsync()) { }
        });
        Assert.Equal(OdbcProxyRules.NotAQuery, refused.Failure.Code);

        // a Gateway of a group the policy does not list is refused, naming its group
        var stranger = await Assert.ThrowsAsync<ConnectionApiException>(() => Task.Run(() => new ProxySsasExecutor(target, () => proxy.Stranger, () => proxy.Joined, new Unused()).ExecuteNativeText("budget", new NativeQuery("dax", dax), 1000)));
        Assert.Equal(OdbcProxyRules.NotAllowed, stranger.Failure.Code);
        Assert.Contains("other", stranger.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_account_of_the_job_is_a_server_administrator_and_the_proxy_refuses_it_naming_what_it_may_do()
    {
        if (Skipped()) return;
        SsasExecutor.DeployModel(Ssas!, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "conformance", "ssas", "model.tmsl.json")));
        await using var proxy = await Start(new Runner(new AdomdSsasRunner(), askServer: true));
        await using var connection = await OdbcProxyConnection.OpenAsync(proxy.Caller, proxy.Endpoint, "budget");
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(async () =>
        {
            await using var result = await connection.QueryAsync(new DatabaseCommand("EVALUATE ROW(\"x\", 1)"));
            await foreach (var _ in result.ReadBatchesAsync()) { }
        });
        Assert.Equal(OdbcProxyRules.ReadOnly, refused.Failure.Code);
        Assert.Contains("the ODBC proxy serves only an account that can read", refused.Message, StringComparison.Ordinal);
    }
}

internal sealed class ProxyHandle(WebApplication app, LocalSuiteIssuer suite, string root, OdbcProxyEndpoint endpoint, SuiteClient caller, SuiteClient stranger, IReadOnlyList<JoinedProxy> joined) : IAsyncDisposable
{
    public OdbcProxyEndpoint Endpoint { get; } = endpoint;

    /// <summary>The Gateway that reads through the proxy.</summary>
    public SuiteClient Caller { get; } = caller;

    /// <summary>A Gateway of a group the policy does not list.</summary>
    public SuiteClient Stranger { get; } = stranger;

    /// <summary>The proxy as the console's list of joined proxies names it.</summary>
    public IReadOnlyList<JoinedProxy> Joined { get; } = joined;

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
        suite.Dispose();
        Directory.Delete(root, recursive: true);
    }
}
