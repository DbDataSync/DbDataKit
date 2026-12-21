using DbDataKit.Cli;

namespace DbDataKit.Hosting.Cli;

/// <summary>
/// The commands the suite's four services (the console, the Gateway, the Runner and the Workspace) no longer have since they run in containers under
/// the host service: each program refuses them with what replaces them. The host service is the one program of a machine registered with Windows or systemd.
/// Design: docs/host-service.md
/// </summary>
public static class ContainerServiceCommands
{
    /// <summary><c>service install|uninstall|status|start|stop|restart|check|unit</c>, which registered the program as a Windows service or a systemd unit of its own.</summary>
    public static RemovedCommand Service { get; } = new("service",
        "'service' was removed: the suite's services run in containers under the host service (dbdatakit), which is the one service registered with Windows or systemd. "
        + "Install it with install.sh on Linux or 'dbdatakit service install' on Windows (docs/host-service.md); 'dbdatakit status' shows the services it runs.");

    /// <summary>The console's <c>setup single-server</c>, which registered, started and joined every service installed beside the console.</summary>
    public static RemovedCommand SingleServer { get; } = new("setup single-server",
        "'setup single-server' was removed: the host service (dbdatakit) starts the suite's services on one machine and joins them to the console by itself (docs/host-service.md).");

    /// <summary>What every one of the four programs refuses.</summary>
    public static IReadOnlyList<RemovedCommand> All { get; } = [Service];
}
