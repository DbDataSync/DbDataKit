using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Cli;
using DbDataKit.Connections.Api;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Hosting.Startup;
using DbDataKit.OdbcProxy;
using DbDataKit.Testing;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Logging;

namespace DbDataOdbcProxy.Tests;

/// <summary>
/// The proxy as it runs on a machine: it joins a console with the command the console printed, keeps the console as its paired client, and then
/// accepts on its Flight listener the credentials that console signs. Its two listeners keep their ports from the first start.
/// </summary>
public sealed class ProxyTests : IAsyncLifetime
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("proxy-");
    private readonly ConsoleIdentity _console = new("console-test", ConsoleSigningKey.Generate());
    private readonly MemoryJoinTokenStore _tokens = new();
    private WebApplication _consoleHost = null!;
    private Uri _consoleUrl = null!;
    private string _consoleFingerprint = "";
    private readonly DbDataKit.Trust.LocalSuiteIssuer _suite = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        // the console's listener for peers presents a certificate of the suite, with the issuing key's and the root after it
        using var credential = _suite.Peer(DbDataKit.Trust.SuiteName.Of("console", null, "console-test"), "127.0.0.1", "localhost");
        var certificate = credential.WithKey();
        var chain = credential.Chain();
        _consoleFingerprint = DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(certificate);
        _suite.ConsoleThumbprint = _consoleFingerprint;
        _consoleHost = await TestPorts.StartAsync(() =>
        {
            var port = TestPorts.Free();
            _consoleUrl = new Uri($"https://127.0.0.1:{port}");
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port, l => l.UseHttps(https => { https.ServerCertificate = certificate; https.ServerCertificateChain = chain; })));
            var app = builder.Build();
            app.MapJoin(new JoinService(_console, "Test console", _suite, _tokens, new HttpJoinCallback(TimeSpan.FromSeconds(10)),
                new FileAuditLog(Path.Combine(_folder.FullName, "console-audit.log"))));
            return app;
        });
    }

    public async ValueTask DisposeAsync()
    {
        await _consoleHost.DisposeAsync();
        _folder.Delete(recursive: true);
        _suite.Dispose();
    }

    private static X509Certificate2 SelfSigned(string name)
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

    [Fact]
    public async Task The_proxy_joins_the_console_with_the_printed_command_and_then_accepts_what_that_console_signs()
    {
        var service = SuiteServices.OdbcProxy64;
        var minted = JoinTokens.Mint(new JoinScope(ProxyServer.JoinProduct(service), ServerRole.Admin), "user-7", "Ada");
        _tokens.Add(minted.Record);
        var (output, error) = (new StringWriter(), new StringWriter());
        var exit = await ProxyCli.Router(service).RunAsync(
            ["pair", "--host", _consoleUrl.ToString(), "--token", minted.Token, "--suite-root", Thumbprints.Format(_suite.RootFingerprint), "--repo", _folder.FullName],
            new CliContext(output, error, TextReader.Null, Ct));
        Assert.True(exit == 0, error.ToString());
        Assert.True(File.Exists(ServerJoin.RequestPath(_folder.FullName)));

        using var certificate = ProxyServer.Certificate(service, _folder.FullName);
        ProxySettings settings = null!;
        await using var app = await TestPorts.StartAsync(() =>
        {
            settings = new ProxySettings(service, _folder.FullName, [new Uri($"https://127.0.0.1:{TestPorts.Free()}")], new Uri($"https://127.0.0.1:{TestPorts.Free()}"));
            return ProxyServer.Build(settings, certificate, _ => { });
        });
        await ProxyServer.JoinAsync(app, settings, certificate, Ct);

        Assert.False(File.Exists(ServerJoin.RequestPath(_folder.FullName)));
        var paired = settings.Pairing.Clients().Find(_console.Id)!;
        Assert.Equal(ClientKind.Console, paired.Kind);
        Assert.NotNull(new JoinedConsoles(new FileServerSettings(Path.Combine(_folder.FullName, FileServerSettings.FileName))).Find(_console.Id));

        // a credential the joined console signs passes the proxy's check; the proxy serves no source yet, so the read is refused as unknown-source
        using var holder = SelfSigned("runner-group");
        var grant = new OdbcProxyGrantIssuer(_console.Id, _console.Key).Issue(
            new OdbcProxyGrantRequest(settings.InstanceId(), "group-1", "sales", OdbcProxyGrant.Fingerprint(holder)), TimeSpan.FromMinutes(5));
        var endpoint = new OdbcProxyEndpoint(settings.FlightListen, DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(certificate));
        await using (var connection = new OdbcProxyConnection(endpoint, "sales", holder, grant))
        {
            var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.QueryAsync(new DatabaseCommand("SELECT 1"), cancellationToken: Ct));
            Assert.Equal(OdbcProxyRules.UnknownSource, refused.Failure.Code);
        }

        // one another console signed is refused before the source is looked at
        var stranger = new OdbcProxyGrantIssuer("console-other", ConsoleSigningKey.Generate()).Issue(
            new OdbcProxyGrantRequest(settings.InstanceId(), "group-1", "sales", OdbcProxyGrant.Fingerprint(holder)), TimeSpan.FromMinutes(5));
        await using (var connection = new OdbcProxyConnection(endpoint, "sales", holder, stranger))
        {
            var refused = await Assert.ThrowsAsync<ConnectionApiException>(() => connection.QueryAsync(new DatabaseCommand("SELECT 1"), cancellationToken: Ct));
            Assert.NotEqual(OdbcProxyRules.UnknownSource, refused.Failure.Code);
        }

        // the management API answers /version as the program, and its status only to a console's token
        using var client = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true });
        Assert.Contains("\"product\":\"dbdatakit-proxy-x64\"", await client.GetStringAsync(new Uri(settings.Listen[0], "/version"), Ct));
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(new Uri(settings.Listen[0], "/api/v1/status"), Ct)).StatusCode);
        await app.StopAsync(Ct);
    }

    [Fact]
    public void The_Flight_listener_takes_a_free_port_of_the_block_and_keeps_it_once_pinned()
    {
        var service = SuiteServices.OdbcProxy32;
        var settingsFile = Path.Combine(_folder.FullName, "server.yaml");
        var management = ListenPorts.ResolveAll(service, null, settingsFile, ProxyProgram.DefaultListen(service), [], (_, _) => true);
        Assert.Equal(7885, management.Port);

        var (flight, chosen) = ProxyProgram.ResolveFlight(service, settingsFile, management, [], (_, port) => port != 7886);
        Assert.Equal((new Uri("https://0.0.0.0:7887"), true), (flight, chosen));
        ProxyProgram.PinFlight(settingsFile, flight);
        Assert.Equal((flight, false), ProxyProgram.ResolveFlight(service, settingsFile, management, [], (_, _) => false));

        File.WriteAllText(settingsFile, "flight_listen: http://0.0.0.0:7887\n");
        var refused = Assert.Throws<InvalidOperationException>(() => ProxyProgram.ReadFlight(settingsFile));
        Assert.Contains(settingsFile, refused.Message);
    }

    [Fact]
    public void Each_program_has_its_own_folder_under_the_data_root()
    {
        var root = Path.Combine(_folder.FullName, "data");
        Assert.Equal(Path.Combine(root, "proxy-x64"), ProxyProgram.DefaultFolder(SuiteServices.OdbcProxy64, name => name == "DBDATAKIT_DATA" ? root : null));
        Assert.Equal(SuiteServices.MachineDataFolder(SuiteServices.OdbcProxy32), ProxyProgram.DefaultFolder(SuiteServices.OdbcProxy32, _ => null));
        Assert.Equal(Environment.Is64BitProcess ? SuiteServices.OdbcProxy64 : SuiteServices.OdbcProxy32, ProxyProgram.Current);
    }

    [Theory]
    [InlineData("dbdatakit-proxy-x64", "DbDataOdbcProxy64")]
    [InlineData("dbdatakit-proxy-x32", "DbDataOdbcProxy32")]
    public void Each_program_registers_as_its_own_service_with_its_event_log_source(string program, string windowsName)
    {
        var service = SuiteServices.OdbcProxies.Single(s => s.Program == program);
        var data = Path.Combine(_folder.FullName, service.DataFolder);
        var context = ProxyService.Context(new ProxyServiceEnvironment
        {
            Service = service,
            Scm = new DbDataKit.Hosting.WindowsService.InMemoryServiceControlManager(),
            Acl = new DbDataKit.Security.Acl.FileSystemAclService(),
            Elevation = new DbDataKit.Hosting.Cli.ElevationDetector(),
            BinaryPath = Path.Combine(_folder.FullName, "bin", program + ".exe"),
            DefaultDataDirectory = data,
        });

        Assert.Equal((windowsName, program, service.Description), (context.ServiceName, context.EventLogSource, context.Description));
        Assert.Equal(["server", "run", "--repo", data], context.Arguments);
        Assert.Equal($@"NT SERVICE\{windowsName}", service.WindowsAccount);
    }
}
