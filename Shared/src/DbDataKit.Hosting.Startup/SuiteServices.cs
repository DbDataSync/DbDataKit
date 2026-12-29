namespace DbDataKit.Hosting.Startup;

/// <summary>
/// One service of the suite, as the install, the service manager and the startup sequence name it.
/// </summary>
/// <param name="Product">The service's product id (<c>dbdatakit-gateway</c>): what the server reports on <c>/version</c> and joins the console with. It is
/// the program's name, so a person meets one name for the program, the server the console lists and the package they install.</param>
/// <param name="Program">The service's program in lower case (<c>dbdatakit-gateway</c>): what a person types, its file without <c>.exe</c>, the systemd
/// unit, the Linux system user, the folder of its logs and the name in <c>startup-failure-&lt;program&gt;.txt</c>. It is also the release name: the
/// <c>product</c> of its <c>dist.json</c>, the release tag <c>dbdatakit-gateway/v&lt;version&gt;</c>, the zips, the image and the install folder
/// (<c>/opt/dbdatakit-gateway</c>, <c>%ProgramFiles%\dbdatakit-gateway</c>).</param>
/// <param name="WindowsName">The Windows service (<c>DbDataGateway</c>); the service runs as <c>NT SERVICE\&lt;WindowsName&gt;</c>.</param>
/// <param name="Description">The description the service manager shows.</param>
/// <param name="DataFolder">The service's folder under the data root (<c>gateway</c> in <c>C:\ProgramData\DbDataKit\gateway</c>).</param>
/// <param name="StartOrder">The order a machine that runs several services starts them in: the console first, since the others join it.</param>
public sealed record SuiteService(string Product, string Program, string WindowsName, string Description, string DataFolder, int StartOrder)
{
    /// <summary>The name the service manager lists the Windows service under: the service's own name (<c>DbDataGateway</c>).</summary>
    public string DisplayName => WindowsName;

    /// <summary>What a person calls the service in a sentence: <c>console</c>, <c>Gateway</c>, <c>Runner</c>, <c>Workspace</c>.</summary>
    public string Word => SuiteServices.WordOf(this);

    /// <summary>The service's short name, its program without <c>dbdatakit-</c>: <c>runner</c>. The host service names its container, its host folder and its entry in <c>host.yaml</c> by it.</summary>
    public string ShortName => Program.StartsWith("dbdatakit-", StringComparison.Ordinal) ? Program["dbdatakit-".Length..] : Program;

    /// <summary>The Windows account the service runs as: <c>NT SERVICE\DbDataGateway</c>.</summary>
    public string WindowsAccount => $@"NT SERVICE\{WindowsName}";

    /// <summary>The Linux system user the service runs as, in the group <see cref="SuiteServices.LinuxGroup"/>.</summary>
    public string LinuxUser => Program;

    /// <summary>The account the service runs as on this operating system.</summary>
    public string Account => OperatingSystem.IsWindows() ? WindowsAccount : LinuxUser;

    /// <summary>The name of the file a start of this service leaves: <c>startup-failure-dbdatakit-gateway.txt</c>.</summary>
    public string FailureFileName => $"startup-failure-{Program}.txt";

    /// <summary>The service's own folder of logs under the shared logs folder: <c>dbdatakit-gateway</c>.</summary>
    public string LogFolder => Program;

    /// <summary>
    /// The failure file of this service under the logs folder <paramref name="logsRoot"/>. On Windows it is in the shared folder
    /// (<c>C:\ProgramData\DbDataKit\logs\startup-failure-dbdatakit-gateway.txt</c>); on Linux and macOS in the service's own folder, which systemd makes for
    /// the service's user (<c>/var/log/dbdatakit/dbdatakit-gateway/startup-failure-dbdatakit-gateway.txt</c>), since only root can create a file in
    /// <c>/var/log/dbdatakit</c>.
    /// Design: docs/install.md#logs-and-the-startup-failure-file
    /// </summary>
    public string FailureFileIn(string logsRoot) =>
        OperatingSystem.IsWindows() ? Path.Combine(logsRoot, FailureFileName) : Path.Combine(logsRoot, LogFolder, FailureFileName);

    /// <summary>
    /// The service's settings file, relative to its data folder: <c>settings.yaml</c> for the console, <c>config/server.yaml</c> for the Gateway,
    /// <c>server.yaml</c> for the Runner and the Workspace.
    /// </summary>
    public string SettingsFile => Program switch
    {
        "dbdatakit-console" => "settings.yaml",
        "dbdatakit-gateway" => Path.Combine("config", "server.yaml"),
        _ => "server.yaml",
    };

