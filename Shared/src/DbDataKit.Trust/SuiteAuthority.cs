using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Hosting.Certificates;

namespace DbDataKit.Trust;

/// <summary>A certificate request the authority does not issue for; the message says why.</summary>
public sealed class SuiteIssueException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The suite's certificate authority, which the console holds: an ECDSA P-256 key and the self-signed root certificate every part keeps as its only trust
/// anchor for calls between parts. It issues each part's certificate (<see cref="Issue"/>) and signs the trust bundle (<see cref="Sign"/>).
/// Design: docs/suite-trust.md#the-suites-authority
/// </summary>
public sealed class SuiteAuthority : IDisposable
{
    /// <summary>How long the root is valid: long enough that no part outlives it in practice; a new root means every part joins again.</summary>
    public static readonly TimeSpan RootLifetime = TimeSpan.FromDays(3650);

    private readonly ECDsa _key;

    private SuiteAuthority(ECDsa key, X509Certificate2 root)
    {
        _key = key;
        Root = root;
    }

    /// <summary>The root certificate, without its key.</summary>
    public X509Certificate2 Root { get; }

    /// <summary>The SHA-256 of the root certificate, 64 lower-case hex digits.</summary>
    public string Fingerprint => CertificateFingerprint.Of(Root);

    /// <summary>A new authority for the console <paramref name="consoleId"/>, valid from now for <see cref="RootLifetime"/>.</summary>
    public static SuiteAuthority Create(string consoleId, DateTimeOffset now)
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(new X500DistinguishedName($"CN=DbDataKit suite authority {consoleId}"), key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign | X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        using var self = request.CreateSelfSigned(now.AddMinutes(-5), now.Add(RootLifetime));
        return new SuiteAuthority(key, X509CertificateLoader.LoadCertificate(self.RawData));
    }

    /// <summary>The authority as its store keeps it: the key (PKCS#8) and the root certificate, both in PEM.</summary>
    public string Export() => _key.ExportPkcs8PrivateKeyPem() + "\n" + Root.ExportCertificatePem() + "\n";

