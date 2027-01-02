using System.Formats.Asn1;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DbDataKit.Hosting.Certificates;

namespace DbDataKit.Trust;

/// <summary>A certificate request the authority does not issue for; the message says why.</summary>
public sealed class SuiteIssueException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The one clock tolerance of the suite's trust: every certificate's start is backdated by it, and every check of a time allows it.</summary>
public static class SuiteClock
{
    public static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);
}

/// <summary>
/// The suite's root: an ECDSA P-256 key and its self-signed certificate. The certificate is the one trust anchor every peer keeps, and a join command
/// pins its fingerprint. The key signs two keys only, the issuing key and the policy key (<see cref="MakeAuthority"/>), and is then kept only in a
/// passphrase-sealed export (<see cref="ExportSealed"/>), off the console's volume. With the export a person replaces a stolen issuing or policy key and
/// no peer joins again.
/// Design: docs/suite-trust.md#the-suites-authority
/// </summary>
public sealed class SuiteRoot : IDisposable
{
    /// <summary>How long the root, and the keys it signs, are valid.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromDays(3650);

    private readonly ECDsa _key;

    private SuiteRoot(ECDsa key, X509Certificate2 certificate)
    {
        _key = key;
        Certificate = certificate;
    }

    public X509Certificate2 Certificate { get; }

    /// <summary>The SHA-256 of the root certificate: the fingerprint a join command pins.</summary>
    public string Fingerprint => CertificateFingerprint.Of(Certificate);

    /// <summary>The suite's trust domain, which the root's certificate carries.</summary>
    public string TrustDomain => SuiteCertificates.TrustDomainOf(Certificate) ?? throw new InvalidDataException("The suite's root names no trust domain.");

