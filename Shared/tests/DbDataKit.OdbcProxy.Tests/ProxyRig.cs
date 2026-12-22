using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.OdbcProxy.Tests;

/// <summary>A paired console as the proxy knows it.</summary>
public sealed class Consoles(params PairedClient[] list) : IPairedClients
{
    public PairedClient? Find(string clientId) => list.FirstOrDefault(c => c.Id == clientId);
}

/// <summary>Self-signed certificates with their keys, usable for TLS on every platform (Windows needs a key that is not ephemeral).</summary>
public static class Certificates
{
    public static X509Certificate2 Make(string name)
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
}

/// <summary>
/// A proxy on a loopback port with one console paired, serving DuckDB files as its sources (in place of ODBC data sources, which need a driver on the
/// machine), and a group whose certificate the console's credentials are bound to.
/// </summary>
public sealed class ProxyRig : IAsyncDisposable
{
    public const string ProxyId = "dbdatakit-proxy-test";
    public const string ConsoleId = "console-1";
    public const string Group = "runner-group-1";

    private readonly WebApplication _app;
    private readonly string _folder;

    public ConsoleSigningKey ConsoleKey { get; }

    public X509Certificate2 ProxyCertificate { get; }

    public X509Certificate2 GroupCertificate { get; } = Certificates.Make("runner-group");

    public OdbcProxyEndpoint Endpoint { get; }

    public OdbcProxyGrantIssuer Issuer => new(ConsoleId, ConsoleKey);

    public string SalesFile { get; }

    private ProxyRig(string folder, WebApplication app, OdbcProxyEndpoint endpoint, ConsoleSigningKey key, X509Certificate2 proxyCertificate, string sales)
    {
        _folder = folder;
        _app = app;
        Endpoint = endpoint;
        ConsoleKey = key;
        ProxyCertificate = proxyCertificate;
        SalesFile = sales;
    }

    public static ConnectionContext DuckDb(string name, string file, AccessMode access = AccessMode.Readonly) => new()
    {
        Definition = new ConnectionDefinition { Name = name, Engine = EngineNames.DuckDb, Access = access, Address = new AddressSpec { Database = file } },
    };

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

        var key = ConsoleSigningKey.Generate();
        var certificate = Certificates.Make("proxy");
        var consoles = new Consoles(new PairedClient(ConsoleId, "the console", key.PublicKey, ServerRole.Admin));
        var sources = new OdbcProxySourceList([
            new OdbcProxySource("sales", DuckDb("sales", sales)),
            new OdbcProxySource("hr", DuckDb("hr", hr)),
            new OdbcProxySource("writable", DuckDb("writable", hr, AccessMode.Readwrite)),
            .. extra is null ? Array.Empty<OdbcProxySource>() : [extra],
        ]);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k => OdbcProxyListener.Listen(k, 0, certificate, IPAddress.Loopback));
        builder.Services.AddOdbcProxy(new OdbcProxyGrantValidator(ProxyId, consoles), sources, new OdbcProxyServerOptions { Audit = audit, Ssas = ssas });
        var app = builder.Build();
        app.MapOdbcProxy();
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        var endpoint = new OdbcProxyEndpoint(new Uri(address.Replace("[::]", "127.0.0.1", StringComparison.Ordinal)), OdbcProxyGrant.Fingerprint(certificate));
        return new ProxyRig(folder, app, endpoint, key, certificate, sales);
    }

    /// <summary>A credential the console signs for the group to read <paramref name="source"/>, bound to <paramref name="holder"/> (the group's certificate by default).</summary>
    public string Grant(string source, X509Certificate2? holder = null, string proxy = ProxyId, TimeSpan? lifetime = null) =>
        Issuer.Issue(new OdbcProxyGrantRequest(proxy, Group, source, OdbcProxyGrant.Fingerprint(holder ?? GroupCertificate)), lifetime ?? TimeSpan.FromDays(30));

    /// <summary>The group's connection to a source with a credential for it.</summary>
    public OdbcProxyConnection Connect(string source, string? grant = null, string? compression = null, string? onBehalfOf = null) =>
        new(Endpoint, source, GroupCertificate, grant ?? Grant(source), compression, onBehalfOf);

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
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
