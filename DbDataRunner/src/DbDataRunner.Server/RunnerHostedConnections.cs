using DbDataKit.Outbound;
using DbDataKit.Runner.Connections;
using DbDataKit.Runner.Connectors;
using DbDataKit.Runner.Protocol.Server;
using DbDataKit.Secrets;
using DbDataKit.State;
using Microsoft.Extensions.Logging;

namespace DbDataRunner.Server;

/// <summary>
/// The Runner's connector runtime (<see cref="RunnerConnectorRuntime"/>): a task's slot typed as a connection API is opened here with the login the runner holds, every call is checked against the slot's binding and the group's
/// outbound list (the same gate as the server's own connections), and every call and refusal is written to the runner's audit as <c>connection.&lt;operation&gt;</c>.
/// </summary>
public static class RunnerHostedConnections
{
    public static Func<IConnectionCatalog, ISecretResolver, ISlotResolver, IConnectorRuntime> Create(OutboundGate outbound, AuditLog audit, ILogger log) =>
        (catalog, secrets, slots) => new RunnerConnectorRuntime(catalog, secrets, slots, new ConnectorRuntimeOptions
        {
            Outbound = outbound,
            Audit = new StateHostedCallAudit(audit),
            Log = log,
        });
}
