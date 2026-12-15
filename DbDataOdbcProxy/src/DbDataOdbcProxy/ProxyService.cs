using DbDataKit.Cli;
using DbDataKit.Hosting.Cli;
using DbDataKit.Hosting.Startup;
using DbDataKit.Hosting.WindowsService;
using DbDataKit.Security.Acl;

namespace DbDataOdbcProxy;

/// <summary>What the service verbs act on. Tests substitute fakes; <see cref="Real"/> is the machine.</summary>
public sealed class ProxyServiceEnvironment
{
    public required SuiteService Service { get; init; }
    public required IServiceControlManager Scm { get; init; }
    public required IAclService Acl { get; init; }
    public required IElevationChecker Elevation { get; init; }

    /// <summary>The executable the service will run: the one the command was started from.</summary>
    public required string BinaryPath { get; init; }

    /// <summary>The data folder when <c>--data-dir</c> is not given.</summary>
    public required string DefaultDataDirectory { get; init; }

    /// <summary>Maps the service account to the SIDs the folder ACLs are written for.</summary>
    public Func<ServiceAccount, IPrincipalResolver> PrincipalResolver { get; init; } = account => new WindowsPrincipalResolver(account);

    public static ProxyServiceEnvironment Real(SuiteService service) => new()
    {
        Service = service,
        Scm = OperatingSystem.IsWindows() ? new WindowsServiceControlManager() : new InMemoryServiceControlManager(),
        Acl = new FileSystemAclService(),
        Elevation = new ElevationDetector(),
        BinaryPath = Environment.ProcessPath ?? "",
        DefaultDataDirectory = ProxyProgram.DefaultFolder(service),
    };
}

/// <summary>
/// <c>dbdatakit-proxy-x64 service install|uninstall|status|start|stop|restart|check</c> (and the same for <c>dbdatakit-proxy-x32</c>): the
/// registration every server of the suite gets. The service runs <c>server run --repo &lt;data folder&gt;</c> as its virtual account
/// (<c>NT SERVICE\DbDataOdbcProxy64</c> or <c>NT SERVICE\DbDataOdbcProxy32</c>), writes to the Application event log under its program's name, and
/// keeps everything it writes in its data folder, which only administrators and the service can reach.
/// Design: docs/odbc-proxy.md#the-proxy-as-a-windows-service
/// </summary>
public static class ProxyService
{
    public static Noun Noun(ProxyServiceEnvironment env) =>
        HostingNouns.Service(new ServiceCommand(Context(env), env.Scm, env.Acl, env.Elevation, null, true));

    /// <summary>The proxy's registration, as the suite's registrations are made (<see cref="SuiteServiceRegistration"/>).</summary>
    public static ServiceCommandContext Context(ProxyServiceEnvironment env) =>
        SuiteServiceRegistration.Context(env.Service, env.BinaryPath, env.DefaultDataDirectory, env.PrincipalResolver, ProxyProgram.Version);
}
