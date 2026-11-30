namespace DbDataKit.Connections.Api;

/// <summary>A connection API and the version of it a caller or a connector is built against, written <c>files/1</c>. A version never changes once published: a change is the next number, and a package built against version 1 keeps working while version 2 exists.</summary>
public sealed record ConnectionApiId(string Name, int Version)
{
    public override string ToString() => $"{Name}/{Version}";
}

/// <summary>
/// What kind of failure a call on a connection ended with. The members and their order are those of the suite's connection failure model, so a connector maps one to the other by name.
/// Members are only ever added at the end: callers switch on them.
/// </summary>
public enum ConnectionApiFailureKind { Login, Network, Timeout, Tls, Permission, Syntax, Unsupported, Other, RateLimited, Unavailable, NotFound }

/// <summary>A classified failure of a call: its kind, which says whether trying again can help, and a short code that is safe to log (<c>http-404</c>, <c>sftp-not-found</c>). It never carries a message of the system called, a value, a path or a secret.</summary>
public sealed record ConnectionApiFailure(ConnectionApiFailureKind Kind, string Code)
{
    /// <summary>Whether trying again can help: a network failure, a timeout, a system that is busy or briefly unavailable. Every other kind is permanent, and a retry would repeat it.</summary>
    public bool IsTemporary => IsTemporaryKind(Kind);

    public static bool IsTemporaryKind(ConnectionApiFailureKind kind) => kind is ConnectionApiFailureKind.Network or ConnectionApiFailureKind.Timeout or ConnectionApiFailureKind.RateLimited or ConnectionApiFailureKind.Unavailable;

    /// <summary>The fixed sentence people see for a kind.</summary>
    public static string TextFor(ConnectionApiFailureKind kind) => kind switch
    {
        ConnectionApiFailureKind.Login => "The login was rejected.",
        ConnectionApiFailureKind.Network => "The system could not be reached.",
        ConnectionApiFailureKind.Timeout => "The operation timed out.",
        ConnectionApiFailureKind.Tls => "A secure connection could not be established.",
        ConnectionApiFailureKind.Permission => "The connection does not allow this operation.",
        ConnectionApiFailureKind.Syntax => "The request or statement was not accepted.",
        ConnectionApiFailureKind.Unsupported => "The operation is not supported by this connection.",
        ConnectionApiFailureKind.RateLimited => "The system is limiting requests; try again shortly.",
        ConnectionApiFailureKind.Unavailable => "The system is unavailable for the moment.",
        ConnectionApiFailureKind.NotFound => "The address or object was not found.",
        _ => "The operation failed.",
    };

    public override string ToString() => $"{TextFor(Kind)} [{Code}]";
}

/// <summary>
/// The one exception a connection API throws for a failed call. Its message is the fixed sentence of the failure's kind and its code. A connector passes what it caught as the inner exception, so the process that holds the connection can log it;
/// only <see cref="Failure"/> is meant to leave that process.
/// </summary>
public class ConnectionApiException : Exception
{
    public ConnectionApiException(ConnectionApiFailure failure, Exception? inner = null)
        : base((failure ?? throw new ArgumentNullException(nameof(failure))).ToString(), inner) => Failure = failure;

    public ConnectionApiException(ConnectionApiFailure failure, string message, Exception? inner = null)
        : base(message, inner) => Failure = failure ?? throw new ArgumentNullException(nameof(failure));

    public ConnectionApiFailure Failure { get; }
}
