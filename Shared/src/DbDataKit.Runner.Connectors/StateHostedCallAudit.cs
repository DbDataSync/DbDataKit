using DbDataKit.Connectors.Hosted;
using System.Globalization;
using System.Text.Json;
using DbDataKit.State;

namespace DbDataKit.Runner.Connectors;

/// <summary>Which hosted calls the service's audit log keeps.</summary>
public enum HostedAuditLevel
{
    /// <summary>Every call and every refusal.</summary>
    All,

    /// <summary>Every refusal and failure, and the opening of each connection; the reads and writes that succeed are traced and logged only.</summary>
    OpensAndRefusals,
}

/// <summary>
/// Writes the hosted calls to the service's audit log (<see cref="AuditLog"/>), one entry per call: the verb <c>connection.&lt;operation&gt;</c>, the outcome, the slot's connection as the target, and the run, slot, connection API, what the
/// call named, its failure code, status, bytes, rows and time as its detail. The actor is the run's task.
/// </summary>
public sealed class StateHostedCallAudit(AuditLog log, HostedAuditLevel level = HostedAuditLevel.All) : IHostedCallAudit
{
    public const string VerbPrefix = "connection.";

    public void Record(HostedCall call)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (level == HostedAuditLevel.OpensAndRefusals && call.Outcome == HostedCallOutcome.Succeeded && call.Operation != "open") return;
        var outcome = call.Outcome switch
        {
            HostedCallOutcome.Refused => AuditEvent.Refused,
            HostedCallOutcome.Failed => AuditEvent.Failed,
            _ => AuditEvent.Ok,
        };
        var b = call.Binding;
        log.Record(new AuditEvent("action", $"{b.Task.Package}/{b.Task.Channel}/{b.Task.Task}", VerbPrefix + call.Operation, outcome, ViaKind: "run", ViaId: b.RunId.ToString("D"),
            TargetKind: "connection", TargetId: b.Connection,
            Detail: JsonSerializer.Serialize(new
            {
                slot = b.Slot,
                api = b.Api.ToString(),
                read_only = b.ReadOnly,
                target = call.Target,
                code = call.FailureCode,
                status = call.Status,
                bytes = call.Bytes,
                rows = call.Rows,
                ms = ((long)call.Duration.TotalMilliseconds).ToString(CultureInfo.InvariantCulture),
                reason = call.Detail,
            })));
    }
}
