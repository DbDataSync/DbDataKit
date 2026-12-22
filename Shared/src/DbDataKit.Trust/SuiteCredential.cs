using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace DbDataKit.Trust;

/// <summary>
/// A part's suite certificate with its key and the suite's root: what it presents on both ends of a call between parts. The key is made on the part
/// (<see cref="NewKey"/>), never leaves it, and is replaced at each renewal.
/// Design: docs/suite-trust.md#a-parts-certificate
/// </summary>
public sealed class SuiteCredential : IDisposable
{
    /// <summary>How long a part's certificate is valid.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(90);

    /// <summary>How long before its end a part renews its certificate.</summary>
    public static readonly TimeSpan RenewBefore = TimeSpan.FromDays(30);

    private readonly ECDsa _key;

    /// <summary>A credential of <paramref name="certificate"/> (public part only) and its key; throws <see cref="InvalidDataException"/> when the key is not the certificate's or the certificate names no part.</summary>
    public SuiteCredential(ECDsa key, X509Certificate2 certificate, X509Certificate2 root)
    {
        using (var own = certificate.GetECDsaPublicKey())
            if (own is null || !own.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(key.ExportSubjectPublicKeyInfo()))
                throw new InvalidDataException("The suite certificate does not belong to this part's key.");
        Name = SuiteCertificates.NameOf(certificate) ?? throw new InvalidDataException("The suite certificate names no part (no dbdatakit: URI).");
        _key = key;
        Certificate = X509CertificateLoader.LoadCertificate(certificate.RawData);
        Root = X509CertificateLoader.LoadCertificate(root.RawData);
    }

    /// <summary>The part this certificate names.</summary>
    public SuiteName Name { get; }

    /// <summary>The certificate, without its key.</summary>
    public X509Certificate2 Certificate { get; }

    /// <summary>The suite's root, the only certificate this part trusts for calls between parts.</summary>
    public X509Certificate2 Root { get; }

    /// <summary>The key's PKCS#8 PEM, for the part's own secret store.</summary>
    public string KeyPem() => _key.ExportPkcs8PrivateKeyPem();

    /// <summary>A new key for a certificate: ECDSA P-256.</summary>
    public static ECDsa NewKey() => ECDsa.Create(ECCurve.NamedCurves.nistP256);

    /// <summary>The PKCS#10 request (DER) the console issues a certificate from: the key's public part, signed with the key. The console sets the names.</summary>
    public static byte[] Request(ECDsa key) =>
        new CertificateRequest(new X500DistinguishedName("CN=dbdatakit part"), key, HashAlgorithmName.SHA256).CreateSigningRequest();

    /// <summary>Whether the certificate is due for renewal at <paramref name="now"/>: from <see cref="RenewBefore"/> before its end.</summary>
    public bool RenewalDue(DateTimeOffset now) => now >= new DateTimeOffset(Certificate.NotAfter.ToUniversalTime()) - RenewBefore;

    /// <summary>
    /// The certificate with its key, to present on a TLS connection. It is read back from PKCS#12, because Windows' TLS does not take a key that lives
    /// only in memory. The caller disposes it.
    /// </summary>
    public X509Certificate2 WithKey()
    {
        using var joined = Certificate.CopyWithPrivateKey(_key);
        return X509CertificateLoader.LoadPkcs12(joined.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
    }

    /// <summary>Signs <paramref name="data"/> with the part's key (ECDSA, SHA-256): the proof of a call to the console that carries its own proof.</summary>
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
        Root.Dispose();
    }
}
