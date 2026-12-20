using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using DbDataKit.Hosting;
using DbDataKit.Identity;
using DbDataKit.Secrets.Store;
using DbDataKit.State;
using DbDataKit.Testing;
using DbDataKit.Testing.State;
using DbDataKit.Web.Auth;
using DbDataKit.Web.Trust;
using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Host.Front.Tests;

/// <summary>
/// The front on HTTP.sys, on Windows: a person signs in with Windows through the front at a stand-in for the Gateway's identity home (the real home,
/// behind the step every service's pipeline starts with), and gets a session with their groups; the home's record of the sign-in names the client's
/// address; a request to the home's own port is not signed in; a Flight SQL query passes over TLS with a certificate of the machine's store; and the
/// install's firewall rules are made and removed.
/// </summary>
public sealed class WindowsFrontTests : IAsyncLifetime
{
    private const string Server = "build-1";
    private static readonly AuthProduct Product = new("DbDataFrontTest", "identity invite");

    private readonly TestStateDatabases _states = new();
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ddk-front-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly ConcurrentQueue<string> _homeLog = new();
    private readonly byte[] _key = HostFrontHeader.KeyFrom(RandomNumberGenerator.GetBytes(32));
    private StateDatabase _database = null!;
    private WebApplication? _home, _front;
    private int _homePort;

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(_directory);
        _database = _states.Open("state.db", IdentityHomeState.Modules);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var app in new[] { _front, _home })
            if (app is not null)
            {
                await app.StopAsync();
                await app.DisposeAsync();
            }
        _states.Dispose();
        try { Directory.Delete(_directory, true); } catch (IOException) { /* released later */ }
    }

    /// <summary>The identity home as the Gateway runs it in a container of the host service: its Windows sign-in comes through the front.</summary>
    private async Task StartHomeAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        _homePort = TestPorts.Free();
        builder.WebHost.UseUrls($"http://127.0.0.1:{_homePort}");
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new QueueLogger(_homeLog));
        builder.AddIdentityHome(new IdentityHomeOptions(new Uri("https://home.example.invalid"), _directory, _ => _database, _ => new KeySigningKeyProtector(RandomNumberGenerator.GetBytes(32)),
            Product, Windows: new WindowsUpstream(Front: true)));
        var app = builder.Build();
        app.UseHostFront(new HostFrontKeys(() => [_key]));
        app.MapIdentityHome(_ => { });
        await app.StartAsync();
        _home = app;
    }

    private async Task<int> StartFrontAsync(bool tls, params FrontRoute[] routes)
    {
        _front = WindowsFront.Build(new FrontOptions { Routes = routes, Key = _ => _key, Tls = tls });
        await _front.StartAsync();
        return routes[0].Port;
    }

    /// <summary>A browser with the Windows account the tests run as, connecting from 127.0.0.2, so the address the front saw differs from the front's own.</summary>
    private static HttpClient Browser(int port) => new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        Credentials = CredentialCache.DefaultCredentials,
        ConnectCallback = async (context, ct) =>
        {
            var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                socket.Bind(new IPEndPoint(IPAddress.Parse("127.0.0.2"), 0));
                await socket.ConnectAsync(new IPEndPoint(IPAddress.Loopback, context.DnsEndPoint.Port), ct);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        },
    }) { BaseAddress = new Uri($"http://localhost:{port}") };

    private static string? SessionCookie(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies.Select(c => c.Split(';')[0]).FirstOrDefault(c => c.StartsWith(Product.SessionCookie + "=", StringComparison.Ordinal) && c.Split('=', 2)[1].Length > 0) : null;

    [Fact]
    public async Task A_person_signs_in_with_windows_through_the_front_and_gets_a_session_with_their_groups_and_the_record_names_their_address()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows only: HTTP.sys and Negotiate with the account the tests run as"); return; }
        await StartHomeAsync();
        var port = await StartFrontAsync(tls: false, new FrontRoute("gateway", "public", TestPorts.Free(), new Uri($"http://127.0.0.1:{_homePort}/")));
        // BUILTIN\Users: every account the tests could run as is in it
        new HomeDirectory(_database).MapExternalGroup(ExternalSources.Windows, "S-1-5-32-545", Server, ServerRole.Operator);

        using var browser = Browser(port);
        var signedIn = await browser.GetAsync(UpstreamSignIn.WindowsPath + "?returnUrl=" + Uri.EscapeDataString("/identity/authorize?client_id=x"), TestContext.Current.CancellationToken);
        Assert.True(signedIn.StatusCode == HttpStatusCode.Redirect, $"the sign-in answered {(int)signedIn.StatusCode}: {await signedIn.Content.ReadAsStringAsync(TestContext.Current.CancellationToken)}");
        Assert.StartsWith(IdentityHome.SignInPath + "?returnUrl=", signedIn.Headers.Location!.OriginalString);
        Assert.NotNull(SessionCookie(signedIn));
        // the marker the home asked the front's challenge with never reaches the browser
        Assert.False(signedIn.Headers.Contains(HostFrontHeader.ChallengeName));

        var me = WindowsIdentity.GetCurrent();
        var user = new IdentityUserStore(_database).FindByCredential(CredentialMethods.Windows, me.User!.Value);
        Assert.NotNull(user);
        var directory = new HomeDirectory(_database);
        Assert.Contains(directory.ExternalGroupsOf(user.Id), g => g.Source == ExternalSources.Windows && g.Group == "s-1-5-32-545");
        Assert.Contains(directory.ExternalGroupsOf(user.Id), g => g.Group == @"builtin\users");
        Assert.True(directory.RolesOn(user.Id, Server).Roles.HasFlag(ServerRole.Operator));
        // the home's record of the sign-in names the client's address, not the front's
        Assert.Contains(_homeLog, line => line.Contains($"signed in at the identity home through {ExternalSources.Windows} from 127.0.0.2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_request_to_the_homes_own_port_without_a_valid_header_signs_nobody_in()
    {
        await StartHomeAsync();
        using var direct = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseDefaultCredentials = true }) { BaseAddress = new Uri($"http://127.0.0.1:{_homePort}") };

        var none = await direct.GetAsync(UpstreamSignIn.WindowsPath, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, none.StatusCode);
        Assert.Null(SessionCookie(none));

        // a header a program on the machine made up, naming an account, signed with a key that is not the service's
        const string sid = "S-1-5-21-1-2-3-1001";
        var forged = HostFrontHeader.Sign(new FrontClaims("10.0.0.5", 1, "localhost", new FrontAccount(sid, @"CLEARWATER\ada", null, []), DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()),
            HostFrontHeader.KeyFrom(RandomNumberGenerator.GetBytes(32)));
        using var request = new HttpRequestMessage(HttpMethod.Get, UpstreamSignIn.WindowsPath);
        request.Headers.TryAddWithoutValidation(HostFrontHeader.Name, forged);
        var refused = await direct.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Null(SessionCookie(refused));
        Assert.Null(new IdentityUserStore(_database).FindByCredential(CredentialMethods.Windows, sid));
    }

    [Fact]
    public async Task Through_a_front_that_signs_nobody_in_the_windows_sign_in_asks_for_the_account_and_the_browser_never_sees_the_marker()
    {
        await StartHomeAsync();
        var port = TestPorts.Free();
        _front = WindowsFront.Build(new FrontOptions { Routes = [new FrontRoute("gateway", "public", port, new Uri($"http://127.0.0.1:{_homePort}/"))], Key = _ => _key, HttpSys = false, Tls = false });
        await _front.StartAsync();

        using var browser = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri($"http://127.0.0.1:{port}") };
        var asked = await browser.GetAsync(UpstreamSignIn.WindowsPath, TestContext.Current.CancellationToken);
        // the home took the front's header and asked for the account; a front on Kestrel has no Windows sign-in to answer with, so the 401 passes on
        Assert.Equal(HttpStatusCode.Unauthorized, asked.StatusCode);
        Assert.False(asked.Headers.Contains(HostFrontHeader.ChallengeName));
        Assert.Null(SessionCookie(asked));
    }

    [Fact]
    public async Task A_flight_sql_query_passes_through_the_front_over_tls_with_the_certificate_of_the_machines_store()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows only: HTTP.sys and the machine's certificate store"); return; }
        await using var service = await StandInService.StartAsync();
        var port = TestPorts.Free();
        var name = "front-" + Guid.NewGuid().ToString("N")[..8] + ".localhost";
        using var certificate = MachineCertificate("CN=" + name, name);
        try
        {
            FrontCertificates.Bind([new HostFrontName("localhost", "CN=" + name)], [port], DateTimeOffset.UtcNow);
            await StartFrontAsync(tls: true, new FrontRoute("gateway", "flight", port, new Uri($"http://127.0.0.1:{service.FlightPort}/"), Grpc: true));
            var served = new List<string>();
            var handler = new SocketsHttpHandler
            {
                SslOptions = new System.Net.Security.SslClientAuthenticationOptions
                {
                    #pragma warning disable CA5359 // the test's own certificate; the test checks which one the front serves
                    RemoteCertificateValidationCallback = (_, cert, _, _) => { served.Add(cert!.Subject); return true; },
                    #pragma warning restore CA5359
                },
            };
            using var channel = GrpcChannel.ForAddress($"https://localhost:{port}", new GrpcChannelOptions { HttpHandler = handler });
            Assert.Equal(1, await FlightQuery.RunAsync(channel));
            Assert.Contains("CN=" + name, served);
            Assert.True(service.FlightClients.TryDequeue(out var seen));
            Assert.True(IPAddress.IsLoopback(IPAddress.Parse(seen!)));
        }
        finally
        {
            FrontCertificates.Unbind([new HostFrontName("localhost", "CN=" + name)], [port]);
            using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadWrite);
            store.Remove(certificate);
        }
    }

    [Fact]
    public void The_install_makes_a_firewall_rule_for_each_of_the_fronts_ports_and_removes_them()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows only: the Windows firewall"); return; }
        int[] ports = [TestPorts.Free(), TestPorts.Free()];
        try
        {
            FrontFirewall.Allow(ports);
            Assert.All(ports, p => Assert.True(FrontFirewall.Exists(p), $"no rule {FrontFirewall.RuleName(p)}"));
            // made again, it replaces its rule rather than adding a second
            FrontFirewall.Allow(ports);
            Assert.All(ports, p => Assert.True(FrontFirewall.Exists(p)));
        }
        finally
        {
            FrontFirewall.Remove(ports);
        }
        Assert.All(ports, p => Assert.False(FrontFirewall.Exists(p)));
    }

    [Fact]
    public void A_certificate_named_by_its_subject_is_the_newest_valid_one_and_one_not_there_is_refused_naming_it()
    {
        if (!OperatingSystem.IsWindows()) { Assert.Skip("Windows only: the machine's certificate store"); return; }
        var name = "front-" + Guid.NewGuid().ToString("N")[..8] + ".localhost";
        using var older = MachineCertificate("CN=" + name, name, days: 10);
        using var newer = MachineCertificate("CN=" + name, name, days: 40);
        try
        {
            Assert.Equal(newer.Thumbprint, FrontCertificates.Find("CN=" + name, DateTimeOffset.UtcNow).Thumbprint);
            Assert.Equal(older.Thumbprint, FrontCertificates.Find(older.Thumbprint, DateTimeOffset.UtcNow).Thumbprint);
            var missing = Assert.Throws<FrontException>(() => FrontCertificates.Find("CN=nobody.invalid", DateTimeOffset.UtcNow));
            Assert.Contains("CN=nobody.invalid", missing.Message);
        }
        finally
        {
            using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
            store.Open(OpenFlags.ReadWrite);
            store.Remove(older);
            store.Remove(newer);
        }
    }

    /// <summary>A self-signed server certificate for <paramref name="dns"/> and localhost, added to the machine's store with its private key.</summary>
    private static X509Certificate2 MachineCertificate(string subject, string dns, int days = 30)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(dns);
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());
        using var made = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(days));
        var stored = X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx, "pw"), "pw", X509KeyStorageFlags.MachineKeySet | X509KeyStorageFlags.PersistKeySet);
        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        store.Add(stored);
        return stored;
    }

    private sealed class QueueLogger(ConcurrentQueue<string> lines) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) => lines.Enqueue(formatter(state, exception));
    }
}
