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
/// <param name="Directory">The data folder: <c>server.yaml</c>, the certificate, the suite trust folder, the join request.</param>
/// <param name="Listen">The management API's addresses, which the console calls.</param>
/// <param name="FlightListen">The Flight listener's address, which the services read through.</param>
public sealed record ProxySettings(SuiteService Service, string Directory, IReadOnlyList<Uri> Listen, Uri FlightListen)
{
    public string ServerYaml => Path.Combine(Directory, "server.yaml");

    /// <summary>The folder permissions check is off (<c>--skip-folder-permissions-check</c> or the setting in <c>server.yaml</c>).</summary>
    public bool SkipFolderPermissionsCheck { get; init; }

    /// <summary>The instance id, made at the first start and kept in <c>server.yaml</c>; every console token names it, and so does the proxy's suite certificate.</summary>
    public string InstanceId() => ServerIdentity.InstanceId(ServerYaml, Service.DataFolder, $"{Service.Program} server");
}

/// <summary>
/// The proxy's host. Two listeners, on two ports of the program's block, both presenting the proxy's suite certificate once it joined a console (a
/// self-signed one before):
/// <list type="bullet">
/// <item>the management API, which only the console calls, from its own suite certificate and with its token: <c>/health</c>, <c>/version</c>, the join's
/// callback, the suite trust calls, <c>/api/v1/status</c>, the sources (<see cref="ProxySourcesApi"/>), the audit, and the detail of a failure by its id
/// (the operation <c>failure show</c>);</item>
/// <item>the Flight listener of <c>DbDataKit.OdbcProxy</c>, which the services read through: each call presents the caller's suite certificate, and the
/// console's policy decides which groups read which source (<see cref="OdbcProxyAccess"/>).</item>
/// </list>
/// The proxy keeps no state database: its suite certificate and the policy are in <c>trust/</c>, its sources under <c>sources/</c> with their logins in its
/// secret store, and its audit in <c>audit.log</c>.
/// Design: docs/odbc-proxy.md#the-proxy-as-a-windows-service
/// </summary>
public static class ProxyServer
{
    /// <summary>
    /// The certificate both listeners present, made at the first start in the data folder (<c>tls.pfx</c>, which only the identities below may read).
    /// Its password is in the proxy's own encrypted secret store (<see cref="ProxySecretStore"/>) under <see cref="DbDataKit.Secrets.CertificateSecrets.Server"/>.
    /// It is served only until the proxy joins a console, and the proxy renews it itself.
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
        var instanceId = settings.InstanceId();
        // before the join both listeners present the self-signed certificate, which the proxy renews itself
        var management = Manage(settings.Service, settings.Directory, certificate, log);
        // its suite certificate, renewed from the console it joined, and the policy the console publishes: what both listeners present and decide by
        var trust = SuiteTrustServices.Folder(settings.Directory, new ProxySecretStore(settings.Service, settings.Directory).Open);
        var access = new OdbcProxyAccess(trust);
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
            // the proxy's log in its data folder, which keeps the detail of each failure of a source it read for a caller, by its id
            host.LogFolder = settings.Directory;
            host.Logs = DbDataKit.Logs.LogSettings.Load(settings.ServerYaml);
        });
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.AddServerHeader = false;
            foreach (var each in settings.Listen) o.Listen(ListenPorts.AddressOf(each), each.Port, listen => listen.UseSuiteHttps(trust, management.Served));
        });
        builder.Services.AddSingleton<IHostedService>(sp => new ManagementCertificateUpkeep(management, () => true,
            sp.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataOdbcProxy.Certificate")));
        // the joins this proxy is waiting on, which the console's callback confirms during the join step of its start
        builder.Services.AddSingleton<PendingJoins>();
        // the suite certificate's renewal and the policy's refresh; its links' health for Monitoring
        builder.Services.AddSuiteTrust(trust);
        builder.Services.AddSingleton<IHostedService>(sp => new FlightListener(settings.FlightListen, new SuiteListener(trust, () => management.Served.Current), access, sources, audit,
            sp.GetRequiredService<DbDataKit.Failures.IFailureDetails>(), log));

        // the token of the call an operation's audit entry names
        builder.Services.AddHttpContextAccessor();

        var app = builder.Build();
        app.UseManagementApiVersion();
        app.UseDbDataPipeline();
        app.MapDbDataEndpoints();
        app.MapJoinCallback(app.Services.GetRequiredService<PendingJoins>());
        // the console's token, checked by the key the policy carries, only from the console's own suite certificate
        var tokens = new ConsoleTokenValidator(instanceId, new PolicyConsoles(trust), new MemoryReplayCache());
        app.UseManagementAuthentication(tokens, refused => log($"A call was refused ({refused.Failure}): {refused.Detail}"), suite: new SuiteAccess(trust));
        app.MapSuiteTrust(app.Services.GetRequiredService<SuiteTrustService>());
        app.MapGet("/api/v1/certificate", (HttpContext context) =>
            context.ManagementTokenOrNull() is { } token && ManagementAuthorization.Authorize(token, ServerRole.Viewer).Allowed
                ? Results.Json(CertificateDescription.DescribeServed(trust, management.Current, DateTimeOffset.UtcNow))
                : Results.StatusCode(StatusCodes.Status403Forbidden));
        app.MapProxySources(sources, audit);
        // the operations on the proxy's failures and log, for an administrator of the proxy: failure show (a source's failure the Flight listener kept, a request's), log search and
        // the levels set while it runs, which the console offers to agents as failure_show_on_<proxy> and the others; each call is recorded in audit.log as the person's, and
        // failure show has its route for the screens
        var failureOperations = new DbDataKit.Web.FailureOperations(app.Services.GetRequiredService<DbDataKit.Failures.IFailureDetails>());
        var pipeline = new DbDataKit.Operations.OperationPipeline(new DbDataKit.Operations.OperationPipelineOptions { Audit = audit.Operations(app.Services.GetRequiredService<IHttpContextAccessor>()) });
        app.MapServerOperations(new DbDataKit.Operations.OperationCatalog([.. failureOperations.All]), pipeline);
        failureOperations.MapFailureRoute(app, pipeline, ServerOperations.CallerOf);
        // what the console needs to tell callers about the proxy: the Flight listener's port and the proxy's suite name, which callers check
        app.MapGet("/api/v1/status", (HttpContext context) =>
        {
            if (!(context.ManagementTokenOrNull() is { } token && ManagementAuthorization.Authorize(token, ServerRole.Viewer).Allowed)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            return Results.Json(new Dictionary<string, object?>
            {
                ["product"] = settings.Service.Program,
                ["version"] = ProxyProgram.Version,
                ["instance"] = instanceId,
                ["bits"] = Environment.Is64BitProcess ? 64 : 32,
                ["flight"] = new Dictionary<string, object?> { ["port"] = settings.FlightListen.Port },
                ["peer"] = OwnPeer(trust),
                ["protocol"] = OdbcProxyProtocol.Version,
            });
        });
        return app;
    }

    /// <summary>
    /// The join step of the start: joins the console a <c>join-request.yaml</c> in the data folder names, while the management API listens, so it
    /// answers the console's callback. The join hands the proxy its suite certificate; the policy the console publishes then decides who reads.
    /// </summary>
    public static async Task JoinAsync(WebApplication app, ProxySettings settings, X509Certificate2 certificate, CancellationToken ct)
    {
        try
        {
            await ServerJoin.RunAsync(settings.Directory,
                () => new JoiningServer(JoinProduct(settings.Service), settings.InstanceId(), JoinName(settings.Service, Dns.GetHostName()), ServerJoin.AddressFor(settings.Listen[0]),
                    DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(certificate), ConsoleSigningKey.Generate(), Listeners: JoinListeners(settings)),
                app.Services.GetRequiredService<PendingJoins>(), app.Services.GetRequiredService<SuiteTrustService>().Folder, ct);
        }
        catch (ServerJoinException ex) { throw StartupStepException.JoinFailed(ex.Console, ex.Answer, ex.Message, ex); }
    }

    /// <summary>
    /// The name the console lists the proxy under, which a connection names it by: the machine's name for the 64-bit program, the machine's name and
    /// <c>-x32</c> for the 32-bit one, so the two programs of one machine have names of their own.
    /// </summary>
    public static string JoinName(SuiteService service, string machine)
    {
        ArgumentNullException.ThrowIfNull(service);
        return service == SuiteServices.OdbcProxy32 ? machine + "-x32" : machine;
    }

    /// <summary>
    /// The listeners the join tells the console of: the Flight listener (<see cref="ProxyProgram.FlightKey"/>), whose port the console publishes with the
    /// proxy's name, so the services that read through the proxy find it.
    /// </summary>
    public static IReadOnlyDictionary<string, string[]> JoinListeners(ProxySettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new Dictionary<string, string[]> { [ProxyProgram.FlightKey] = [settings.FlightListen.GetLeftPart(UriPartial.Authority)] };
    }

    /// <summary>The product a join token names for this program, the console's word for it: its folder name, <c>proxy-x64</c> or <c>proxy-x32</c>.</summary>
    public static string JoinProduct(SuiteService service) => service.DataFolder;

    private static string? OwnPeer(DbDataKit.Trust.SuiteTrustFolder trust)
    {
        using var own = trust.Certificate();
        return own is null ? null : DbDataKit.Trust.SuiteCertificates.NameOf(own)?.ToString();
    }

    /// <summary>The Flight listener, started and stopped with the management API's host so the service manager sees one service.</summary>
    private sealed class FlightListener(Uri listen, SuiteListener suite, OdbcProxyAccess access, ProxySources sources, ProxyAudit audit, DbDataKit.Failures.IFailureDetails failures, Action<string> log) : IHostedService, IAsyncDisposable
    {
        private WebApplication? _app;

        public async Task StartAsync(CancellationToken cancellationToken)
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.Logging.AddProvider(new LineLoggerProvider(log));
            // the listener's log passes through the process's redactor like the service's own: a failure's entry holds the driver's whole exception
            DbDataKit.Hosting.RedactedLogging.Add(builder.Services, DbDataKit.Secrets.Redactor.Process);
            builder.WebHost.ConfigureKestrel(k => OdbcProxyListener.Listen(k, listen.Port, suite, ListenPorts.AddressOf(listen)));
            // the sources the console published, read from the data folder on each call; a source no console published is refused as unknown-source
            builder.Services.AddOdbcProxy(access, sources, new OdbcProxyServerOptions { Audit = audit, Ssas = new DbDataKit.Semantic.Ssas.AdomdSsasRunner(), Failures = failures });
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
