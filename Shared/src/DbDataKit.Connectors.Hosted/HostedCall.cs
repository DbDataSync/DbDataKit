using DbDataKit.Runner;
using System.Diagnostics;
using DbDataKit.Connections.Api;
using DbDataKit.Outbound;
using DbDataKit.Jobs;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Connectors.Hosted;

/// <summary>
/// A slot of a run as the connector runtime opened it: which run and task, the slot, the connection the channel binds it to, the connection API, the engine or kind, whether the binding allows reads only, and whether the run is a
/// dry run (which carries out no write either).
/// </summary>
public sealed record HostedBinding(Guid RunId, TaskRef Task, string Slot, string Connection, ConnectionApiId Api, string Engine, bool ReadOnly, bool DryRun = false)
{
    /// <summary>Whether a call that changes the system is refused: on a read-only binding, and in a dry run.</summary>
    public bool WritesRefused => ReadOnly || DryRun;
}

public enum HostedCallOutcome
{
    /// <summary>The call was carried out.</summary>
    Succeeded,

    /// <summary>The binding, the outbound list or the connection refused the call before anything was sent, or the system refused it for want of permission.</summary>
    Refused,

    /// <summary>The call was sent and failed (the network, a timeout, a missing file, a statement the system did not accept).</summary>
    Failed,
}

/// <summary>
/// One call a task made on a hosted connection, as the trace and the audit record it: when, the run, the slot and the connection, the operation and what it named (a path, a table, a method and a path without its query), how it
/// ended and its classified failure code, the HTTP status, how many bytes and rows it moved and how long it took. Never a value, a query string, a statement's text, a login or a secret.
/// </summary>
/// <param name="Operation">The connection API's operation: <c>open</c>, <c>files.list</c>, <c>files.read</c>, <c>files.write</c>, <c>files.move</c>, <c>files.delete</c>, <c>database.query</c>, <c>database.read</c>, <c>database.execute</c>,
/// <c>database.write</c>, <c>database.catalog</c>, <c>http.send</c>, <c>http.page</c>.</param>
/// <param name="Detail">Why a call was refused, in a sentence that names no value or secret; null otherwise.</param>
public sealed record HostedCall(
    DateTimeOffset At,
    HostedBinding Binding,
    string Operation,
    string? Target,
    HostedCallOutcome Outcome,
    string? FailureCode,
    int? Status,
    long? Bytes,
    long? Rows,
    TimeSpan Duration,
    string? Detail = null);

/// <summary>Where the connector runtime writes each call; the host adapts it to its audit log.</summary>
public interface IHostedCallAudit
{
    void Record(HostedCall call);
}

/// <summary>What a call measured once it ended, for its trace and audit record.</summary>
internal readonly record struct CallMeasure(long? Bytes = null, long? Rows = null, int? Status = null);

/// <summary>
/// Records every call on a hosted connection: a span of the source <c>DbDataKit.Connectors</c> (exported with the suite's telemetry), a log line, and a <see cref="HostedCall"/> to the audit. A refusal is logged as a warning.
/// A failure to write the audit is logged and never replaces the call's own outcome.
/// </summary>
internal sealed class HostedCalls(HostedBinding binding, IHostedCallAudit? audit, ILogger? log, TimeProvider time)
{
    public static readonly ActivitySource Source = new("DbDataKit.Connectors");

    public HostedBinding Binding { get; } = binding;

    public async Task<T> Run<T>(string operation, string? target, Func<Task<T>> body, Func<T, CallMeasure>? measure = null)
    {
        using var activity = Source.StartActivity("connector " + operation, ActivityKind.Client);
        activity?.SetTag("dbdatakit.run_id", Binding.RunId.ToString("D"));
        activity?.SetTag("dbdatakit.slot", Binding.Slot);
        activity?.SetTag("dbdatakit.connection", Binding.Connection);
        activity?.SetTag("dbdatakit.connection_api", Binding.Api.ToString());
        activity?.SetTag("dbdatakit.operation", operation);
        var started = time.GetTimestamp();
        try
        {
            var result = await body().ConfigureAwait(false);
            var measured = measure is null ? default : measure(result);
            Record(operation, target, HostedCallOutcome.Succeeded, null, measured, time.GetElapsedTime(started), null, activity);
            return result;
        }
        catch (Exception e) when (Classify(e) is { } failure)
        {
            var outcome = failure.Failure.Kind == ConnectionApiFailureKind.Permission ? HostedCallOutcome.Refused : HostedCallOutcome.Failed;
            Record(operation, target, outcome, failure.Failure.Code, default, time.GetElapsedTime(started), outcome == HostedCallOutcome.Refused ? failure.Message : null, activity);
            if (ReferenceEquals(failure, e)) throw;
            throw failure;
        }
    }

    public Task Run(string operation, string? target, Func<Task> body) => Run<bool>(operation, target, async () =>
    {
        await body().ConfigureAwait(false);
        return true;
    });

    /// <summary>Records a call that was refused or measured outside <see cref="Run{T}"/> (a refused open; the bytes of a file once its stream is closed).</summary>
    public void Record(string operation, string? target, HostedCallOutcome outcome, string? code, CallMeasure measured, TimeSpan duration, string? detail, Activity? activity = null)
    {
        activity?.SetTag("dbdatakit.outcome", outcome.ToString().ToLowerInvariant());
        if (code is not null) activity?.SetTag("dbdatakit.failure_code", code);
        if (outcome != HostedCallOutcome.Succeeded) activity?.SetStatus(ActivityStatusCode.Error, code);
        var call = new HostedCall(time.GetUtcNow(), Binding, operation, target, outcome, code, measured.Status, measured.Bytes, measured.Rows, duration, detail);
        if (log is not null)
        {
            if (outcome == HostedCallOutcome.Refused)
                log.LogWarning("Run {RunId}: the call {Operation} on the slot {Slot} (connection {Connection}) was refused: {Detail} [{Code}]", Binding.RunId, operation, Binding.Slot, Binding.Connection, detail, code);
            else
                log.LogDebug("Run {RunId}: {Operation} {Target} on the slot {Slot} (connection {Connection}): {Outcome} {Code} {Status} {Bytes} bytes {Rows} rows in {Ms} ms",
                    Binding.RunId, operation, target, Binding.Slot, Binding.Connection, outcome, code, measured.Status, measured.Bytes, measured.Rows, (long)duration.TotalMilliseconds);
        }

        try { audit?.Record(call); }
        catch (Exception e)
        {
            // recovery: the audit not answering does not change what happened to the call; it is logged with what it would have recorded
            log?.LogError(e, "Run {RunId}: the call {Operation} on the slot {Slot} could not be written to the audit.", Binding.RunId, operation, Binding.Slot);
        }
    }

    /// <summary>
    /// The connection API's exception a call ended with, or null for one that is not a failure of the call (a cancellation by the task). A connection the outbound list refused at connect time, deep in a client, is a
    /// <see cref="ConnectionApiFailureKind.Permission"/> refusal with the code <c>outbound-refused</c>, whatever the client made of it.
    /// </summary>
    internal static ConnectionApiException? Classify(Exception e)
    {
        for (var inner = e; inner is not null; inner = inner.InnerException)
            if (inner is OutboundRefusedException refused)
                return e is ConnectionApiException { Failure.Code: "outbound-refused" or "outbound-mismatch" } known ? known
                    : new ConnectionApiException(new ConnectionApiFailure(ConnectionApiFailureKind.Permission, "outbound-refused"), refused.Message, e);
        return e as ConnectionApiException;
    }
}
