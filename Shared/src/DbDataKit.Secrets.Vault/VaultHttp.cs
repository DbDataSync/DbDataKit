using System.Net;
using System.Net.Sockets;
using DbDataKit.Connections;
using DbDataKit.Connections.Http;

namespace DbDataKit.Secrets.Vault;

/// <summary>The HTTP side every vault client shares: the connection's TLS rules and client certificate (through the shared HTTP client), and the words of a failure.</summary>
internal static class VaultHttp
{
    /// <summary>
    /// The client of a vault connection: its endpoint, timeouts and TLS rules, and the sign-in the shared HTTP client does itself (<paramref name="signIn"/>: a client
    /// certificate, OAuth 2 client credentials, or none when the vault client adds its own token).
    /// </summary>
    public static HttpConnectionClient Create(ConnectionDefinition definition, SignInSpec signIn, ISecretResolver secrets, VaultProviderOptions options)
    {
        var http = new ConnectionDefinition
        {
            Name = definition.Name,
            Kind = ConnectionKinds.Http,
            SchemaVersion = 2,
            Endpoint = definition.Endpoint,
            Tls = definition.Tls,
            Timeouts = definition.Timeouts,
            SignIn = signIn,
        };
        return HttpConnections.Create(http, secrets, new HttpConnectionOptions(options.InnerHandler, options.Time));
    }

    /// <summary>The failure of a request to a vault, in words that name the connection and the path; whether trying again may help.</summary>
    public static VaultReadException Failure(string reference, ConnectionDefinition d, string path, Exception e) => e switch
    {
        VaultReadException v => v,
        HttpRequestException { InnerException: SocketException } or HttpRequestException { StatusCode: null } or TaskCanceledException or TimeoutException =>
            new(reference, d.Name, path, $"The vault connection '{d.Name}' ({d.Endpoint}) could not be reached to read '{path}': {Reason(e)}", temporary: true, e, reached: false),
        SecretNotSetException s =>
            new(reference, d.Name, path, $"The vault connection '{d.Name}' cannot sign in to read '{path}': its secret `{s.Reference}` is not set.", temporary: false, e),
        ConnectionFailureException c =>
            new(reference, d.Name, path, $"The vault connection '{d.Name}' failed to read '{path}': {c.Failure.PublicMessage}", c.Failure.IsTemporary, e),
        _ => new(reference, d.Name, path, $"The vault connection '{d.Name}' failed to read '{path}': {e.GetType().Name}.", temporary: false, e),
    };

    /// <summary>The failure an answer of the vault is, by its status.</summary>
    public static VaultReadException Refused(string reference, ConnectionDefinition d, string path, HttpStatusCode status) => (int)status switch
    {
        401 or 403 => new(reference, d.Name, path, $"The vault connection '{d.Name}' was refused reading '{path}' (HTTP {(int)status}): the sign-in is not accepted, or its rules do not let it read this secret.", temporary: false),
        404 => new(reference, d.Name, path, $"The vault connection '{d.Name}' has no secret at '{path}'.", temporary: false),
        429 or >= 500 => new(reference, d.Name, path, $"The vault connection '{d.Name}' did not answer reading '{path}' (HTTP {(int)status}); it may be sealed, busy or without a leader.", temporary: true),
        _ => new(reference, d.Name, path, $"The vault connection '{d.Name}' refused reading '{path}' (HTTP {(int)status}).", temporary: false),
    };

    private static string Reason(Exception e) => e switch
    {
        HttpRequestException { InnerException: SocketException s } => s.SocketErrorCode switch
        {
            SocketError.ConnectionRefused => "the connection was refused (nothing listens there, or the node is stopped)",
            SocketError.HostNotFound or SocketError.NoData => "the host name is not known",
            SocketError.TimedOut => "the connection timed out",
            _ => s.SocketErrorCode.ToString(),
        },
        TaskCanceledException or TimeoutException => "it did not answer in time",
        HttpRequestException h when h.InnerException is System.Security.Authentication.AuthenticationException => "its certificate is not trusted (TLS)",
        _ => e.GetType().Name,
    };
}
