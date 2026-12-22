using System.Net;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Hosting;
using DbDataKit.Hosting.Startup;
using DbDataKit.OdbcProxy;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace DbDataOdbcProxy;

/// <summary>What one start of the proxy runs with.</summary>
/// <param name="Service">Which of the two programs (<see cref="SuiteServices.OdbcProxy64"/> or <see cref="SuiteServices.OdbcProxy32"/>).</param>
/// <param name="Directory">The data folder: <c>server.yaml</c>, the paired consoles, the certificate, the join request.</param>
/// <param name="Listen">The management API's addresses, which the console calls.</param>
/// <param name="FlightListen">The Flight listener's address, which the services read through.</param>
public sealed record ProxySettings(SuiteService Service, string Directory, IReadOnlyList<Uri> Listen, Uri FlightListen)
{
    public string ServerYaml => Path.Combine(Directory, "server.yaml");

    /// <summary>The folder permissions check is off (<c>--skip-folder-permissions-check</c> or the setting in <c>server.yaml</c>).</summary>
    public bool SkipFolderPermissionsCheck { get; init; }

    public PairingFiles Pairing => new(ServerYaml);

    /// <summary>The instance id, made at the first start and kept in <c>server.yaml</c>; every console token and every read credential names it.</summary>
    public string InstanceId() => Pairing.InstanceId(Service.DataFolder, $"{Service.Program} server");
}

/// <summary>
/// The proxy's host. Two listeners, on two ports of the program's block, with one self-signed certificate:
/// <list type="bullet">
/// <item>the management API, which only a paired console calls: <c>/health</c>, <c>/version</c>, pairing by code, the join's callback, key rotation,
/// <c>/api/v1/certificate</c>, <c>/api/v1/status</c>, the sources (<see cref="ProxySourcesApi"/>) and the audit behind the console's token;</item>
/// <item>the Flight listener of <c>DbDataKit.OdbcProxy</c>, which the services read through: a client certificate is required, and every call carries a
/// credential a paired console signed.</item>
/// </list>
/// The proxy keeps no state database: its paired consoles are in <c>server.yaml</c>, the consoles it joined in <c>server-settings.json</c>, its sources
/// under <c>sources/</c> with their logins in its secret store, and its audit in <c>audit.log</c>.
/// Design: docs/odbc-proxy.md#the-proxy-as-a-windows-service
/// </summary>
public static class ProxyServer
{
    /// <summary>
    /// The certificate both listeners present, made at the first start in the data folder (<c>tls.pfx</c>, which only the identities below may read).
    /// Its password is in the proxy's own encrypted secret store (<see cref="ProxySecretStore"/>) under <see cref="DbDataKit.Secrets.CertificateSecrets.Server"/>.
    /// A certificate that is due is kept at the start: once the proxy runs, its console renews it, or the proxy itself while no console is paired.
    /// </summary>
    public static X509Certificate2 Certificate(SuiteService service, string directory) => Manage(service, directory).Load(renewWhenDue: false);

    /// <summary>The proxy's management certificate (<see cref="Certificate"/>), serving <paramref name="current"/> when given, so a console renews it in place.</summary>
    public static DbDataKit.Hosting.Certificates.ManagementCertificate Manage(SuiteService service, string directory, X509Certificate2? current = null, Action<string>? log = null)
    {
        var identities = Identities(service);
        var secrets = new DbDataKit.Hosting.Certificates.StoredPfxPassword(new ProxySecretStore(service, directory).Open);
        var provider = new DbDataKit.Hosting.Certificates.CertificateProvider(
            secrets, restrictFileAccess: path => DbDataKit.Security.Acl.AclHelper.Restrict(path, identities));
        var options = new DbDataKit.Hosting.Certificates.CertificateOptions
        {
            Mode = DbDataKit.Hosting.Certificates.CertificateMode.SelfSigned,
            Path = Path.Combine(directory, DbDataKit.Hosting.Certificates.DirectoryCertificate.PfxFileName),
            PasswordSecretName = DbDataKit.Secrets.CertificateSecrets.Server.ToString(),
        };
        return new DbDataKit.Hosting.Certificates.ManagementCertificate(options, provider, log: log, current: current);
    }

