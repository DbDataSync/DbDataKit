using DbDataKit.Hosting.Startup;
using DbDataKit.Hosting.WindowsService;
using DbDataKit.Security.Acl;

namespace DbDataKit.Hosting.Cli;

/// <summary>
/// How a program of the suite that runs as a Windows service of its own is registered with the service manager: its command line, start mode,
/// failure actions and the folders it is given. The ODBC proxy's programs are those programs; the four services run in containers under the host
/// service and are never registered. The proxy's <c>service install</c> takes its registration from here.
/// Design: docs/odbc-proxy.md#the-proxy-as-a-windows-service
/// </summary>
public static class SuiteServiceRegistration
{
    /// <summary>
    /// The shared service command's inputs for <paramref name="service"/>, run from <paramref name="binaryPath"/> on the data folder
    /// <paramref name="dataFolder"/>, which the service is given on its command line (<c>server run --repo &lt;folder&gt;</c>).
    /// <paramref name="name"/> is the Windows service's name, the table's (<see cref="SuiteService.WindowsName"/>) when null.
    /// </summary>
    public static ServiceCommandContext Context(SuiteService service, string binaryPath, string dataFolder, Func<ServiceAccount, IPrincipalResolver> principals,
        string? version = null, string? name = null)
    {
        var serviceName = name ?? service.WindowsName;
        var installDirectory = Path.GetDirectoryName(binaryPath) ?? binaryPath;
        var admin = new AclRule(LayoutPrincipal.Administrators, AccessRights.Full);
        var system = new AclRule(LayoutPrincipal.System, AccessRights.Full);
        AclRule Svc(AccessRights r) => new(LayoutPrincipal.ServiceAccount, r);
        var (binaries, data) = Purposes(service);

        var layout = DirectoryLayout.Create(serviceName,
        [
            new LayoutEntry(LayoutRole.InstallRoot, installDirectory, new AclSpec(false, [admin, system, Svc(AccessRights.ReadExecute)]), binaries),
            // the install makes only this folder, owned by the Administrators group; the service creates everything inside it at its first start
            // Design: docs/odbc-proxy.md#the-proxy-as-a-windows-service
            new LayoutEntry(LayoutRole.Data, dataFolder, new AclSpec(true, [admin, system, Svc(AccessRights.Modify)], LayoutPrincipal.Administrators), data),
        ]);

        return new ServiceCommandContext
        {
            ServiceName = serviceName,
            DisplayName = service.DisplayName,
            Description = service.Description,
            BinaryPath = binaryPath,
            Version = version,
            // the .NET host writes to the Application log under its program's name, which the install registers as a source
            EventLogSource = service.Program,
            // the service runs the server, with its folder named so it does not depend on the account's profile
            Arguments = ["server", "run", "--repo", dataFolder],
            Layout = layout,
            PrincipalResolver = principals,
            // start at boot (not delayed); restart after a crash after 5s, 5s, then 60s; reset after a day
            StartMode = ServiceStartMode.Automatic,
            Failure = new FailurePolicy([TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(60)], TimeSpan.FromDays(1)),
            DataDirectoryArgument = path => ["--repo", path],
            StartupService = service,
        };
    }

    // what the service install's plan says each folder is for
    private static (string Binaries, string Data) Purposes(SuiteService service) => service.Program switch
    {
        "dbdatakit-proxy-x64" or "dbdatakit-proxy-x32" => ("Binaries; the service can read and run them but not change them.",
            "Settings, paired consoles, the certificate and its protected password; Users have no access."),
        _ => throw new ArgumentException($"'{service.Program}' is not registered as a Windows service of its own: the suite's services run in containers under the host service.", nameof(service)),
    };
}
