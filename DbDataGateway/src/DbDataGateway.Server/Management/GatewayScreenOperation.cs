using DbDataKit.Operations;
using DbDataKit.Web.Trust;

namespace DbDataGateway.Server.Management;

/// <summary>
/// A call of one of the Gateway's screens (or of the command line over the local channel) answered by running the operation that does it, as the person, through the pipeline: the route turns the
/// request into the operation's input and checks no role. A call without the role reaches the operation, which refuses it with the same sentence an agent's call gets.
/// Design: docs/agent-tools.md#who-may-run-an-operation
/// </summary>
internal static class GatewayScreenOperation
{
    public static async Task<ManagementResult> RunAsync(Operation operation, System.Text.Json.Nodes.JsonNode? input, ManagementCaller caller, IAuditLog? audit, CancellationToken cancellation)
    {
        if (caller.OperationCaller() is not { } person) return ManagementResult.Problem(401, "Sign in first.");
        var pipeline = new OperationPipeline(new OperationPipelineOptions { Audit = audit is null ? null : new Refusals(new GatewayOperationAudit(audit, caller)) });
        var result = await pipeline.InvokeAsync(operation, person, input, cancellation: cancellation).ConfigureAwait(false);
        if (result.Error is not { } error) return ManagementResult.Ok(result.Output!);
        var answer = error.Answer();
        answer["kind"] = error.Kind;
        return new ManagementResult(error.Kind switch
        {
            OperationErrorKinds.Input => 400,
            OperationErrorKinds.Failed => error.Reason is null ? 400 : OperationEndpoints.StatusOf(error),
            OperationErrorKinds.Caller => 401,
            _ => 403,
        }, answer);
    }

    // the code these operations run records what it did in the audit itself, with what was read or changed, so the pipeline's audit takes only the calls it refused
    private sealed class Refusals(IOperationAudit inner) : IOperationAudit
    {
        public void Record(OperationAuditEntry entry)
        {
            if (entry.Outcome == OperationErrorKinds.Role) inner.Record(entry);
        }
    }
}
