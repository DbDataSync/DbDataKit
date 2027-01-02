using DbDataKit.Operations;
using DbDataKit.Web.Auth;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server;

/// <summary>
/// The console's operations, area by area: what a person does on the console's screens and an agent may do as that person. Each area's controller calls its operations through the
/// <see cref="OperationPipeline"/>, and the console's golden list of tools (<c>golden/mcp-tools.txt</c> in its tests) lists every one, writes included.
/// </summary>
public static class ConsoleOperations
{
    /// <summary>Every operation of the console, in the order of the golden list: users and invitations first, then the servers and their join tokens, then the zones of the trust policy, then the install's channels list, then the knowledge projects' checks, then the releases, then the deploys of builds and their runs, then the connections of outside systems, then delivery (channels, the outbox, alerts and subscriptions), then the console's outbound list, then the vault's audit log, then the detail of one of the console's own failures, then where an agent's step that waits for its person stands, then the identity home.</summary>
    public static IReadOnlyList<Operation> All(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        return Of(services.GetRequiredService<UserOperations>(), services.GetRequiredService<ServerAreaOperations>(), services.GetRequiredService<ZoneOperations>(), services.GetRequiredService<ConsoleChannelOperations>(), services.GetRequiredService<ConsoleBackupSetOperations>(), services.GetRequiredService<KnowledgeOperations>(), services.GetRequiredService<ReleaseOperations>(), services.GetRequiredService<DeployOperations>(),
            services.GetRequiredService<ConnectionOperations>(), services.GetRequiredService<DeliveryOperations>(), services.GetRequiredService<ConsoleOutboundOperations>(), services.GetRequiredService<ConsoleVaultAuditOperations>(), services.GetRequiredService<DbDataKit.Web.FailureOperations>(), services.GetRequiredService<ConsoleMcp>(), services.GetRequiredService<ConsoleIdentityHomeOperations>());
    }

    /// <summary>
    /// The same operations as <see cref="All"/>, in the same order, for describing them with no console running: their names, summaries, schemas and traits, which is what an agent is given of a tool.
    /// The console's command line counts them in an agent's fixed part as the running console does (<c>dbdatakit-console knowledge check</c>). They hold none of the console's services, so none of them may be
    /// run; a handler called anyway fails.
    /// </summary>
    public static IReadOnlyList<Operation> Described() =>
        Of(new UserOperations(null!, null!, null!, null!), new ServerAreaOperations(null!, null!, null!, null!, null!), new ZoneOperations(null!, null!, null!), new ConsoleChannelOperations(null), new ConsoleBackupSetOperations(null), new KnowledgeOperations(null!, null!), new ReleaseOperations(null!, null!), new DeployOperations(null!, null!, null!),
            new ConnectionOperations(null!, null!), new DeliveryOperations(null!), new ConsoleOutboundOperations(null), new ConsoleVaultAuditOperations(null), new DbDataKit.Web.FailureOperations(null!), new ConsoleMcp(null!, null!, null!, null!, null!, null!, null!), new ConsoleIdentityHomeOperations(null));

    private static List<Operation> Of(UserOperations users, ServerAreaOperations servers, ZoneOperations zones, ConsoleChannelOperations channels, ConsoleBackupSetOperations backups, KnowledgeOperations knowledge, ReleaseOperations releases, DeployOperations deploys, ConnectionOperations connections, DeliveryOperations delivery, ConsoleOutboundOperations outbound, ConsoleVaultAuditOperations audit, DbDataKit.Web.FailureOperations failures, ConsoleMcp mcp, ConsoleIdentityHomeOperations identity) =>
        [.. users.All, .. servers.All, .. zones.All, .. channels.All, .. backups.All, .. knowledge.All, .. releases.All, .. deploys.All, .. connections.All, .. delivery.All, .. outbound.All, .. audit.All, .. failures.All, mcp.Status, .. identity.All];
}
