using System.Globalization;
using DbDataKit.Connections;
using DbDataKit.Dialect;
using DbDataKit.Failures;
using DbDataKit.Odbc.Metadata;
using DbDataKit.Secrets;

namespace DbDataGateway.Data;

/// <summary>Marks exceptions whose message the Gateway wrote itself (never driver text), so it may be shown to a client.</summary>
public interface IClientVisible;

/// <summary>A value or column type the Gateway cannot carry (an ODBC type to CAST, a parameter type).</summary>
public sealed class UnsupportedValueException(string message, Exception? inner = null) : NotSupportedException(message, inner), IClientVisible;

/// <summary>The statement and its parameters do not agree.</summary>
public sealed class ParameterMismatchException(string message) : ArgumentException(message), IClientVisible;

/// <summary>Told about every classified failure, with the redacted raw text when raw diagnostics are on (local logs only).</summary>
public interface IFailureSink
{
    void Failed(string source, ConnectionFailure failure);
}

/// <summary>
/// Turns whatever a driver throws while a statement runs or a result is read into a <see cref="ConnectionFailureException"/> (kind, code, fixed
/// public text; never the driver's message), reporting it to a local sink. With <paramref name="details"/> the detail of the failure (the driver's own message, the
/// stack, redacted) is kept there and the failure carries its id, which the client is told and an administrator reads it by. Gateway-written messages and cancellations
/// pass through unchanged.
/// Design: docs/error-handling.md#who-reads-a-failures-detail
/// </summary>
public sealed class FailureTranslator(
    IFailureMapper? mapper, EngineId engine, string source, IRedactor? redactor = null, bool includeRaw = false, IFailureSink? sink = null, IFailureDetails? details = null)
{
    private readonly FailureClassifier _classifier = new(mapper is null ? [] : [mapper], redactor, includeRaw);

    public EngineId Engine { get; } = engine;

    public Exception Translate(Exception ex)
    {
        switch (ex)
        {
            case ConnectionFailureException known when known.Failure.FailureId is not null:
                sink?.Failed(source, known.Failure);
                return ex;
            case ConnectionFailureException known:
                return Report(known.Failure, known);
            case OperationCanceledException or ConnectionPolicyException or IClientVisible or OdbcPolicyViolationException or OdbcResultTruncatedException or Grpc.Core.RpcException:
                return ex;
            case OdbcCatalogException catalog:
                return Report(new ConnectionFailure(
                    SqlStateMap.Classify(catalog.SqlState) ?? ConnectionFailureKind.Other, catalog.SqlState, Engine, includeRaw ? Redact(catalog.ToString()) : null), catalog);
            default:
                return Report(_classifier.Classify(ex, Engine), ex);
        }
    }

    private string Redact(string text) => redactor is null ? text : redactor.Redact(text);

    private ConnectionFailureException Report(ConnectionFailure failure, Exception cause)
    {
        if (details is not null)
        {
            // the classified failure around the driver's exception: the detail's words are the ones the client is told, its engine message the driver's
            var detail = FailureDetail.From(cause is ConnectionFailureException ? cause : new ConnectionFailureException(failure, cause), $"the data source '{source}'", redactor);
            details.Keep(detail);
            failure = failure.WithFailureId(detail.Id);
        }
        sink?.Failed(source, failure);
        // the driver's exception never leaves with the failure: its text is in the detail, for an administrator
        return new ConnectionFailureException(failure);
    }

    /// <summary>Text for a log line: kind, code and the id of the failure's detail, no driver text.</summary>
    public static string Describe(ConnectionFailure failure) =>
        string.Create(CultureInfo.InvariantCulture, $"{failure.Kind}{(failure.Code is null ? "" : " " + failure.Code)}{(failure.FailureId is null ? "" : " (failure " + failure.FailureId + ")")}");
}