    /// <summary>
    /// A new root for the trust domain <paramref name="trustDomain"/> (<see cref="SuiteTrustDomain"/>), which its certificate carries as its one URI,
    /// <c>spiffe://&lt;trust domain&gt;</c>: every peer reads the suite's trust domain from the root it pins. Throws <see cref="ArgumentException"/> for a
    /// name that is not a trust domain.
    /// </summary>
    public static SuiteRoot Create(string consoleId, DateTimeOffset now, string trustDomain)
    {
        if (SuiteTrustDomain.Problem(trustDomain) is { } problem) throw new ArgumentException(char.ToUpperInvariant(problem[0]) + problem[1..] + ".", nameof(trustDomain));
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest(new X500DistinguishedName("CN=" + Named($"DbDataKit suite root {KeyTag(key)} {consoleId}")), key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, 1, true));
        request.CertificateExtensions.Add(SuiteCertificates.AlternativeNames([SuiteTrustDomain.Uri(trustDomain)], new SubjectAlternativeNameBuilder()));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        using var self = request.CreateSelfSigned(now - SuiteClock.Tolerance, now.Add(Lifetime));
        return new SuiteRoot(key, X509CertificateLoader.LoadCertificate(self.RawData));
    }

    /// <summary>
    /// A new issuing key and policy key, each with a certificate this root signs: the issuing key's may sign peers' certificates (a CA with no CA under
    /// it), the policy key's may sign the published policy and nothing else (no CA). They end with the root. The root also signs their key list,
    /// numbered <paramref name="number"/>, which names <paramref name="publisher"/> as the publisher key (<see cref="SuiteKeyList"/>).
    /// </summary>
    public SuiteAuthority MakeAuthority(DateTimeOffset now, long number = 1, string? publisher = null)
    {
        var issuingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var policyKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var issuing = Sign(issuingKey, "DbDataKit suite issuing key", ca: true, now);
        var policy = Sign(policyKey, "DbDataKit suite policy key", ca: false, now);
        return new SuiteAuthority(X509CertificateLoader.LoadCertificate(Certificate.RawData), issuingKey, issuing, policyKey, policy)
        {
            KeyList = SuiteKeyList.Sign(_key, Certificate, number, issuing, policy, publisher, now),
        };
    }

    /// <summary>
    /// The key list of <paramref name="authority"/>'s keys signed again, numbered <paramref name="number"/>, naming <paramref name="publisher"/>: for an
    /// issuer that changes its publisher key without replacing the other keys (a test's).
    /// </summary>
    public string SignKeyList(SuiteAuthority authority, long number, string? publisher, DateTimeOffset now) =>
        SuiteKeyList.Sign(_key, Certificate, number, authority.Issuing, authority.Policy, publisher, now);

    private X509Certificate2 Sign(ECDsa key, string name, bool ca, DateTimeOffset now)
    {
        var request = new CertificateRequest(new X500DistinguishedName("CN=" + Named($"{name} {KeyTag(key)}")), key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(ca, ca, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(ca ? X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign : X509KeyUsageFlags.DigitalSignature, true));
        if (!ca)
        {
            var names = new SubjectAlternativeNameBuilder();
            names.AddUri(new Uri(SuiteCertificates.PolicyKey));
            request.CertificateExtensions.Add(names.Build());
        }
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(request.PublicKey, false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(Certificate, includeKeyIdentifier: true, includeIssuerAndSerial: false));
        using var signed = request.Create(Certificate.SubjectName, X509SignatureGenerator.CreateForECDsa(_key), now - SuiteClock.Tolerance, Certificate.NotAfter, Serial());
        return X509CertificateLoader.LoadCertificate(signed.RawData);
    }

    /// <summary>The root as the console keeps it until it is exported: its key (PKCS#8) and certificate in PEM.</summary>
    public string Export() => _key.ExportPkcs8PrivateKeyPem() + "\n" + Certificate.ExportCertificatePem() + "\n";

    /// <summary>The root sealed under <paramref name="passphrase"/>: its key as encrypted PKCS#8 (AES-256, PBKDF2 with SHA-256) and its certificate, in PEM.</summary>
    public string ExportSealed(string passphrase) =>
        _key.ExportEncryptedPkcs8PrivateKeyPem(passphrase, new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000)) + "\n" + Certificate.ExportCertificatePem() + "\n";

    /// <summary>The root <see cref="Export"/> or <see cref="ExportSealed"/> wrote; throws <see cref="InvalidDataException"/> when the text or the passphrase is not right.</summary>
    public static SuiteRoot Load(string text, string? passphrase = null)
    {
        var key = ECDsa.Create();
        try
        {
            if (passphrase is null) key.ImportFromPem(text);
            else key.ImportFromEncryptedPem(text, passphrase);
            using var certificate = X509Certificate2.CreateFromPem(text);
            SuiteCertificates.RequireKey(certificate, key, "The suite root's key does not belong to its certificate.");
            return new SuiteRoot(key, X509CertificateLoader.LoadCertificate(certificate.RawData));
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            key.Dispose();
            throw new InvalidDataException((passphrase is null ? "The suite root cannot be read: " : "The suite root cannot be opened (a wrong passphrase, or not a root export): ") + ex.Message, ex);
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>
    /// The first 16 hex digits of the key's identifier, which each certificate the suite's authority holds carries in its name. Windows finds a
    /// certificate's issuer among the machine's certificate stores by name, and .NET adds the issuing key's certificate and the root to the machine's
    /// intermediate store when a peer presents its certificate there; if every suite's certificates had one name, a machine that met many suites (or
    /// many replaced keys) would try each as an issuer, and Windows gives up building the chain.
    /// Design: docs/suite-trust.md#the-suites-authority
    /// </summary>
    internal static string KeyTag(ECDsa key) =>
        new X509SubjectKeyIdentifierExtension(new PublicKey(key), false).SubjectKeyIdentifier![..16].ToLowerInvariant();

    // a common name of at most 64 characters, as X.500 allows
    private static string Named(string name) => name.Length > 64 ? name[..64] : name;

    internal static byte[] Serial()
    {
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7f;
        serial[0] |= 0x01;
        return serial;
    }

    public void Dispose()
    {
        _key.Dispose();
        Certificate.Dispose();
    }
}

/// <summary>
/// The keys the console holds for the suite: the issuing key, which issues every peer's certificate (<see cref="Issue"/>), and the policy key, which
/// signs the published policy (<see cref="SignPolicy"/>), each with the certificate the root signed for it. Neither can make the other or a new root.
/// Design: docs/suite-trust.md#the-suites-authority
/// </summary>
public sealed class SuiteAuthority : IDisposable
{
    private readonly ECDsa _issuingKey;
    private readonly ECDsa _policyKey;

    internal SuiteAuthority(X509Certificate2 root, ECDsa issuingKey, X509Certificate2 issuing, ECDsa policyKey, X509Certificate2 policy)
    {
        Root = root;
        _issuingKey = issuingKey;
        Issuing = issuing;
        _policyKey = policyKey;
        Policy = policy;
    }

    /// <summary>The root certificate.</summary>
    public X509Certificate2 Root { get; }

    /// <summary>The issuing key's certificate, signed by the root.</summary>
    public X509Certificate2 Issuing { get; }

    /// <summary>The policy key's certificate, signed by the root.</summary>
    public X509Certificate2 Policy { get; }

    /// <summary>The SHA-256 of the root certificate, 64 lower-case hex digits.</summary>
    public string Fingerprint => CertificateFingerprint.Of(Root);

    /// <summary>The suite's trust domain, which the root's certificate carries; every name this authority issues for is in it.</summary>
    public string TrustDomain => SuiteCertificates.TrustDomainOf(Root) ?? throw new InvalidDataException("The suite's root names no trust domain.");

    /// <summary>
    /// The key list of these keys, as the root signed it when it made them (<see cref="SuiteKeyList"/>); null for keys stored before the signer kept
    /// one, which sign no policy a peer takes.
    /// </summary>
    public string? KeyList { get; set; }

    private sealed record Stored(string? Root, string? Issuing, string? IssuingKey, string? Policy, string? PolicyKey, string? KeyList = null);

    /// <summary>The two keys, three certificates and the key list, as the signer's store keeps them (JSON of PEM texts).</summary>
    public string Export() => JsonSerializer.Serialize(new Stored(Root.ExportCertificatePem(), Issuing.ExportCertificatePem(), _issuingKey.ExportPkcs8PrivateKeyPem(),
        Policy.ExportCertificatePem(), _policyKey.ExportPkcs8PrivateKeyPem(), KeyList));

    /// <summary>What <see cref="Export"/> wrote; throws <see cref="InvalidDataException"/> when it is not that.</summary>
    public static SuiteAuthority Load(string text)
    {
        ECDsa? issuingKey = null, policyKey = null;
        try
        {
            var stored = JsonSerializer.Deserialize<Stored>(text) ?? throw new InvalidDataException("The suite's keys as stored are empty.");
            using var root = X509Certificate2.CreateFromPem(stored.Root);
            using var issuing = X509Certificate2.CreateFromPem(stored.Issuing);
            using var policy = X509Certificate2.CreateFromPem(stored.Policy);
            issuingKey = ECDsa.Create();
            issuingKey.ImportFromPem(stored.IssuingKey);
            policyKey = ECDsa.Create();
            policyKey.ImportFromPem(stored.PolicyKey);
            SuiteCertificates.RequireKey(issuing, issuingKey, "The suite's issuing key does not belong to its certificate.");
            SuiteCertificates.RequireKey(policy, policyKey, "The suite's policy key does not belong to its certificate.");
            return new SuiteAuthority(Copy(root), issuingKey, Copy(issuing), policyKey, Copy(policy)) { KeyList = stored.KeyList };
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException or JsonException or InvalidDataException)
        {
            issuingKey?.Dispose();
            policyKey?.Dispose();
            throw new InvalidDataException("The suite's keys as stored cannot be read: " + ex.Message, ex);
        }

        static X509Certificate2 Copy(X509Certificate2 c) => X509CertificateLoader.LoadCertificate(c.RawData);
    }

    /// <summary>The longest certificate request taken, in base64: a P-256 request is about 250 bytes.</summary>
    public const int MaxRequestText = 2048;

    /// <summary>Null when <paramref name="base64"/> is a request <see cref="Issue"/> takes (a signed PKCS#10 request for an ECDSA P-256 key); otherwise why not.</summary>
    public static string? RequestProblem(string? base64)
    {
        if (base64 is null || base64.Length > MaxRequestText) return "the certificate request is missing or too long";
        try
        {
            _ = Read(Convert.FromBase64String(base64));
            return null;
        }
        catch (FormatException) { return "the certificate request is not base64"; }
        catch (SuiteIssueException ex) { return ex.Message.TrimEnd('.'); }
    }

    private static CertificateRequest Read(byte[] signingRequest)
    {
        CertificateRequest asked;
        try { asked = CertificateRequest.LoadSigningRequest(signingRequest, HashAlgorithmName.SHA256, CertificateRequestLoadOptions.Default); }
        catch (CryptographicException ex) { throw new SuiteIssueException("the certificate request is not a signed PKCS#10 request: " + ex.Message, ex); }
        using var key = asked.PublicKey.GetECDsaPublicKey();
        if (key is null || key.KeySize != 256) throw new SuiteIssueException("the certificate request's key is not an ECDSA P-256 key");
        return asked;
    }

    /// <summary>
    /// A certificate for <paramref name="name"/> over the public key of <paramref name="signingRequest"/> (a PKCS#10 request in DER, signed with that key):
    /// the name as a URI (its SPIFFE ID), <paramref name="addresses"/> as DNS or IP names, <paramref name="ceiling"/> (the role names the join allowed; none for a peer
    /// with no roles) as a second URI (<see cref="SuiteCertificates.CeilingScheme"/>), client and server use, valid for <see cref="SuiteCredential.Lifetime"/> from <see cref="SuiteClock.Tolerance"/>
    /// before now and never past the issuing key. Throws <see cref="SuiteIssueException"/> for a request whose signature does not hold or whose key is
    /// not ECDSA P-256, and for a name of another trust domain than the root's.
    /// </summary>
    public X509Certificate2 Issue(byte[] signingRequest, SuiteName name, IEnumerable<string> addresses, IReadOnlyList<string> ceiling, DateTimeOffset now)
    {
        if (name.Domain != TrustDomain) throw new SuiteIssueException($"{name} is not in the suite's trust domain {TrustDomain}");
        var asked = Read(signingRequest);
        var request = new CertificateRequest(new X500DistinguishedName("CN=" + Common(name)), asked.PublicKey, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid(SuiteCertificates.ServerAuth), new Oid(SuiteCertificates.ClientAuth)], false));
        request.CertificateExtensions.Add(new X509SubjectKeyIdentifierExtension(asked.PublicKey, false));
        request.CertificateExtensions.Add(X509AuthorityKeyIdentifierExtension.CreateFromCertificate(Issuing, includeKeyIdentifier: true, includeIssuerAndSerial: false));
        var names = new SubjectAlternativeNameBuilder();
        foreach (var address in addresses.Where(a => !string.IsNullOrWhiteSpace(a)).Distinct(StringComparer.OrdinalIgnoreCase))
            if (IPAddress.TryParse(address.Trim('[', ']'), out var ip)) names.AddIpAddress(ip);
            else names.AddDnsName(address);
        string[] uris = SuiteCertificates.CeilingUri(ceiling) is { } roles ? [name.ToString(), roles.OriginalString] : [name.ToString()];
        request.CertificateExtensions.Add(SuiteCertificates.AlternativeNames(uris, names));

        var end = now.Add(SuiteCredential.Lifetime);
        if (end > Issuing.NotAfter) end = Issuing.NotAfter;
        using var issued = request.Create(Issuing.SubjectName, X509SignatureGenerator.CreateForECDsa(_issuingKey), now - SuiteClock.Tolerance, end, SuiteRoot.Serial());
        return X509CertificateLoader.LoadCertificate(issued.RawData);
    }

    /// <summary>Signs <paramref name="data"/> with the policy key (ECDSA, SHA-256): how the published policy is signed.</summary>
    public byte[] SignPolicy(byte[] data) => _policyKey.SignData(data, HashAlgorithmName.SHA256);

    // a common name of at most 64 characters, as X.500 allows: the URI name carries the whole name anyway
    private static string Common(SuiteName name) => (name.Kind + " " + name.Instance) is { Length: > 64 } longer ? longer[..64] : name.Kind + " " + name.Instance;

    public void Dispose()
    {
        _issuingKey.Dispose();
        _policyKey.Dispose();
        Root.Dispose();
        Issuing.Dispose();
        Policy.Dispose();
    }
}

