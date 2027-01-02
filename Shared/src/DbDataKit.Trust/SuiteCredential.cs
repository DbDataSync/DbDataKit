using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DbDataKit.Trust;

/// <summary>
/// A peer's suite certificate with its key and the suite's root: what it presents on both ends of a call between peers. The key is made on the peer
/// (<see cref="NewKey"/>), never leaves it, and is replaced at each renewal.
/// Design: docs/suite-trust.md#a-trusted-suite-peers-certificate
/// </summary>
public sealed class SuiteCredential : IDisposable
{
    /// <summary>How long a peer's certificate is valid.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(30);

    /// <summary>The days before its end a suite certificate is late for renewal: it renews two thirds of the way through its life.</summary>
    public static int RenewBeforeDays => (int)(Lifetime.TotalDays / 3) - 1;

    private readonly ECDsa _key;

    /// <summary>
    /// A credential of <paramref name="certificate"/> (public peer only), its key, the issuing key's certificate it was issued under and the root; throws
    /// <see cref="InvalidDataException"/> when the key is not the certificate's or the certificate names no peer.
    /// </summary>
    public SuiteCredential(ECDsa key, X509Certificate2 certificate, X509Certificate2 issuing, X509Certificate2 root)
    {
        SuiteCertificates.RequireKey(certificate, key, "The suite certificate does not belong to this peer's key.");
        Name = SuiteCertificates.ReadName(certificate, out var problem) ?? throw new InvalidDataException($"The suite certificate is not used: {problem}.");
        _key = key;
        Certificate = X509CertificateLoader.LoadCertificate(certificate.RawData);
        Issuing = X509CertificateLoader.LoadCertificate(issuing.RawData);
        Root = X509CertificateLoader.LoadCertificate(root.RawData);
    }

    /// <summary>The issuing key's certificate this certificate chains through.</summary>
    public X509Certificate2 Issuing { get; }

    /// <summary>The peer this certificate names.</summary>
    public SuiteName Name { get; }

    /// <summary>The certificate, without its key.</summary>
    public X509Certificate2 Certificate { get; }

    /// <summary>The suite's root, the only certificate this peer trusts for calls between peers.</summary>
    public X509Certificate2 Root { get; }

    /// <summary>The key's PKCS#8 PEM, for the peer's own secret store.</summary>
    public string KeyPem() => _key.ExportPkcs8PrivateKeyPem();

    /// <summary>
    /// The proof of a call (<see cref="ProofCalls"/>): the call, the name asked for (this peer's own name when null), the request, a fresh nonce and
    /// the time, signed with this peer's current key, so the call is made by the holder of this certificate whoever carries it (<see cref="PeerProof"/>).
    /// </summary>
    public PeerProof Prove(string call, string request, DateTimeOffset now, string? name = null) => PeerProof.Make(_key, call, name ?? Name.ToString(), request, now);

    /// <summary>A new key for a certificate: ECDSA P-256.</summary>
    public static ECDsa NewKey() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>The PKCS#10 request (DER) the console issues a certificate from: the key's public peer, signed with the key. The console sets the names.</summary>
    public static byte[] Request(ECDsa key) =>
        new CertificateRequest(new X500DistinguishedName("CN=dbdatakit peer"), key, HashAlgorithmName.SHA256).CreateSigningRequest();

    /// <summary>The role names of the ceiling the join gave this peer, which its certificate carries.</summary>
    public IReadOnlyList<string> Ceiling => SuiteCertificates.CeilingOf(Certificate);

    /// <summary>When the certificate is due for renewal: two thirds of the way through its life.</summary>
    public DateTimeOffset RenewalAt => RenewalAtOf(Certificate);

    /// <summary>When <paramref name="certificate"/> is due for renewal: two thirds of the way through its life.</summary>
    public static DateTimeOffset RenewalAtOf(X509Certificate2 certificate)
    {
        var start = new DateTimeOffset(certificate.NotBefore.ToUniversalTime());
        var end = new DateTimeOffset(certificate.NotAfter.ToUniversalTime());
        return start + (end - start) * 2 / 3;
    }

    /// <summary>Whether the certificate is due for renewal at <paramref name="now"/>.</summary>
    public bool RenewalDue(DateTimeOffset now) => now >= RenewalAt;

    /// <summary>
    /// The certificate with its key, to present on a TLS connection. It is read back from PKCS#12, because Windows' TLS does not take a key that lives
    /// only in memory. The caller disposes it.
    /// </summary>
    public X509Certificate2 WithKey()
    {
        using var joined = Certificate.CopyWithPrivateKey(_key);
        return X509CertificateLoader.LoadPkcs12(joined.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
    }

    /// <summary>
    /// What a listener presents: the certificate with its key, then the issuing key's certificate and the root, so a peer that holds the root builds
    /// the chain, and a joining peer that holds only the root's fingerprint finds the root to compare.
    /// </summary>
    public System.Net.Security.SslStreamCertificateContext ServerContext() =>
        System.Net.Security.SslStreamCertificateContext.Create(WithKey(), [X509CertificateLoader.LoadCertificate(Issuing.RawData), X509CertificateLoader.LoadCertificate(Root.RawData)], offline: true);

    /// <summary>
    /// What this peer presents when it signs in to a server that trusts only the suite's root (OpenBao's certificate sign-in): the certificate with its
    /// key and the issuing key's certificate it was issued under (<see cref="ClientContext(X509Certificate2, X509Certificate2Collection?)"/>).
    /// </summary>
    public System.Net.Security.SslStreamCertificateContext ClientContext() => ClientContext(WithKey(), [X509CertificateLoader.LoadCertificate(Issuing.RawData)]);

    /// <summary>
    /// What a client presents to a server that trusts only the suite's root: <paramref name="presented"/> (with its key) and <paramref name="intermediates"/>,
    /// the issuing certificate it was issued under. Such a server finds no issuing certificate of its own, so the client sends the chain up to the root.
    /// </summary>
    public static System.Net.Security.SslStreamCertificateContext ClientContext(X509Certificate2 presented, X509Certificate2Collection? intermediates) =>
        System.Net.Security.SslStreamCertificateContext.Create(presented, intermediates ?? [], offline: true);

    /// <summary>The certificates a listener sends after its own: the issuing key's and the root (<see cref="ServerContext"/>).</summary>
    public X509Certificate2Collection Chain() => [X509CertificateLoader.LoadCertificate(Issuing.RawData), X509CertificateLoader.LoadCertificate(Root.RawData)];

    /// <summary>Signs <paramref name="data"/> with the peer's key (ECDSA, SHA-256): the proof of a call to the console that carries its own proof.</summary>
    public byte[] Sign(byte[] data) => _key.SignData(data, HashAlgorithmName.SHA256);

    /// <summary>Whether <paramref name="signature"/> over <paramref name="data"/> was made with the key of <paramref name="certificate"/>.</summary>
    public static bool Verify(X509Certificate2 certificate, byte[] data, byte[] signature)
    {
        using var key = certificate.GetECDsaPublicKey();
        return key is not null && key.VerifyData(data, signature, HashAlgorithmName.SHA256);
    }

    public void Dispose()
    {
        _key.Dispose();
        Certificate.Dispose();
        Issuing.Dispose();
        Root.Dispose();
    }
}