    /// <summary>Who may read the certificate's files: whoever runs the proxy now (the service, or an administrator starting it by hand), SYSTEM,
    /// Administrators and, on Windows, the service's own account.</summary>
    internal static List<string> Identities(SuiteService service)
    {
        List<string> identities = ["CurrentUser", "SYSTEM", "Administrators"];
        if (OperatingSystem.IsWindows()) identities.Add(DbDataKit.Hosting.WindowsService.ServiceSid.FromName(service.WindowsName));
        return identities;
    }

    /// <param name="providerFor">The provider that opens a source, by its definition; null (the program) takes the shipped ODBC provider. A test names another, since a build machine has no ODBC driver for its sources.</param>
    public static WebApplication Build(ProxySettings settings, X509Certificate2 certificate, Action<string> log, Func<DbDataKit.Connections.ConnectionDefinition, DbDataKit.Connections.IDbProvider?>? providerFor = null)
    {
        var files = settings.Pairing;
        var clients = files.Clients();
        var instanceId = settings.InstanceId();
        // both listeners present the certificate served now, which the console renews in place, or the proxy itself while no console is paired
        var management = Manage(settings.Service, settings.Directory, certificate, log);
        string Fingerprint() => PairingProof.CertificateFingerprint(management.Current!);
        var grants = new OdbcProxyGrantValidator(instanceId, clients);
        var sources = new ProxySources(settings.Directory, new ProxySecretStore(settings.Service, settings.Directory), providerFor);
        var audit = new ProxyAudit(settings.Directory);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(new LineLoggerProvider(log));
        // service mode, draining on stop, /health and /version, request limits: the host every DbData server shares
        builder.UseDbDataHost(host =>
        {
            host.Product = settings.Service.Program;
            host.ServiceName = settings.Service.WindowsName;
            host.Version = ProxyProgram.Version;
            if (settings.SkipFolderPermissionsCheck) host.Loosened.Add(FolderPermissions.Setting);
        });
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.AddServerHeader = false;
            foreach (var each in settings.Listen) o.Listen(ListenPorts.AddressOf(each), each.Port, listen => listen.UseHttps(management.Served));
        });
        builder.Services.AddSingleton<IHostedService>(sp => new ManagementCertificateUpkeep(management, () => !clients.All().Any(c => c.Kind == ClientKind.Console),
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataOdbcProxy.Certificate")));
        // the joins this proxy is waiting on, which the console's callback confirms during the join step of its start
        builder.Services.AddSingleton<PendingJoins>();
        // its suite certificate, renewed from the console it joined, and the policy the console publishes; its links' health for Monitoring
        builder.Services.AddSuiteTrust(settings.Directory, new ProxySecretStore(settings.Service, settings.Directory).Open);
        builder.Services.AddSingleton<IHostedService>(sp => new FlightListener(settings.FlightListen, management.Served, grants, sources, audit, log));

        var app = builder.Build();
        app.UseManagementApiVersion();
        app.UseDbDataPipeline();
        app.MapDbDataEndpoints();
        app.MapPairing(new PairingService(instanceId, Fingerprint, clients, files.Codes()));
        app.MapKeyRotation(new KeyRotationService(instanceId, clients, new MemoryReplayCache()));
        app.MapJoinCallback(app.Services.GetRequiredService<PendingJoins>());
        var tokens = new ConsoleTokenValidator(instanceId, clients, new MemoryReplayCache());
        app.UseManagementAuthentication(tokens, refused => log($"A call was refused ({refused.Failure}): {refused.Detail}"));
        app.MapSuiteTrust(app.Services.GetRequiredService<SuiteTrustService>());
        app.MapManagementCertificate(management, new JoinedConsoles(new FileServerSettings(Path.Combine(settings.Directory, FileServerSettings.FileName))));
        app.MapProxySources(sources, audit);
        // what a console needs to hand the proxy to its callers: the Flight listener's address and the certificate they pin
        app.MapGet("/api/v1/status", (HttpContext context) =>
        {
            if (!(context.ManagementTokenOrNull() is { } token && ManagementAuthorization.Authorize(token, ServerRole.Viewer).Allowed)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            return Results.Json(new Dictionary<string, object?>
            {
                ["product"] = settings.Service.Program,
                ["version"] = ProxyProgram.Version,
                ["instance"] = instanceId,
                ["bits"] = Environment.Is64BitProcess ? 64 : 32,
                ["flight"] = new Dictionary<string, object?> { ["port"] = settings.FlightListen.Port, ["fingerprint"] = Fingerprint() },
                ["protocol"] = OdbcProxyProtocol.Version,
            });
        });
        return app;
    }

    /// <summary>
    /// The join step of the start: joins the console a <c>join-request.yaml</c> in the data folder names, while the management API listens, so it
    /// answers the console's callback. The console becomes a paired client, and its key then signs the credentials the Flight listener accepts.
    /// </summary>
    public static async Task JoinAsync(WebApplication app, ProxySettings settings, X509Certificate2 certificate, CancellationToken ct)
    {
        try
        {
            await ServerJoin.RunAsync(settings.Directory,
                () => new JoiningServer(JoinProduct(settings.Service), settings.InstanceId(), Dns.GetHostName(), ServerJoin.AddressFor(settings.Listen[0]),
                    PairingProof.CertificateFingerprint(certificate), ConsoleSigningKey.Generate()),
                app.Services.GetRequiredService<PendingJoins>(), settings.Pairing.Clients(),
                new JoinedConsoles(new FileServerSettings(Path.Combine(settings.Directory, FileServerSettings.FileName))), ct,
                trust: app.Services.GetRequiredService<SuiteTrustService>().Folder);
        }
        catch (ServerJoinException ex) { throw StartupStepException.JoinFailed(ex.Console, ex.Answer, ex.Message, ex); }
    }

    /// <summary>The product a join token names for this program, the console's word for it: its folder name, <c>proxy-x64</c> or <c>proxy-x32</c>.</summary>
    public static string JoinProduct(SuiteService service) => service.DataFolder;

    /// <summary>The Flight listener, started and stopped with the management API's host so the service manager sees one service.</summary>
    private sealed class FlightListener(Uri listen, DbDataKit.Hosting.Certificates.ServedCertificate certificate, OdbcProxyGrantValidator grants, ProxySources sources, ProxyAudit audit, Action<string> log) : IHostedService, IAsyncDisposable
    {
        private WebApplication? _app;

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(new LineLoggerProvider(log));
            builder.WebHost.ConfigureKestrel(k => OdbcProxyListener.Listen(k, listen.Port, () => certificate.Current, ListenPorts.AddressOf(listen)));
            // the sources a console published, read from the data folder on each call; a source no console published is refused as unknown-source
            builder.Services.AddOdbcProxy(grants, sources, new OdbcProxyServerOptions { Audit = audit, Ssas = new DbDataKit.Semantic.Ssas.AdomdSsasRunner() });
            _app = builder.Build();
            _app.MapOdbcProxy();
            await _app.StartAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            if (_app is not null) await _app.StopAsync(cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync()
        {
            if (_app is not null) await _app.DisposeAsync().ConfigureAwait(false);
        }
    }
}

/// <summary>Sends the host's log lines (warnings and above, and the proxy's own) to a function: standard error, which the service's event log gets too.</summary>
internal sealed class LineLoggerProvider(Action<string> write) : ILoggerProvider
{
    public ILogger CreateLogger(string categoryName) => new LineLogger(categoryName, write);

    public void Dispose()
    {
    }

    private sealed class LineLogger(string category, Action<string> write) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) =>
            logLevel >= LogLevel.Information && category.StartsWith("DbDataKit.OdbcProxy", StringComparison.Ordinal) || logLevel >= LogLevel.Warning;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            write($"{logLevel}: {formatter(state, exception)}" + (exception is null ? "" : $" ({exception})"));
        }
    }
}