/// <summary>Reading what a suite certificate says.</summary>
public static class SuiteCertificates
{
    public const string ServerAuth = "1.3.6.1.5.5.7.3.1";
    public const string ClientAuth = "1.3.6.1.5.5.7.3.2";

    /// <summary>
    /// The URI the policy key's certificate carries, and the scheme of the URI that carries a peer's role ceiling (<c>dbdatakit-ceiling:admin,operator</c>).
    /// Both are names in the subject alternative name rather than private object ids: an id under the UUID arc (2.25) has an arc wider than 32 bits,
    /// which Windows cannot turn into text, so reading such a certificate's extensions throws there.
    /// Design: docs/suite-trust.md#a-trusted-suite-peers-certificate
    /// </summary>
    public const string PolicyKey = "dbdatakit-policy:key";

    /// <inheritdoc cref="PolicyKey"/>
    public const string CeilingScheme = "dbdatakit-ceiling";

    private const string SubjectAlternativeName = "2.5.29.17";

    /// <summary>The suite name a certificate carries; null when it carries none, or any URI but its name and its ceiling (<see cref="ReadName"/>).</summary>
    public static SuiteName? NameOf(X509Certificate2 certificate) => ReadName(certificate, out _);

    /// <summary>
    /// The suite name a certificate carries, or null with why it carries none. A suite certificate carries exactly one name, its SPIFFE ID, and at
    /// most one role ceiling (<see cref="CeilingScheme"/>); a certificate with any other URI, of any scheme, is refused, and so is one that names a
    /// peer the way an earlier release did.
    /// </summary>
    public static SuiteName? ReadName(X509Certificate2 certificate, out string? problem)
    {
        List<string> uris;
        try { uris = [.. Uris(certificate)]; }
        catch (AsnContentException) { problem = "its certificate's names cannot be read"; return null; }
        var names = uris.Where(u => !u.StartsWith(CeilingScheme + ":", StringComparison.Ordinal)).ToList();
        if (names.Count == 0) { problem = "its certificate names no peer of the suite"; return null; }
        if (names.Count > 1 || uris.Count - names.Count > 1)
        {
            problem = $"its certificate carries the URIs {string.Join(", ", uris)}, and a suite certificate carries exactly one name and at most one role ceiling";
            return null;
        }
        var name = SuiteName.Read(names[0], out var why);
        problem = name is null ? "its certificate names no peer of the suite: " + why : null;
        return name;
    }

