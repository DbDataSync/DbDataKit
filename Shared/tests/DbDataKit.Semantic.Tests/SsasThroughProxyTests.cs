using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Connections;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.OdbcProxy;
using DbDataKit.Semantic.Abstractions;
using DbDataKit.Semantic.Ssas;
using DbDataKit.Web;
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

    private sealed class Consoles(PairedClient client) : IPairedClients
    {
        public PairedClient? Find(string clientId) => clientId == client.Id ? client : null;
    }

    private sealed class Unused : ISourceExecutor
    {
        public bool RunsNativeText => false;

        public QueryRows Execute(CompiledQuery query, int maxRows) => throw new NotSupportedException();

        public QueryRows ExecuteNativeText(string source, NativeQuery native, int maxRows) => throw new NotSupportedException();
    }

    private static X509Certificate2 Make(string name)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name}", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(names.Build());
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }

    private static async Task<(WebApplication App, OdbcProxyEndpoint Endpoint, X509Certificate2 Holder, Func<string> Credential)> Start(ISsasQueryRunner runner)
    {
        var key = ConsoleSigningKey.Generate();
        var certificate = Make("proxy");
        var holder = Make("gateway-group");
        var definition = new ConnectionDefinition { Name = "budget", Engine = SsasSource.Engine, Access = AccessMode.Readonly, ConnectionString = Ssas + ";Catalog=qis_budget" };
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => OdbcProxyListener.Listen(k, 0, certificate, IPAddress.Loopback));
        builder.Services.AddOdbcProxy(new OdbcProxyGrantValidator("proxy-1", new Consoles(new PairedClient("console-1", "the console", key.PublicKey, ServerRole.Admin))),
            new OdbcProxySourceList([new OdbcProxySource("budget", new ConnectionContext { Definition = definition })]), new OdbcProxyServerOptions { Ssas = runner });
        var app = builder.Build();
        app.MapOdbcProxy();
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single().Replace("[::]", "127.0.0.1", StringComparison.Ordinal);
        return (app, new OdbcProxyEndpoint(new Uri(address), OdbcProxyGrant.Fingerprint(certificate)), holder,
            () => new OdbcProxyGrantIssuer("console-1", key).Issue(new OdbcProxyGrantRequest("proxy-1", "gateway-group", "budget", OdbcProxyGrant.Fingerprint(holder)), TimeSpan.FromHours(1)));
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
        await using var proxy = (await Start(new Runner(new AdomdSsasRunner(), askServer: false))).AsAsyncDisposable();
        const string dax = "EVALUATE SUMMARIZECOLUMNS ( 'Customer'[Region], \"b\", [Budget Amount] ) ORDER BY 'Customer'[Region]";
        var direct = new SsasExecutor(Ssas + ";Catalog=qis_budget", new Unused()).ExecuteNativeText("budget", new NativeQuery("dax", dax), 1000);
        var target = new OdbcProxyTarget(proxy.Endpoint.Address, "sha256:" + proxy.Endpoint.CertificateFingerprint, "budget");
        var through = await Task.Run(() => new ProxySsasExecutor(target, () => new OdbcProxyCredentials(proxy.Holder, proxy.Credential()), new Unused()).ExecuteNativeText("budget", new NativeQuery("dax", dax), 1000));

        Assert.NotEmpty(direct.Rows);
        Assert.Equal(direct.Columns, through.Columns);
        Assert.Equal(direct.Rows.Count, through.Rows.Count);
        for (var i = 0; i < direct.Rows.Count; i++)
            foreach (var column in direct.Columns)
                Assert.Equal(Convert.ToString(direct.Rows[i][column], System.Globalization.CultureInfo.InvariantCulture), Convert.ToString(through.Rows[i][column], System.Globalization.CultureInfo.InvariantCulture));

        await using var connection = new OdbcProxyConnection(proxy.Endpoint, "budget", proxy.Holder, proxy.Credential());
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(async () =>
        {
            await using var result = await connection.QueryAsync(new DatabaseCommand("{\"refresh\":{\"type\":\"calculate\",\"objects\":[{\"database\":\"qis_budget\"}]}}"));
            await foreach (var _ in result.ReadBatchesAsync()) { }
        });
        Assert.Equal(OdbcProxyRules.NotAQuery, refused.Failure.Code);
    }

    [Fact]
    public async Task The_account_of_the_job_is_a_server_administrator_and_the_proxy_refuses_it_naming_what_it_may_do()
    {
        if (Skipped()) return;
        SsasExecutor.DeployModel(Ssas!, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "conformance", "ssas", "model.tmsl.json")));
        await using var proxy = (await Start(new Runner(new AdomdSsasRunner(), askServer: true))).AsAsyncDisposable();
        await using var connection = new OdbcProxyConnection(proxy.Endpoint, "budget", proxy.Holder, proxy.Credential());
        var refused = await Assert.ThrowsAsync<ConnectionApiException>(async () =>
        {
            await using var result = await connection.QueryAsync(new DatabaseCommand("EVALUATE ROW(\"x\", 1)"));
            await foreach (var _ in result.ReadBatchesAsync()) { }
        });
        Assert.Equal(OdbcProxyRules.ReadOnly, refused.Failure.Code);
        Assert.Contains("the ODBC proxy serves only an account that can read", refused.Message, StringComparison.Ordinal);
    }
}

internal static class ProxyStartExtensions
{
    public static ProxyHandle AsAsyncDisposable(this (WebApplication App, OdbcProxyEndpoint Endpoint, X509Certificate2 Holder, Func<string> Credential) started) =>
        new(started.App, started.Endpoint, started.Holder, started.Credential);
}

internal sealed class ProxyHandle(WebApplication app, OdbcProxyEndpoint endpoint, X509Certificate2 holder, Func<string> credential) : IAsyncDisposable
{
    public OdbcProxyEndpoint Endpoint { get; } = endpoint;

    public X509Certificate2 Holder { get; } = holder;

    public Func<string> Credential { get; } = credential;

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
    }
}
