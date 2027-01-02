using System.Net;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.OdbcProxy.Tests;

/// <summary>
/// A proxy on a loopback port with its suite certificate (proxy group <see cref="ProxyGroup"/>), serving DuckDB files as its sources (in place of ODBC
/// data sources, which need a driver on the machine), a Runner of group <see cref="Group"/> the policy lets read them, a Runner of group
/// <see cref="OtherGroup"/> the policy lets read <c>sales</c> only through another proxy group, a Gateway of group <see cref="GatewayGroup"/> the policy lets
/// read <c>budget</c>, a Gateway of group <see cref="OtherGatewayGroup"/> it lets read nothing, and the console, which the policy lets read nothing. The proxy
/// is joined as <see cref="ProxyName"/> (<see cref="Joined"/>), and keeps the detail of each failure in <see cref="Failures"/>.
/// </summary>
public sealed class ProxyRig : IAsyncDisposable
{
    public const string ProxyGroup = "windows";
    public const string Group = "runner-group-1";
    public const string OtherGroup = "runner-group-2";
    public const string GatewayGroup = "gateway-group-1";
    public const string OtherGatewayGroup = "gateway-group-2";
    public const string ProxyName = "winsrv01";
    public const string ProxyInstance = "proxy-1";

    /// <summary>The sources the policy lets <see cref="Group"/> read through this proxy: those it serves, and two it does not.</summary>
    private static readonly string[] Allowed = ["sales", "hr", "writable", "warehouse", "budget", "budget-writer", "budget2", "finance", "nowhere"];

    private readonly WebApplication _app;
    private readonly string _folder;
    private readonly LocalSuiteIssuer _suite;

    public OdbcProxyEndpoint Endpoint { get; }

    /// <summary>A Runner of <see cref="Group"/>.</summary>
    public SuiteClient Caller { get; }

    /// <summary>A Runner of <see cref="OtherGroup"/>.</summary>
    public SuiteClient Stranger { get; }

    /// <summary>The console.</summary>
    public SuiteClient Console { get; }

    /// <summary>A Gateway of <see cref="GatewayGroup"/>.</summary>
    public SuiteClient Gateway { get; private init; } = null!;

    /// <summary>A Gateway of <see cref="OtherGatewayGroup"/>.</summary>
    public SuiteClient OtherGateway { get; private init; } = null!;

    /// <summary>The proxy as the console's list of joined proxies names it.</summary>
    public IReadOnlyList<JoinedProxy> Joined => [new JoinedProxy(ProxyName, ProxyInstance, ProxyGroup, Endpoint.Address)];

    /// <summary>Where the proxy keeps the detail of each failure.</summary>
    public DbDataKit.Logs.LogBook Failures { get; private init; } = null!;

    public string SalesFile { get; }

    /// <summary>The SHA-256 hash of the proxy's suite certificate, for calls made by hand that check nothing else of it.</summary>
    public string ProxyCertificate { get; private init; } = "";

    private ProxyRig(string folder, LocalSuiteIssuer suite, WebApplication app, OdbcProxyEndpoint endpoint, SuiteClient caller, SuiteClient stranger, SuiteClient console, string sales)
    {
        _folder = folder;
        _suite = suite;
        _app = app;
        Endpoint = endpoint;
        Caller = caller;
        Stranger = stranger;
        Console = console;
        SalesFile = sales;
    }

    public static ConnectionContext DuckDb(string name, string file, AccessMode access = AccessMode.Readonly) => new()
    {
        Definition = new ConnectionDefinition { Name = name, Engine = EngineNames.DuckDb, Access = access, Address = new AddressSpec { Database = file } },
    };

    private static async Task<SuiteTrustFolder> AdmitAsync(LocalSuiteIssuer suite, string root, SuiteName name)
    {
        var directory = Directory.CreateDirectory(Path.Combine(root, name.Kind + "-" + name.Instance)).FullName;
        var folder = new SuiteTrustFolder(directory, new FileSuiteKeys(Path.Combine(directory, "keys.json")));
        await suite.AdmitAsync(folder, name, ["127.0.0.1", "localhost"], []);
        return folder;
    }

