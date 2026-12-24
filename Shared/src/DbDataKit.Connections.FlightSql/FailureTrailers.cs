using DbDataKit.Dialect;
using Grpc.Core;

namespace DbDataKit.Connections.FlightSql;

/// <summary>
/// A classified connection failure as it travels in a gRPC call's trailers, from a process that reads a database for another one: the kind and the
/// code, never the driver's text, which stays in the log of the process that read, and the id of the detail that process kept of it, which its administrator reads
/// with the operation <c>failure show</c>. The reader of the trailers makes the failure again.
/// Design: docs/error-handling.md#who-reads-a-failures-detail
/// </summary>
public static class FailureTrailers
{
    public const string KindHeader = "x-failure-kind";
    public const string CodeHeader = "x-failure-code";
    public const string IdHeader = "x-failure-id";

    public static Metadata ToTrailers(ConnectionFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        var trailers = new Metadata { { KindHeader, failure.Kind.ToString() } };
        if (failure.Code is not null) trailers.Add(CodeHeader, failure.Code);
        if (failure.FailureId is not null) trailers.Add(IdHeader, failure.FailureId);
        return trailers;
    }

    /// <summary>The failure the trailers carry, or null when the call failed some other way. Its id, when the trailers carry one, is kept by <paramref name="keptBy"/> (in words).</summary>
    public static ConnectionFailure? FromTrailers(Metadata trailers, EngineId engine, string? keptBy = null)
    {
        ArgumentNullException.ThrowIfNull(trailers);
        var kind = trailers.GetValue(KindHeader);
        if (kind is null || !Enum.TryParse<ConnectionFailureKind>(kind, out var parsed) || !Enum.IsDefined(parsed)) return null;
        var failure = new ConnectionFailure(parsed, trailers.GetValue(CodeHeader), engine);
        return trailers.GetValue(IdHeader) is { Length: > 0 } id ? failure.WithFailureId(id, keptBy) : failure;
    }
}
