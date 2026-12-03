using DbDataKit.Operations;
using DbDataKit.Web.Trust;

namespace DbDataGateway.Server.Management;

/// <summary>
/// The record of an operation's call that came through the management API's own routes (the identity home's screens), in the Gateway's audit and in the shape of its other entries: who the caller is
/// (the person and console the token names, or the local channel's user), the operation as <c>group.create</c>, its target and how it ended (<c>ok</c>, or the kind of refusal and its sentence).
/// Design: docs/agent-tools.md#the-identity-homes-tools
/// </summary>
public sealed class GatewayOperationAudit(IAuditLog audit, ManagementCaller caller) : IOperationAudit
{
    public void Record(OperationAuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var outcome = entry.Outcome == OperationAuditOutcomes.Ran ? "ok" : entry.Message is { } message ? $"{entry.Outcome}: {message}" : entry.Outcome;
        audit.Append(caller.Audit(entry.Operation.Replace(' ', '.'), entry.Target, outcome, entry.At) with { Detail = entry.Details.Count == 0 ? null : string.Join("; ", entry.Details) });
    }
}
