using DbDataKit.Connections;
using DbDataKit.Dialect;
using DbDataKit.Failures;
using DbDataKit.Odbc.Metadata;
using DbDataKit.Secrets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace DbDataGateway.Data;

/// <summary>Marks exceptions whose message the Gateway wrote itself (never driver text), so it may be shown to a client.</summary>
public interface IClientVisible;

/// <summary>A value or column type the Gateway cannot carry (an ODBC type to CAST, a parameter type).</summary>
public sealed class UnsupportedValueException(string message, Exception? inner = null) : NotSupportedException(message, inner), IClientVisible;

/// <summary>The statement and its parameters do not agree.</summary>
public sealed class ParameterMismatchException(string message) : ArgumentException(message), IClientVisible;

/// <summary>
/// Turns whatever a driver throws while a statement runs or a result is read into a <see cref="ConnectionFailureException"/> (kind, code, fixed
/// public text; never the driver's message). This is the edge between a data source and the Gateway's clients: with a log, each failure goes through
/// <see cref="FailureLog.Fail"/>, which writes the whole exception, the driver's own text included, to the Gateway's log with an id and keeps its detail
/// in <paramref name="details"/>, and the failure the client gets carries that id, which an administrator reads the detail by. Gateway-written messages
/// and cancellations pass through unchanged.
/// Design: docs/error-handling.md#one-path-for-every-failure
/// </summary>
public sealed class FailureTranslator(
    IFailureMapper? mapper, EngineId engine, string source, IRedactor? redactor = null, ILogger? log = null, IFailureDetails? details = null)
{
    private readonly FailureClassifier _classifier = new(mapper is null ? [] : [mapper]);

    public EngineId Engine { get; } = engine;

    public Exception Translate(Exception ex)
    {
        switch (ex)
        {
            case ConnectionFailureException known when known.Failure.FailureId is not null:
                return ex; // the code that gave it an id wrote its entry
            case ConnectionFailureException known:
                return Report(known.Failure, known);
            case OperationCanceledException or ConnectionPolicyException or IClientVisible or OdbcPolicyViolationException or OdbcResultTruncatedException or Grpc.Core.RpcException:
                return ex;
            case OdbcCatalogException catalog:
                return Report(new ConnectionFailure(
                    SqlStateMap.Classify(catalog.SqlState) ?? ConnectionFailureKind.Other, catalog.SqlState, Engine), catalog);
            default:
                return Report(_classifier.Classify(ex, Engine), ex);
        }
    }

    [DbDataKit.Failures.FailureEdge("a driver's failure, before it reaches the caller")]
    private ConnectionFailureException Report(ConnectionFailure failure, Exception cause)
    {
        if (log is not null || details is not null)
        {
            // the classified failure around the driver's exception: the detail's words are the ones the client is told, its engine message the driver's
            var classified = cause is ConnectionFailureException ? cause : new ConnectionFailureException(failure, cause);
            var detail = (log ?? NullLogger.Instance).Fail(classified, $"the data source '{source}'", details, redactor: redactor);
            failure = failure.WithFailureId(detail.Id);
        }
        // the client gets the classified failure and its id; the driver's exception is in the log entry and the detail, for an administrator
        return new ConnectionFailureException(failure);
    }
}
