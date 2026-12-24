using DbDataKit.Connections;
using DbDataKit.Jobs.Api;
using DbDataKit.Monitoring;

namespace DbDataKit.Runner;

/// <summary>
/// A classified failure. <see cref="Retryable"/> comes from <see cref="Kind"/> alone. <see cref="Code"/> is the name of the
/// <see cref="ConnectionFailureKind"/> when the failure came from a connection, so the finer class is not lost. The message never holds a secret.
/// </summary>
public sealed record TaskFailure(TaskFailureKind Kind, string Message, string? Item = null, string? Code = null)
{
    /// <summary>The id of the failure's detail the run kept (the exceptions, the stack, a database's own message), which an administrator of the runner reads; null when none was kept.</summary>
    public string? FailureId { get; init; }

    /// <summary>Whether a retry can help (DR8): a temporary failure, a timeout, a process that went away. Never a permanent one, a cancel, a protocol violation or a limit.</summary>
    public bool Retryable => IsRetryable(Kind);

    public static bool IsRetryable(TaskFailureKind kind) => kind switch
    {
        TaskFailureKind.Temporary or TaskFailureKind.TimedOut or TaskFailureKind.ProcessExited => true,
        TaskFailureKind.Permanent or TaskFailureKind.Cancelled or TaskFailureKind.ProtocolViolation or TaskFailureKind.LimitExceeded => false,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "A failure kind says whether it is retryable."),
    };

    /// <summary>
    /// The one place a connection's classification becomes a task's: a network failure and a database timeout are temporary; every other kind
    /// (login, TLS, permission, syntax, unsupported, not found, other) is permanent, because retrying an unknown or configuration problem only repeats it.
    /// </summary>
    public static TaskFailureKind KindOf(ConnectionFailureKind kind) => kind switch
    {
        ConnectionFailureKind.Network or ConnectionFailureKind.Timeout or ConnectionFailureKind.RateLimited or ConnectionFailureKind.Unavailable => TaskFailureKind.Temporary,
        ConnectionFailureKind.Login or ConnectionFailureKind.Tls or ConnectionFailureKind.Permission or ConnectionFailureKind.Syntax
            or ConnectionFailureKind.Unsupported or ConnectionFailureKind.Other or ConnectionFailureKind.NotFound => TaskFailureKind.Permanent,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "A connection failure kind is classified as temporary or permanent."),
    };

    /// <summary>The failure a connection's classification gives. The message is the connection's public text, never raw driver output.</summary>
    public static TaskFailure From(ConnectionFailure failure, string? item = null)
    {
        ArgumentNullException.ThrowIfNull(failure);
        return new TaskFailure(KindOf(failure.Kind), failure.PublicMessage, item, failure.Kind.ToString());
    }

    /// <summary>What the run store records.</summary>
    public RunFailure ToRunFailure() => new(Code is null ? Kind.ToString() : $"{Kind}:{Code}", Message, FailureId);
}