    /// <summary>The service's sub-block of the suite's ports (<see cref="SuiteServices.SuitePorts"/>): the Runner's is 7840 to 7859.</summary>
    public PortRange Ports => SuiteServices.PortsOf(this);
}

/// <summary>
/// The four services of the suite, and the ODBC proxy's two programs: the one place a service's name, account, description and folders are spelled. Each server's <c>service install</c>
/// (the Windows service and the systemd unit), the startup sequence and <c>dist/dist.py</c> (the products' installers and the suite's Scoop manifest, through
/// <c>dist/suite_services.py</c>, which reads this file) take them from here.
/// Design: docs/install.md#one-startup-sequence
/// </summary>
public static class SuiteServices
{
    /// <summary>The Linux group every service's user is in; it owns the shared logs folder.</summary>
    public const string LinuxGroup = "dbdatakit";

    public static SuiteService Console { get; } = new("dbdatakit-console", "dbdatakit-console", "DbDataKit",
        "DbDataKit console: sign-in, users and management of the Gateway, Runner and Workspace servers.", "server", 1);

    public static SuiteService Gateway { get; } = new("dbdatakit-gateway", "dbdatakit-gateway", "DbDataGateway",
        "DbDataKit gateway: serves data, semantic models, master data, apps, dashboards and reports to people, applications and agents.", "gateway", 2);

    public static SuiteService Runner { get; } = new("dbdatakit-runner", "dbdatakit-runner", "DbDataRunner",
        "DbDataKit runner: runs published tasks (data loads, replication, deployments and quality checks) on schedule or on demand.", "runner", 3);

    public static SuiteService Workspace { get; } = new("dbdatakit-workspace", "dbdatakit-workspace", "DbDataWorkspace",
        "DbDataKit workspace: where people and agents author, test and publish apps, data models, replications and master data.", "workspace", 4);

    /// <summary>
    /// The ODBC proxy's 64-bit program, a Windows service on a machine of its own (not a member of <see cref="All"/>): it reads data sources through
    /// that machine's 64-bit ODBC drivers for the services, which run in Linux containers.
    /// Design: docs/odbc-proxy.md#the-proxy-as-a-windows-service
    /// </summary>
    public static SuiteService OdbcProxy64 { get; } = new("dbdatakit-proxy-x64", "dbdatakit-proxy-x64", "DbDataOdbcProxy64",
        "DbDataKit ODBC proxy (64-bit): reads data sources through this machine's 64-bit ODBC drivers for the services of the console it joined.", "proxy-x64", 5);

    /// <summary>The ODBC proxy's 32-bit program: the same code as <see cref="OdbcProxy64"/>, built for x86, for the drivers that exist only as 32-bit libraries.</summary>
    public static SuiteService OdbcProxy32 { get; } = new("dbdatakit-proxy-x32", "dbdatakit-proxy-x32", "DbDataOdbcProxy32",
        "DbDataKit ODBC proxy (32-bit): reads data sources through this machine's 32-bit ODBC drivers for the services of the console it joined.", "proxy-x32", 6);

    /// <summary>
    /// The ports of the suite, 7800 to 7899: outside Windows' default ports (80, 443, 135, 445, 3389, 5040, 5357, 5985, 5986, 7680, 47001, the dynamic
    /// range 49152 to 65535) and common developer ports. Each service listens on a port of its own sub-block below; 7890 to 7899 are spare.
    /// <c>scripts/check_default_ports.py</c> reads these declarations and checks that the sub-blocks lie in the range and do not overlap.
    /// Design: docs/install.md#ports
    /// </summary>
    public static PortRange SuitePorts { get; } = new(7800, 7899);

    /// <summary>The console's ports.</summary>
    public static PortRange ConsolePorts { get; } = new(7800, 7819);

    /// <summary>
    /// The port of the console's listener for peers, where servers and machines join and renew their suite certificates: the third of the console's
    /// ports, beside its web address.
    /// Design: docs/suite-trust.md#the-consoles-listener-for-trusted-suite-peers
    /// </summary>
    public static int ConsolePeersPort => ConsolePorts.Start + 2;

    /// <summary>The Gateway's ports.</summary>
    public static PortRange GatewayPorts { get; } = new(7820, 7839);

    /// <summary>The Runner's ports.</summary>
    public static PortRange RunnerPorts { get; } = new(7840, 7859);

    /// <summary>The Workspace's ports.</summary>
    public static PortRange WorkspacePorts { get; } = new(7860, 7879);

    /// <summary>The 64-bit ODBC proxy's ports: its management API on the first free one, its Flight listener on the next.</summary>
    public static PortRange OdbcProxy64Ports { get; } = new(7880, 7884);

