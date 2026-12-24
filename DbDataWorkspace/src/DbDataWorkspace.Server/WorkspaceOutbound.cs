using DbDataKit.Outbound;
using DbDataKit.Web.Trust;

namespace DbDataWorkspace.Server;

/// <summary>
/// The Workspace server's outbound list, the line <c>outbound:</c> of its <c>workspace.yaml</c> (<see cref="WorkspaceConfig"/>, <see cref="GroupOutboundList"/>), which names the package sources and the projects' git remotes. The server registers one
/// <see cref="OutboundGate"/> for the code of its own process; a destination that is not listed is refused before anything connects, and the refusal is written to the management audit.
/// Every NuGet restore of the process goes through it (operation <c>nuget.restore</c>): an integration's build, a Sync draft's libraries and drivers, the libraries of a Sync package. A program the server starts (Bun) opens its own
/// connections, which the gate does not see.
/// </summary>
public static class WorkspaceOutbound
{
    /// <summary>The service a refusal names.</summary>
    public const string Service = "workspace";

    /// <summary>The audit command of a refusal.</summary>
    public const string AuditCommand = DbDataKit.State.Api.ManagementOutboundAudit.Command;

    /// <summary>Where an administrator edits the list, for a refusal of an <c>outbound:</c> line left in <c>server.yaml</c>.</summary>
    public const string WhereEdited = "on the Workspace's page of projects in the console, or with `dbdatakit-workspace outbound set`";
}
