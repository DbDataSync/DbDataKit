using System.Data.Common;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using DbDataKit.Dialect;

namespace DbDataKit.Connections;

/// <summary>
/// What kind of failure a connection had. The last three (plan 27a IX01) are those of outside systems: <see cref="RateLimited"/> and <see cref="Unavailable"/> (an HTTP 429, or a 5xx the system will recover from) are temporary, <see cref="NotFound"/> is not.
/// Members are only ever added at the end: other programs switch on them.
/// </summary>
public enum ConnectionFailureKind { Login, Network, Timeout, Tls, Permission, Syntax, Unsupported, Other, RateLimited, Unavailable, NotFound }

/// <summary>
/// A classified failure. <see cref="PublicMessage"/> is fixed text per <see cref="Kind"/> (or our own <see cref="Explanation"/>) plus the code, and the id of the failure's detail when a service kept one; it is never raw driver output.
/// The driver's own text is in that detail, which an administrator of the service reads (Design: docs/error-handling.md#who-reads-a-failures-detail).
/// </summary>
public sealed class ConnectionFailure(ConnectionFailureKind kind, string? code, EngineId? engine)
{
    public ConnectionFailureKind Kind { get; } = kind;
    /// <summary>Engine error number, SQLSTATE or exception type name. Safe to log.</summary>
    public string? Code { get; } = code;
    public EngineId? Engine { get; } = engine;

    /// <summary>
    /// The id of the detail the service kept of this failure (the driver's own message, the stack), which an administrator of the service reads by it; null when none was kept.
    /// Design: docs/error-handling.md#who-reads-a-failures-detail
    /// </summary>
    public string? FailureId { get; init; }

    /// <summary>
    /// The service that keeps the detail, in words (<c>the ODBC proxy 'winsrv01'</c>), when it is not the one that answers: a failure read through another service keeps its id there, and an
    /// administrator of that service reads it. Null: the answering service keeps it.
    /// </summary>
    public string? KeptBy { get; init; }

    /// <summary>
    /// Our own words for this failure, used in <see cref="PublicMessage"/> in place of the fixed text of its kind (which connection refused which host); never text from a driver or a system, and never a secret. Null: the kind's text.
    /// </summary>
    public string? Explanation { get; init; }

    /// <summary>This failure with the id of the detail kept of it, and the service that keeps it when that is another one (<see cref="KeptBy"/>).</summary>
    public ConnectionFailure WithFailureId(string id, string? keptBy = null) => new(Kind, Code, Engine) { Explanation = Explanation, FailureId = id, KeptBy = keptBy };

    /// <summary>
    /// Whether trying again can help (plan 27a IX01): a network failure, a timeout, a system that is busy or briefly unavailable. A rejected login or certificate, a missing permission, a statement or request that is not accepted, an unsupported operation, a missing
    /// object and anything unforeseen are permanent: a retry would repeat them (and a wrong secret would lock an account). The runner's retry reads this.
    /// </summary>
    public bool IsTemporary => IsTemporaryKind(Kind);

    public static bool IsTemporaryKind(ConnectionFailureKind kind) => kind is ConnectionFailureKind.Network or ConnectionFailureKind.Timeout or ConnectionFailureKind.RateLimited or ConnectionFailureKind.Unavailable;

    public static string TextFor(ConnectionFailureKind kind) => kind switch
    {
        ConnectionFailureKind.RateLimited => "The system is limiting requests; try again shortly.",
        ConnectionFailureKind.Unavailable => "The system is unavailable for the moment.",
        ConnectionFailureKind.NotFound => "The address or object was not found.",
        ConnectionFailureKind.Login => "The login was rejected.",
        ConnectionFailureKind.Network => "The server could not be reached.",
        ConnectionFailureKind.Timeout => "The operation timed out.",
        ConnectionFailureKind.Tls => "A secure connection could not be established.",
        ConnectionFailureKind.Permission => "The login does not have permission for this operation.",
        ConnectionFailureKind.Syntax => "The statement was not accepted by the server.",
        ConnectionFailureKind.Unsupported => "The operation is not supported by this driver or server.",
        _ => "The database operation failed.",
    };

    public string PublicMessage =>
        (Explanation ?? TextFor(Kind)) + (Code is null && Engine is null ? "" : $" [{Engine?.Value ?? "db"}{(Code is null ? "" : " " + Code)}]") + (FailureId is null ? "" : $" (failure {FailureId}{(KeptBy is null ? "" : " of " + KeptBy)})");

    public override string ToString() => PublicMessage;
}

