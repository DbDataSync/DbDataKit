using System.Text.Json;
using DbDataKit.Operations;
using DbDataKit.State;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Server;

/// <summary>
/// Writes the console's operation calls into the install's audit, one entry each: the operation as the verb (<c>user.update</c>), the person, how the call came (an MCP client, the built-in agent, the
/// command line, a person's click on a screen, with the client or model provider), how it ended, and the target the operation names (<see cref="OperationAuditEntry.Target"/>) as the entry's target.
/// Nothing else of the input. The console's audit trail leaves out the routes that call an operation (<see cref="ConsoleAuditTrail"/>), so a person's click is one entry, in this shape. Which calls
/// reach here is the pipeline's rule: every agent's call, and a person's unless the operation only reads definitions. A failure to write is logged and never fails the call, as for the trail. The sentence the caller read is left out too: a handler's refusal may repeat a value the input gave. A step that waits in the person's inbox
/// is left out until it runs.
/// </summary>
public sealed class ConsoleOperationAudit(AuditLog audit, ILogger<ConsoleOperationAudit> logger) : IOperationAudit
{
    public void Record(OperationAuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        // a step put in the person's inbox has not happened: the agents' record says it was asked, and the call that runs it after the person's yes is the entry here
        if (entry.Outcome == OperationErrorKinds.Pending) return;
        var verb = VerbOf(entry.Operation);
        try { audit.Record(EventOf(entry)); }
        catch (Exception ex)
        {
            // recovery: the operation ran; only its audit entry is missing
            logger.LogWarning(ex, "The console could not record {Verb} in the audit", verb);
        }
    }

    /// <summary>The audit entry for one call: what <see cref="Record"/> writes.</summary>
    public static AuditEvent EventOf(OperationAuditEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var detail = new Dictionary<string, object?> { ["caller"] = entry.Caller.Describe(), ["outcome"] = entry.Outcome };
        if (entry.Rule is not null) detail["rule"] = entry.Rule;
        if (entry.Approval is not null) detail["approval"] = entry.Approval;
        // the target is the first object the operation's needs name; the others, and the input that names what it acted on, are here
        if (entry.Details.Count > 0) detail["details"] = entry.Details;
        var noun = entry.Operation.Split(' ')[0];
        return new AuditEvent("person", entry.Caller.Person, VerbOf(entry.Operation), OutcomeOf(entry.Outcome),
            ViaKind: entry.Caller.Connection switch
            {
                OperationConnection.McpClient => "mcp_client",
                OperationConnection.EmbeddedAgent => "agent",
                OperationConnection.CommandLine => "command",
                _ => "console",
            },
            ViaId: entry.Caller.Via,
            TargetKind: entry.Target is null ? null : entry.Objects.Count > 0 ? entry.Objects[0].Kind : noun.Replace('-', '_'),
            TargetId: entry.Target is { Length: > 300 } target ? target[..300] : entry.Target,
            Detail: JsonSerializer.Serialize(detail));
    }

    /// <summary><c>user credential-remove</c> as the audit's verb: <c>user.credential_remove</c>.</summary>
    public static string VerbOf(string operation) => string.Join('.', operation.Split(' ').Select(w => w.Replace('-', '_')));

    private static string OutcomeOf(string outcome) => outcome switch
    {
        OperationAuditOutcomes.Ran => AuditEvent.Ok,
        OperationErrorKinds.Failed or OperationAuditOutcomes.Fault => AuditEvent.Failed,
        _ => AuditEvent.Refused,
    };
}