    /// <summary>Starts a proxy that serves <c>sales</c> (a table <c>orders</c> of <paramref name="rows"/> rows), <c>hr</c>, <c>writable</c> (not read-only) and <paramref name="extra"/>.</summary>
    public static async Task<ProxyRig> StartAsync(int rows = 20000, OdbcProxySource? extra = null, IOdbcProxyAudit? audit = null, DbDataKit.Semantic.Ssas.ISsasQueryRunner? ssas = null)
    {
        var folder = Directory.CreateTempSubdirectory("dbdatakit-odbcproxy-").FullName;
        var sales = Path.Combine(folder, "sales.duckdb");
        var hr = Path.Combine(folder, "hr.duckdb");
        await using (var db = await DbDataKit.Connectors.DatabaseConnector.OpenAsync(DuckDb("sales", sales, AccessMode.Readwrite)))
        {
            await db.ExecuteAsync(new DatabaseCommand("CREATE TABLE orders (id INTEGER PRIMARY KEY, region VARCHAR, amount DECIMAL(10,2))"));
            await db.ExecuteAsync(new DatabaseCommand(
                $"INSERT INTO orders SELECT i, CASE WHEN i % 2 = 0 THEN 'east' ELSE 'west' END, (i % 100) + 0.5 FROM range(1, {rows + 1}) t(i)"));
        }
        await using (var db = await DbDataKit.Connectors.DatabaseConnector.OpenAsync(DuckDb("hr", hr, AccessMode.Readwrite)))
            await db.ExecuteAsync(new DatabaseCommand("CREATE TABLE people (id INTEGER, name VARCHAR)"));

        var suite = new LocalSuiteIssuer();
        suite.Rules = TrustPolicy.Read(
            "schema: trust-policy/1\nrules:\n"
            + string.Concat(Allowed.Select(s => $"  - caller: runner/{Group}\n    read_source: {s}\n    proxy: proxy/{ProxyGroup}\n"))
            + $"  - caller: runner/{OtherGroup}\n    read_source: sales\n    proxy: proxy/elsewhere\n"
            + $"  - caller: gateway/{GatewayGroup}\n    read_source: budget\n    proxy: proxy/{ProxyGroup}\n",
            "trust-policy.yaml");
        var trust = Path.Combine(folder, "trust");
        var proxy = await AdmitAsync(suite, trust, SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Proxy, ProxyGroup, ProxyInstance));
        var caller = await AdmitAsync(suite, trust, SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, Group, "runner-1"));
        var stranger = await AdmitAsync(suite, trust, SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, OtherGroup, "runner-2"));
        var console = await AdmitAsync(suite, trust, SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Console, null, "console-1"));
        var gateway = await AdmitAsync(suite, trust, SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Gateway, GatewayGroup, "gateway-1"));
        var otherGateway = await AdmitAsync(suite, trust, SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Gateway, OtherGatewayGroup, "gateway-2"));
        // the policy the proxy holds lists every certificate issued above
        suite.Publish(proxy, caller, stranger, console, gateway, otherGateway);
        var failures = DbDataKit.Logs.LogBook.Open(Directory.CreateDirectory(Path.Combine(folder, "log")).FullName);

        var sources = new OdbcProxySourceList([
            new OdbcProxySource("sales", DuckDb("sales", sales)),
            new OdbcProxySource("hr", DuckDb("hr", hr)),
            new OdbcProxySource("writable", DuckDb("writable", hr, AccessMode.Readwrite)),
            .. extra is null ? Array.Empty<OdbcProxySource>() : [extra],
        ]);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => OdbcProxyListener.Listen(k, 0, new SuiteListener(proxy, () => null), IPAddress.Loopback));
        builder.Services.AddOdbcProxy(new OdbcProxyAccess(proxy), sources, new OdbcProxyServerOptions { Audit = audit, Ssas = ssas, Failures = failures });
        var app = builder.Build();
        app.MapOdbcProxy();
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var endpoint = new OdbcProxyEndpoint(new Uri(address.Replace("[::]", "127.0.0.1", StringComparison.Ordinal)), ProxyGroup);
        using var served = proxy.Certificate()!;
        return new ProxyRig(folder, suite, app, endpoint, new SuiteClient(caller), new SuiteClient(stranger), new SuiteClient(console), sales)
        {
            ProxyCertificate = served.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256),
            Gateway = new SuiteClient(gateway),
            OtherGateway = new SuiteClient(otherGateway),
            Failures = failures,
        };
    }

    /// <summary>A connection to <paramref name="source"/> made by <paramref name="by"/> (the Runner of <see cref="Group"/> by default).</summary>
    public Task<OdbcProxyConnection> ConnectAsync(string source, string? compression = null, string? onBehalfOf = null, SuiteClient? by = null) =>
        OdbcProxyConnection.OpenAsync(by ?? Caller, Endpoint, source, compression, onBehalfOf);

    /// <summary>The TLS of a call by <paramref name="by"/> (the Runner of <see cref="Group"/> by default) to this proxy, for calls made by hand.</summary>
    public Task<SocketsHttpHandler> HandlerAsync(SuiteClient? by = null) => (by ?? Caller).HandlerAsync(Endpoint.Expect);

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
        Failures.Dispose();
        _suite.Dispose();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // a DuckDB file still held by a pooled handle; the temp folder is the system's to clean
        }
    }
}