/// <summary>
/// Thrown by providers instead of the driver exception; its message is the failure's public text. The driver's exception is its inner exception, so the
/// detail a service keeps of the failure holds the driver's own message for an administrator; an answer to anyone else carries only the public text.
/// </summary>
public sealed class ConnectionFailureException(ConnectionFailure failure, Exception? inner = null) : Exception(failure.PublicMessage, inner)
{
    public ConnectionFailure Failure { get; } = failure;
}

/// <summary>Engine-specific mapping (SqlException numbers, Npgsql SQLSTATE, OdbcException states). Return null to defer to the next mapper.</summary>
public interface IFailureMapper
{
    ConnectionFailure? Map(Exception exception, EngineId engine);
}

/// <summary>Maps a SQLSTATE (or ODBC state) to a kind. Shared by the generic classifier and engine mappers.</summary>
public static class SqlStateMap
{
    public static ConnectionFailureKind? Classify(string? state)
    {
        if (string.IsNullOrEmpty(state) || state.Length < 2) return null;
        state = state.ToUpperInvariant();
        return state switch
        {
            "42501" => ConnectionFailureKind.Permission,
            "HYT00" or "HYT01" or "57014" or "HYT02" => ConnectionFailureKind.Timeout,
            "0A000" or "HYC00" or "IM001" or "IM002" or "IM003" or "IM004" => ConnectionFailureKind.Unsupported,
            "08P01" => ConnectionFailureKind.Other,
            _ when state.StartsWith("28", StringComparison.Ordinal) => ConnectionFailureKind.Login,
            _ when state.StartsWith("08", StringComparison.Ordinal) => ConnectionFailureKind.Network,
            "53300" or "57P03" or "57P01" or "57P02" => ConnectionFailureKind.Network,
            _ when state.StartsWith("42", StringComparison.Ordinal) => ConnectionFailureKind.Syntax,
            _ when state.StartsWith("37", StringComparison.Ordinal) => ConnectionFailureKind.Syntax,
            _ => null,
        };
    }
}

/// <summary>
/// Turns any exception from a driver into a <see cref="ConnectionFailure"/>: engine mappers first, then SQLSTATE, then exception types
/// (socket, TLS, timeout), then <see cref="ConnectionFailureKind.Other"/> with the exception type name as the code.
/// </summary>
public sealed class FailureClassifier(IEnumerable<IFailureMapper>? mappers = null)
{
    private readonly IFailureMapper[] _mappers = (mappers ?? []).ToArray();

    public ConnectionFailure Classify(Exception exception, EngineId engine)
    {
        ArgumentNullException.ThrowIfNull(exception);
        var chain = Unwrap(exception).ToList();
        foreach (var ex in chain)
            foreach (var mapper in _mappers)
                if (mapper.Map(ex, engine) is { } mapped) return mapped;

        foreach (var ex in chain)
            if (Generic(ex, engine) is { } generic) return generic;

        return new ConnectionFailure(ConnectionFailureKind.Other, exception.GetType().Name, engine);
    }

    /// <summary>Wraps <see cref="Classify"/> in the exception providers throw, with the original as its inner exception.</summary>
    public ConnectionFailureException ToException(Exception exception, EngineId engine) => new(Classify(exception, engine), exception);

    private static ConnectionFailure? Generic(Exception ex, EngineId engine)
    {
        switch (ex)
        {
            case TimeoutException: return new(ConnectionFailureKind.Timeout, nameof(TimeoutException), engine);
            case OperationCanceledException: return new(ConnectionFailureKind.Other, "canceled", engine);
            case AuthenticationException or CryptographicException: return new(ConnectionFailureKind.Tls, ex.GetType().Name, engine);
            case SocketException se: return new(ConnectionFailureKind.Network, "socket-" + (int)se.SocketErrorCode, engine);
            case DbException db:
                {
                    var kind = SqlStateMap.Classify(db.SqlState);
                    return kind is null ? null : new ConnectionFailure(kind.Value, db.SqlState, engine);
                }
            case IOException: return new(ConnectionFailureKind.Network, nameof(IOException), engine);
            default: return null;
        }
    }

    private static IEnumerable<Exception> Unwrap(Exception ex)
    {
        if (ex is AggregateException agg)
        {
            foreach (var inner in agg.InnerExceptions)
                foreach (var x in Unwrap(inner)) yield return x;
            yield break;
        }
        yield return ex;
        if (ex.InnerException is { } next)
            foreach (var x in Unwrap(next)) yield return x;
    }
}