    /// <summary>The 32-bit ODBC proxy's ports, so both proxies run on one machine.</summary>
    public static PortRange OdbcProxy32Ports { get; } = new(7885, 7889);

    /// <summary>The ports no service uses yet.</summary>
    public static PortRange SparePorts { get; } = new(7890, 7899);

    /// <summary>The sub-block of <paramref name="service"/>.</summary>
    public static PortRange PortsOf(SuiteService service) => service.Program switch
    {
        "dbdatakit-console" => ConsolePorts,
        "dbdatakit-gateway" => GatewayPorts,
        "dbdatakit-runner" => RunnerPorts,
        "dbdatakit-workspace" => WorkspacePorts,
        "dbdatakit-proxy-x64" => OdbcProxy64Ports,
        "dbdatakit-proxy-x32" => OdbcProxy32Ports,
        _ => throw new ArgumentException($"'{service.Program}' is not a service of the suite.", nameof(service)),
    };

    /// <summary>What a person calls <paramref name="service"/> in a sentence: the console in lower case, as the docs write it, the others by name.</summary>
    public static string WordOf(SuiteService service) => service.Program switch
    {
        "dbdatakit-console" => "console",
        "dbdatakit-gateway" => "Gateway",
        "dbdatakit-runner" => "Runner",
        "dbdatakit-workspace" => "Workspace",
        "dbdatakit-proxy-x64" => "ODBC proxy (64-bit)",
        "dbdatakit-proxy-x32" => "ODBC proxy (32-bit)",
        _ => throw new ArgumentException($"'{service.Program}' is not a service of the suite.", nameof(service)),
    };

    /// <summary>The four services in their start order.</summary>
    public static IReadOnlyList<SuiteService> All { get; } = [Console, Gateway, Runner, Workspace];

    /// <summary>The ODBC proxy's two programs, 64-bit first: Windows services installed apart from the four, each joined to a console on another machine.</summary>
    public static IReadOnlyList<SuiteService> OdbcProxies { get; } = [OdbcProxy64, OdbcProxy32];

    /// <summary>The service whose program, product or Windows name is <paramref name="name"/> (any case), or null.</summary>
    public static SuiteService? Find(string name) =>
        All.FirstOrDefault(s => string.Equals(s.Product, name, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(s.Program, name, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(s.WindowsName, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Linux's data root, and where the VM's data disk is mounted.</summary>
    public const string LinuxDataRoot = "/var/lib/dbdatakit";

    /// <summary>The data root of an install: <c>C:\ProgramData\DbDataKit</c> on Windows, <c>/var/lib/dbdatakit</c> elsewhere.</summary>
    public static string MachineDataRoot =>
        OperatingSystem.IsWindows()
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "DbDataKit")
            : LinuxDataRoot;

    /// <summary>The name of a service's folder of startup logs, in its data folder.</summary>
    public const string LogsFolderName = "logs";

    /// <summary>The shared logs folder of an install: <c>C:\ProgramData\DbDataKit\logs</c> on Windows, <c>/var/log/dbdatakit</c> elsewhere.</summary>
    public static string MachineLogsRoot =>
        OperatingSystem.IsWindows() ? Path.Combine(MachineDataRoot, LogsFolderName) : "/var/log/dbdatakit";

    /// <summary>The data folder of a service in an install: <c>C:\ProgramData\DbDataKit\gateway</c>.</summary>
    public static string MachineDataFolder(SuiteService service) => Path.Combine(MachineDataRoot, service.DataFolder);

    /// <summary>
    /// The shared logs folder of a server whose data folder is <paramref name="dataFolder"/>. In an install the data folder is the service's folder under
    /// the data root (<c>C:\ProgramData\DbDataKit\runner</c>), and the logs folder is <c>logs</c> beside it (<c>C:\ProgramData\DbDataKit\logs</c>);
    /// under Linux's data root <c>/var/lib/dbdatakit</c> it is <c>/var/log/dbdatakit</c>. A data folder named otherwise (a run from a terminal on a
    /// folder of its own, a test's folder) keeps its logs inside it, in <c>&lt;data folder&gt;/logs</c>, so such a run never writes to the machine's folder.
    /// Design: docs/install.md#logs-and-the-startup-failure-file
    /// </summary>
    public static string LogsRootFor(SuiteService service, string dataFolder)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(dataFolder));
        if (string.Equals(full, Path.TrimEndingDirectorySeparator(Path.GetFullPath(MachineDataFolder(service))), comparison)) return MachineLogsRoot;
        if (string.Equals(Path.GetFileName(full), service.DataFolder, comparison) && Path.GetDirectoryName(full) is { Length: > 0 } root)
            return Path.Combine(root, LogsFolderName);
        return Path.Combine(full, LogsFolderName);
    }
}
