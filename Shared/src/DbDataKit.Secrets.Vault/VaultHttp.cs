using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Connections;
using DbDataKit.Connections.Http;

namespace DbDataKit.Secrets.Vault;

/// <summary>The HTTP side every vault client shares: the connection's TLS rules and client certificate (through the shared HTTP client), and the words of a failure.</summary>
internal static class VaultHttp
{
    /// <summary>
    /// The client of a vault connection: its endpoint, timeouts and TLS rules. With <paramref name="certificate"/>, the service's suite certificate is offered, and
    /// with <paramref name="issuing"/>, the issuing certificate it was issued under, and
    /// for an <c>openbao</c> connection the node's certificate is checked by <paramref name="peer"/> as a vault node of the connection's zone in place of the usual rules.
    /// </summary>
    public static HttpConnectionClient Create(ConnectionDefinition definition, ISecretResolver secrets, VaultProviderOptions options, VaultPeerTrust? peer = null, X509Certificate2? certificate = null, X509Certificate2? issuing = null)
    {
        var zone = definition.Vault?.Zone;
        var signIn = certificate is null ? new SignInSpec { Method = "none" } : new SignInSpec { Method = "client_certificate" };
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
        return HttpConnections.Create(http, secrets, new HttpConnectionOptions(options.InnerHandler, options.Time)
        {
            ClientCertificate = certificate,
            // OpenBao's certificate sign-in trusts the suite's root only, so the issuing certificate goes with the service's own
            ClientCertificateContext = certificate is not null && issuing is not null ? DbDataKit.Trust.SuiteCredential.ClientContext(certificate, [issuing]) : null,
            ServerCertificate = peer is not null && definition.KindName == ConnectionKinds.OpenBao && zone is not null ? (node, chain, _) => peer.NodeProblem(node, DbDataKit.Trust.SuitePeers.SentBy(chain), zone) is null : null,
        });
    }

    /// <summary>The failure of a request to a vault, in words that name the connection and the path; whether trying again may help.</summary>
    public static VaultReadException Failure(string reference, ConnectionDefinition d, string path, Exception e) => e switch
    {
        VaultReadException v => v,
        HttpRequestException { InnerException: System.Security.Authentication.AuthenticationException } =>
            new(reference, d.Name, path, d.KindName == ConnectionKinds.OpenBao
                ? $"The vault connection '{d.Name}' ({d.Endpoint}) reached a server whose certificate is not a vault node's of the zone '{d.Vault?.Zone}', so the service did not sign in there."
                : $"The vault connection '{d.Name}' ({d.Endpoint}) reached a server whose certificate this service does not trust.", temporary: false, e),
        HttpRequestException { InnerException: SocketException } or HttpRequestException { StatusCode: null } or TaskCanceledException or TimeoutException =>
            new(reference, d.Name, path, $"The vault connection '{d.Name}' ({d.Endpoint}) could not be reached to read '{path}': {Reason(e)}", temporary: true, e, reached: false),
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
