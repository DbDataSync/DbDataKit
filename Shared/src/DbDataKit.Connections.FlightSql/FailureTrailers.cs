using DbDataKit.Dialect;
using Grpc.Core;

namespace DbDataKit.Connections.FlightSql;

/// <summary>
/// A classified connection failure as it travels in a gRPC call's trailers, from a process that reads a database for another one: the kind and the
/// code, never the driver's text, which stays in the log of the process that read. The reader of the trailers makes the failure again.
/// </summary>
public static class FailureTrailers
{
    public const string KindHeader = "x-failure-kind";
    public const string CodeHeader = "x-failure-code";

    public static Metadata ToTrailers(ConnectionFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        var trailers = new Metadata { { KindHeader, failure.Kind.ToString() } };
        if (failure.Code is not null) trailers.Add(CodeHeader, failure.Code);
        return trailers;
    }

    /// <summary>The failure the trailers carry, or null when the call failed some other way.</summary>
    public static ConnectionFailure? FromTrailers(Metadata trailers, EngineId engine)
    {
        ArgumentNullException.ThrowIfNull(trailers);
        var kind = trailers.GetValue(KindHeader);
        if (kind is null || !Enum.TryParse<ConnectionFailureKind>(kind, out var parsed) || !Enum.IsDefined(parsed)) return null;
        return new ConnectionFailure(parsed, trailers.GetValue(CodeHeader), engine);
    }
}
