using System.Net.Http;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace DbDataKit.Trust;

/// <summary>
/// A trusted suite peer's client for calls to another peer: it presents the peer's own suite certificate and takes only a server of the kind and group
/// the call expects. The certificate's TLS context is made once per certificate, so a renewal is presented from the next call on.
/// Design: docs/suite-trust.md#every-call-between-trusted-suite-peers
/// </summary>
/// <param name="folder">The calling peer's trust folder: its certificate and key.</param>
/// <param name="peers">The check of the server; the folder's own check (<see cref="SuiteTrustFolder.Peers"/>) when null.</param>
public sealed class SuiteClient(SuiteTrustFolder folder, Func<SuitePeers?>? peers = null)
{
    private readonly Lock _gate = new();
    private (string Fingerprint, SslStreamCertificateContext Context)? _own;

    /// <summary>The TLS options of a call to a server of <paramref name="expect"/>; throws <see cref="InvalidOperationException"/> before the peer holds a certificate.</summary>
    public async Task<SslClientAuthenticationOptions> OptionsAsync(SuiteExpectation expect, Action<SuitePeerCheck>? observe = null, CancellationToken ct = default)
    {
        var check = (peers ?? folder.Peers)() ?? throw new NoSuiteCredentialException("This peer holds no suite root yet, so it cannot call another peer.");
        return new SslClientAuthenticationOptions
        {
            ClientCertificateContext = await ContextAsync(ct).ConfigureAwait(false),
            RemoteCertificateValidationCallback = check.ValidateServer(expect, observe),
        };
    }

    /// <summary>A handler for calls to a server of <paramref name="expect"/>; the caller disposes it.</summary>
    public async Task<SocketsHttpHandler> HandlerAsync(SuiteExpectation expect, Action<SuitePeerCheck>? observe = null, CancellationToken ct = default) => new()
    {
        SslOptions = await OptionsAsync(expect, observe, ct).ConfigureAwait(false),
        // a renewed certificate is presented on new connections; a pooled one ends well before a certificate does
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
    };

    private async Task<SslStreamCertificateContext> ContextAsync(CancellationToken ct)
    {
        using var held = folder.Certificate() ?? throw new NoSuiteCredentialException("This peer holds no suite certificate yet, so it cannot call another peer.");
        var fingerprint = DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(held);
        lock (_gate)
            if (_own is { } own && own.Fingerprint == fingerprint) return own.Context;
        using var credential = await folder.CredentialAsync(ct).ConfigureAwait(false)
            ?? throw new NoSuiteCredentialException("This peer's suite certificate is kept without its key.");
        var context = credential.ServerContext();
        lock (_gate) _own = (fingerprint, context);
        return context;
    }
}

/// <summary>This program cannot call a peer: it holds no suite root, certificate or key yet.</summary>
public sealed class NoSuiteCredentialException(string message) : InvalidOperationException(message);
