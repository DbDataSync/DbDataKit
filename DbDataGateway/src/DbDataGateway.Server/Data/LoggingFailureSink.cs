using DbDataKit.Connections;
using DbDataGateway.Data;

namespace DbDataGateway.Server.Data;

/// <summary>
/// Local log for classified database failures: the failure kind, the engine code and the id of the failure's detail. The driver's own text is in that
/// detail, which an administrator reads by the id, never in the log line.
/// Design: docs/error-handling.md#who-reads-a-failures-detail
/// </summary>
public sealed class LoggingFailureSink(ILogger log) : IFailureSink
{
    public void Failed(string source, ConnectionFailure failure, Exception cause) =>
        log.LogWarning("Data source {Source} failed: {Failure}", source, FailureTranslator.Describe(failure));
}
