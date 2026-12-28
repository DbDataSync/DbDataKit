using DbDataKit.Outbound;
using DbDataKit.Web.Trust;

namespace DbDataKit.State.Api;

/// <summary>
/// Writes a server's outbound refusals to its management audit, as the server itself: the command <c>outbound.refused</c>, the destination (host and port) as the target and the
/// operation in the outcome. The path, the query and the login of the address are never in it; a connection whose secret names another address than the one stored with it has the stored
/// one in the detail.
/// </summary>
/// <param name="log">The server's management audit.</param>
/// <param name="server">What the entry calls the server (<c>the Gateway</c>).</param>
/// <param name="product">The server's product name, the entry's user.</param>
public sealed class ManagementOutboundAudit(IAuditLog log, string server, string product) : IOutboundAudit
{
    /// <summary>The audit command of a refusal.</summary>
    public const string Command = StateOutboundAudit.Verb;

    public void Refused(OutboundRefusal refusal) =>
        log.Append(new AuditEntry(refusal.At, StateAuditLog.ServerItself, server, product, null, false, Command,
            new OutboundDestination(refusal.Host, refusal.Port).ToString(), "refused: " + refusal.Operation, "", refusal.Stored is null ? null : $"stored {refusal.Stored}"));
}