    /// <summary>The authority <see cref="Export"/> wrote; throws <see cref="InvalidDataException"/> when the text is not one.</summary>
    public static SuiteAuthority Load(string text)
    {
        var key = ECDsa.Create();
        try
        {
            key.ImportFromPem(text);
            var root = X509Certificate2.CreateFromPem(text);
            using var mine = root.GetECDsaPublicKey();
            if (mine is null || !mine.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(key.ExportSubjectPublicKeyInfo()))
                throw new InvalidDataException("The suite authority's key does not belong to its certificate.");
            return new SuiteAuthority(key, X509CertificateLoader.LoadCertificate(root.RawData));
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            key.Dispose();
            throw new InvalidDataException("The suite authority as stored cannot be read: " + ex.Message, ex);
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>
    /// A certificate for <paramref name="name"/> over the public key of <paramref name="signingRequest"/> (a PKCS#10 request in DER, signed with that key):
    /// the name as a URI, <paramref name="addresses"/> as DNS or IP names, client and server use, valid from now for <see cref="SuiteCredential.Lifetime"/>
    /// and never past the root. Throws <see cref="SuiteIssueException"/> for a request whose signature does not hold or whose key is not ECDSA P-256.
    /// </summary>
    public X509Certificate2 Issue(byte[] signingRequest, SuiteName name, IEnumerable<string> addresses, DateTimeOffset now)
    {
        CertificateRequest asked;
        try { asked = CertificateRequest.LoadSigningRequest(signingRequest, HashAlgorithmName.SHA256, CertificateRequestLoadOptions.Default); }
        catch (CryptographicException ex) { throw new SuiteIssueException("The certificate request is not a signed PKCS#10 request: " + ex.Message, ex); }
        using (var key = asked.PublicKey.GetECDsaPublicKey())
            if (key is null || key.KeySize != 256)
                throw new SuiteIssueException("The certificate request's key is not an ECDSA P-256 key.");

        var request = new CertificateRequest(new X500DistinguishedName("CN=" + Common(name)), asked.PublicKey, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(SuiteCertificates.ServerAuth), new Oid(SuiteCertificates.ClientAuth)], false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(asked.PublicKey, false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(Root, includeKeyIdentifier: true, includeIssuerAndSerial: false));
        var names = new SubjectAlternativeNameBuilder();
        names.AddUri(new Uri(name.ToString()));
        foreach (var address in addresses.Where(a => !string.IsNullOrWhiteSpace(a)).Distinct(StringComparer.OrdinalIgnoreCase))
            if (IPAddress.TryParse(address.Trim('[', ']'), out var ip)) names.AddIpAddress(ip);
            else names.AddDnsName(address);
        request.CertificateExtensions.Add(names.Build());

        var end = now.Add(SuiteCredential.Lifetime);
        if (end > Root.NotAfter) end = Root.NotAfter;
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7f;
        using var issued = request.Create(Root.SubjectName, X509SignatureGenerator.CreateForECDsa(_key), now.AddMinutes(-5), end, serial);
        return X509CertificateLoader.LoadCertificate(issued.RawData);
    }

    /// <summary>Signs <paramref name="data"/> with the authority's key (ECDSA, SHA-256): how the trust bundle is signed.</summary>
    public byte[] Sign(byte[] data) => _key.SignData(data, HashAlgorithmName.SHA256);

    /// <summary>Whether <paramref name="signature"/> over <paramref name="data"/> was made by the key of <paramref name="root"/>.</summary>
    public static bool Verify(X509Certificate2 root, byte[] data, byte[] signature)
    {
        using var key = root.GetECDsaPublicKey();
        return key is not null && key.VerifyData(data, signature, HashAlgorithmName.SHA256);
    }

    // a common name of at most 64 characters, as X.500 allows: the instance, which the URI name carries whole anyway
    private static string Common(SuiteName name) => (name.Kind + " " + name.Instance) is { Length: > 64 } longer ? longer[..64] : name.Kind + " " + name.Instance;

    public void Dispose()
    {
        _key.Dispose();
        Root.Dispose();
    }
}

/// <summary>Reading what a suite certificate says.</summary>
public static class SuiteCertificates
{
    public const string ServerAuth = "1.3.6.1.5.5.7.3.1";
    public const string ClientAuth = "1.3.6.1.5.5.7.3.2";
    private const string SubjectAlternativeName = "2.5.29.17";

    /// <summary>The suite name a certificate carries as its one <c>dbdatakit:</c> URI; null when it carries none, or more than one.</summary>
    public static SuiteName? NameOf(X509Certificate2 certificate)
    {
        List<string> uris;
        try { uris = [.. Uris(certificate).Where(u => u.StartsWith(SuiteName.Scheme + ":", StringComparison.Ordinal))]; }
        catch (AsnContentException) { return null; }
        return uris.Count == 1 ? SuiteName.Parse(uris[0]) : null;
    }

    /// <summary>The DNS and IP names a certificate carries, as the issuer was given them; a renewal keeps them.</summary>
    public static IReadOnlyList<string> AddressesOf(X509Certificate2 certificate)
    {
        var list = new List<string>();
        foreach (var extension in certificate.Extensions.OfType<X509SubjectAlternativeNameExtension>())
        {
            list.AddRange(extension.EnumerateDnsNames());
            list.AddRange(extension.EnumerateIPAddresses().Select(a => a.ToString()));
        }
        return list;
    }

    /// <summary>Whether the certificate may be used for both ends of a TLS connection.</summary>
    public static bool ForClientAndServer(X509Certificate2 certificate)
    {
        var uses = certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().SelectMany(e => e.EnhancedKeyUsages.Cast<Oid>()).Select(o => o.Value).ToList();
        return uses.Contains(ServerAuth) && uses.Contains(ClientAuth);
    }

    // the URIs of the subject alternative name: .NET reads DNS and IP names, and the URIs are read from the DER here
    private static IEnumerable<string> Uris(X509Certificate2 certificate)
    {
        var extension = certificate.Extensions[SubjectAlternativeName];
        if (extension is null) yield break;
        var reader = new AsnReader(extension.RawData, AsnEncodingRules.DER).ReadSequence();
        var uri = new Asn1Tag(TagClass.ContextSpecific, 6);
        while (reader.HasData)
        {
            var tag = reader.PeekTag();
            if (tag.HasSameClassAndValue(uri)) yield return reader.ReadCharacterString(UniversalTagNumber.IA5String, uri);
            else reader.ReadEncodedValue();
        }
    }
}
