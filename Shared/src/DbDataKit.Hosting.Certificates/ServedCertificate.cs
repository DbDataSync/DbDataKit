using System.Security.Cryptography.X509Certificates;

namespace DbDataKit.Hosting.Certificates;

/// <summary>
/// The certificate a listener presents, asked for at every handshake, so a certificate that is replaced is served from the next connection on without a
/// restart. Connections already open keep the certificate they started with.
/// </summary>
public sealed class ServedCertificate
{
    private X509Certificate2? _current;

    public ServedCertificate(X509Certificate2? certificate = null) => _current = certificate;

    public X509Certificate2? Current => Volatile.Read(ref _current);

    /// <summary>The previous certificate is not disposed: handshakes in flight may still be using it.</summary>
    public void Set(X509Certificate2? certificate) => Volatile.Write(ref _current, certificate);
}