    /// <summary>The trust domain a root's certificate carries as its one URI (<c>spiffe://suite.example.com</c>); null when it carries none.</summary>
    public static string? TrustDomainOf(X509Certificate2 root)
    {
        List<string> uris;
        try { uris = [.. Uris(root)]; }
        // recovery: a root whose names cannot be read names no trust domain, which every caller refuses
        catch (AsnContentException) { return null; }
        return uris.Count == 1 ? SuiteTrustDomain.Parse(uris[0]) : null;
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

    /// <summary>The role names of the ceiling the certificate carries (the join's); empty when it carries none.</summary>
    public static IReadOnlyList<string> CeilingOf(X509Certificate2 certificate)
    {
        List<string> uris;
        try { uris = [.. Uris(certificate).Where(u => u.StartsWith(CeilingScheme + ":", StringComparison.Ordinal))]; }
        catch (AsnContentException) { return []; }
        return uris.Count == 1 ? [.. uris[0][(CeilingScheme.Length + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries)] : [];
    }

    // the ceiling as one URI, the role names separated by commas; none for a peer with no roles
    internal static Uri? CeilingUri(IReadOnlyList<string> roles)
    {
        if (roles.Count == 0) return null;
        foreach (var role in roles)
            if (role.Length == 0 || !role.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
                throw new ArgumentException($"'{role}' is not a role name: a role name is letters, digits, '-' and '_'.", nameof(roles));
        return new Uri(CeilingScheme + ":" + string.Join(',', roles));
    }

    /// <summary>
    /// The subject alternative names <paramref name="uris"/>, written byte for byte as given, followed by the DNS and IP names of
    /// <paramref name="others"/>. A URI is not passed through <see cref="System.Uri"/>, which rewrites it (<c>spiffe://suite.example.com</c> would
    /// carry a trailing <c>/</c>), so the URI in the certificate is the suite name's text exactly and a peer compares it as a string.
    /// </summary>
    internal static X509Extension AlternativeNames(IReadOnlyList<string> uris, SubjectAlternativeNameBuilder others)
    {
        var rest = new AsnReader(others.Build().RawData, AsnEncodingRules.DER).ReadSequence();
        var writer = new AsnWriter(AsnEncodingRules.DER);
        using (writer.PushSequence())
        {
            foreach (var uri in uris) writer.WriteCharacterString(UniversalTagNumber.IA5String, uri, new Asn1Tag(TagClass.ContextSpecific, 6));
            while (rest.HasData) writer.WriteEncodedValue(rest.ReadEncodedValue().Span);
        }
        return new X509Extension(SubjectAlternativeName, writer.Encode(), false);
    }

    /// <summary>Whether the certificate may be used for both ends of a TLS connection.</summary>
    public static bool ForClientAndServer(X509Certificate2 certificate) => Uses(certificate) is var uses && uses.Contains(ServerAuth) && uses.Contains(ClientAuth);

    /// <summary>Whether the certificate is a policy key's.</summary>
    public static bool ForPolicy(X509Certificate2 certificate)
    {
        try { return Uris(certificate).Contains(PolicyKey, StringComparer.Ordinal); }
        catch (AsnContentException) { return false; }
    }

    private static List<string?> Uses(X509Certificate2 certificate) =>
        [.. certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().SelectMany(e => e.EnhancedKeyUsages.Cast<Oid>()).Select(o => o.Value)];

    internal static void RequireKey(X509Certificate2 certificate, ECDsa key, string message)
    {
        using var own = certificate.GetECDsaPublicKey();
        if (own is null || !own.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(key.ExportSubjectPublicKeyInfo())) throw new InvalidDataException(message);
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
