using DbDataKit.Connections.Api;

namespace DbDataKit.Connectors;

/// <summary>The suite's classified connection failure as the connection APIs carry it. The two enums have the same members in the same order, so the kind maps by name.</summary>
internal static class ApiFailures
{
    public static ConnectionApiFailure From(ConnectionFailure failure) =>
        new(Enum.TryParse<ConnectionApiFailureKind>(failure.Kind.ToString(), out var kind) ? kind : ConnectionApiFailureKind.Other, failure.Code ?? failure.Kind.ToString().ToLowerInvariant());

    public static ConnectionApiException Exception(ConnectionFailure failure, Exception? inner) => new(From(failure), inner);

    public static ConnectionApiException Refused(ConnectionApiFailureKind kind, string code, string message) => new(new ConnectionApiFailure(kind, code), message);
}
