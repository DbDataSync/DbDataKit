using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;

namespace DbDataKit.Host.Tests;

/// <summary>
/// A stand-in for Sigstore and GitHub's release workflow: a Fulcio root and a Rekor key made for the test, a <see cref="ReleaseTrust"/> that holds
/// them, and bundles signed as GitHub's artifact attestations sign a release: an in-toto statement of the subjects, a DSSE signature with a key whose
/// short-lived certificate names the workflow at its ref and commit, and a log entry with Rekor's signed entry timestamp.
/// </summary>
public sealed class TestSigstore : IDisposable
{
    /// <summary>The workflow the suite trusts, as the suite's own trust file names it.</summary>
    public static ReleaseSigner Suite => ReleaseTrust.Suite.Signer;

    /// <summary>The commit a test's release is built from, as its <c>images.json</c> records it; the workflow signs at it unless told otherwise.</summary>
    public const string Commit = "26d16513386ffaa790b1c32f927544f1322e4194";

    /// <summary>The ref of the main branch, where the workflow signs unless told otherwise.</summary>
    public const string Main = "refs/heads/main";

    private readonly ECDsa rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP384);
    private readonly ECDsa logKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly X509Certificate2 root;

    public TestSigstore(ReleaseSigner? signer = null)
    {
        var request = new CertificateRequest("O=sigstore.test, CN=sigstore", rootKey, HashAlgorithmName.SHA384);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        root = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddYears(-1), DateTimeOffset.UtcNow.AddYears(1));
        Signer = signer ?? Suite;
        Trust = ReleaseTrust.Parse(TrustJson(Signer).ToJsonString(), "the test's trust");
    }

    public ReleaseSigner Signer { get; }

    /// <summary>The trust a host of the test holds: the test's root and log, and <see cref="Signer"/>.</summary>
    public ReleaseTrust Trust { get; }

    /// <summary>The trust file (<c>dbdatakit-release-trust/1</c>) of the test, as <c>dist/release-trust.json</c> is written.</summary>
    public JsonObject TrustJson(ReleaseSigner signer) => new()
    {
        ["schema"] = ReleaseTrust.Schema,
        ["signer"] = new JsonObject
        {
            ["repository"] = signer.Repository, ["workflow"] = signer.Workflow, ["refs"] = new JsonArray([.. signer.Refs.Select(r => (JsonNode?)r)]), ["issuer"] = signer.Issuer,
        },
        ["certificate"] = Extensions(),
        ["sigstore"] = new JsonObject
        {
            ["mediaType"] = "application/vnd.dev.sigstore.trustedroot+json;version=0.1",
            ["tlogs"] = new JsonArray(new JsonObject
            {
                ["baseUrl"] = "https://rekor.sigstore.test",
                ["hashAlgorithm"] = "SHA2_256",
                ["publicKey"] = new JsonObject
                {
                    ["rawBytes"] = Convert.ToBase64String(logKey.ExportSubjectPublicKeyInfo()),
                    ["keyDetails"] = "PKIX_ECDSA_P256_SHA_256",
                    ["validFor"] = new JsonObject { ["start"] = "2020-01-01T00:00:00Z" },
                },
                ["logId"] = new JsonObject { ["keyId"] = Convert.ToBase64String(LogId) },
            }),
            ["certificateAuthorities"] = new JsonArray(new JsonObject
            {
                ["subject"] = new JsonObject { ["organization"] = "sigstore.test", ["commonName"] = "sigstore" },
                ["uri"] = "https://fulcio.sigstore.test",
                ["certChain"] = new JsonObject { ["certificates"] = new JsonArray(new JsonObject { ["rawBytes"] = Convert.ToBase64String(root.RawData) }) },
                ["validFor"] = new JsonObject { ["start"] = "2020-01-01T00:00:00Z" },
            }),
            ["ctlogs"] = new JsonArray(),
            ["timestampAuthorities"] = new JsonArray(),
        },
    };

    /// <summary>The Fulcio extensions of the suite's trust file, as a trust file writes them.</summary>
    public static JsonObject Extensions() => new()
    {
        ["issuer"] = ReleaseTrust.Suite.Extensions.Issuer,
        ["sourceRepositoryDigest"] = ReleaseTrust.Suite.Extensions.SourceRepositoryDigest,
        ["sourceRepositoryRef"] = ReleaseTrust.Suite.Extensions.SourceRepositoryRef,
    };

    private byte[] LogId => SHA256.HashData(logKey.ExportSubjectPublicKeyInfo());

    /// <summary>The subjects of files on disk, by their names and SHA-256.</summary>
    public static IEnumerable<(string Name, string Sha256)> Files(params string[] paths) =>
        paths.Select(p => (Path.GetFileName(p), Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(p)))));

    /// <summary>The subjects of images named <c>&lt;name&gt;@sha256:&lt;hex&gt;</c>, by their repository and digest.</summary>
    public static IEnumerable<(string Name, string Sha256)> Images(params string[] images) =>
        images.Where(i => i.Contains("@sha256:", StringComparison.Ordinal)).Select(i => (i[..i.IndexOf('@')], i[(i.IndexOf('@') + 8)..]));

    /// <summary>
    /// A bundle of the subjects given, signed by the workflow of <paramref name="by"/> (the trust's signer by default) on <paramref name="gitRef"/>
    /// (main by default) at <paramref name="commit"/> (<see cref="Commit"/> by default), and logged at <paramref name="at"/> (now by default);
    /// <paramref name="certificateRef"/> gives the certificate's ref extension another ref than its subject, and <paramref name="tamper"/> changes the
    /// statement after it was signed.
    /// </summary>
    public string Sign(IEnumerable<(string Name, string Sha256)> subjects, ReleaseSigner? by = null, DateTimeOffset? at = null, bool tamper = false, bool logged = true,
        string gitRef = Main, string commit = Commit, string? certificateRef = null)
    {
        by ??= Signer;
        var time = at ?? DateTimeOffset.UtcNow;
        var statement = new JsonObject
        {
            ["_type"] = "https://in-toto.io/Statement/v1",
            ["subject"] = new JsonArray([.. subjects.Select(s => (JsonNode)new JsonObject { ["name"] = s.Name, ["digest"] = new JsonObject { ["sha256"] = s.Sha256 } })]),
            ["predicateType"] = "https://slsa.dev/provenance/v1",
            ["predicate"] = new JsonObject(),
        };
        var payload = Encoding.UTF8.GetBytes(statement.ToJsonString());
        const string type = "application/vnd.in-toto+json";
        byte[] pae = [.. Encoding.UTF8.GetBytes($"DSSEv1 {type.Length} {type} {payload.Length} "), .. payload];
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var signature = key.SignData(pae, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        using var leaf = Leaf(key, by, gitRef, certificateRef ?? gitRef, commit, time);
        if (tamper) payload = Encoding.UTF8.GetBytes(statement.ToJsonString().Replace("\"_type\"", " \"_type\"", StringComparison.Ordinal));

        var body = new JsonObject
        {
            ["apiVersion"] = "0.0.1",
            ["kind"] = "dsse",
            ["spec"] = new JsonObject
            {
                ["envelopeHash"] = new JsonObject { ["algorithm"] = "sha256", ["value"] = "00" },
                ["payloadHash"] = new JsonObject { ["algorithm"] = "sha256", ["value"] = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(statement.ToJsonString()))) },
                ["signatures"] = new JsonArray(new JsonObject { ["signature"] = Convert.ToBase64String(signature), ["verifier"] = Convert.ToBase64String(Encoding.UTF8.GetBytes(leaf.ExportCertificatePem())) }),
            },
        };
        var canonical = Convert.ToBase64String(Encoding.UTF8.GetBytes(body.ToJsonString()));
        var integrated = time.ToUnixTimeSeconds();
        const long index = 1234;
        var set = logKey.SignData(Encoding.UTF8.GetBytes($"{{\"body\":\"{canonical}\",\"integratedTime\":{integrated},\"logID\":\"{Convert.ToHexStringLower(LogId)}\",\"logIndex\":{index}}}"),
            HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
        var entries = new JsonArray();
        if (logged)
            entries.Add(new JsonObject
            {
                ["logIndex"] = index.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["logId"] = new JsonObject { ["keyId"] = Convert.ToBase64String(LogId) },
                ["kindVersion"] = new JsonObject { ["kind"] = "dsse", ["version"] = "0.0.1" },
                ["integratedTime"] = integrated.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["inclusionPromise"] = new JsonObject { ["signedEntryTimestamp"] = Convert.ToBase64String(set) },
                ["canonicalizedBody"] = canonical,
            });
        return new JsonObject
        {
            ["mediaType"] = "application/vnd.dev.sigstore.bundle.v0.3+json",
            ["verificationMaterial"] = new JsonObject
            {
                ["certificate"] = new JsonObject { ["rawBytes"] = Convert.ToBase64String(leaf.RawData) },
                ["tlogEntries"] = entries,
            },
            ["dsseEnvelope"] = new JsonObject
            {
                ["payload"] = Convert.ToBase64String(payload),
                ["payloadType"] = type,
                ["signatures"] = new JsonArray(new JsonObject { ["sig"] = Convert.ToBase64String(signature) }),
            },
        }.ToJsonString();
    }

    /// <summary>Writes a bundle of <paramref name="subjects"/> as the release's attestation in <paramref name="folder"/>, signed on <paramref name="gitRef"/> at <paramref name="commit"/>.</summary>
    public string SignInto(string folder, IEnumerable<(string Name, string Sha256)> subjects, string gitRef = Main, string commit = Commit)
    {
        var path = Path.Combine(folder, ReleaseTrust.BundleFile);
        File.WriteAllText(path, Sign(subjects, gitRef: gitRef, commit: commit));
        return path;
    }

    // Fulcio's certificate: ten minutes, code signing, the workflow at its ref as the subject's URI, and as UTF8Strings GitHub's token service as the
    // issuer, the ref and the commit
    private X509Certificate2 Leaf(ECDsa key, ReleaseSigner by, string gitRef, string certificateRef, string commit, DateTimeOffset time)
    {
        var request = new CertificateRequest("", key, HashAlgorithmName.SHA256);
        var san = new AsnWriter(AsnEncodingRules.DER);
        using (san.PushSequence()) san.WriteCharacterString(UniversalTagNumber.IA5String, $"{by.WorkflowUri}@{gitRef}", new Asn1Tag(TagClass.ContextSpecific, 6));
        request.CertificateExtensions.Add(new X509Extension("2.5.29.17", san.Encode(), true));
        var extensions = ReleaseTrust.Suite.Extensions;
        foreach (var (oid, value) in new[] { (extensions.Issuer, by.Issuer), (extensions.SourceRepositoryRef, certificateRef), (extensions.SourceRepositoryDigest, commit) })
        {
            var text = new AsnWriter(AsnEncodingRules.DER);
            text.WriteCharacterString(UniversalTagNumber.UTF8String, value);
            request.CertificateExtensions.Add(new X509Extension(oid, text.Encode(), false));
        }
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.3")], false));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        var serial = RandomNumberGenerator.GetBytes(16);
        serial[0] &= 0x7f;
        return request.Create(root.SubjectName, X509SignatureGenerator.CreateForECDsa(rootKey), time.AddMinutes(-1), time.AddMinutes(9), serial);
    }

    public void Dispose()
    {
        root.Dispose();
        rootKey.Dispose();
        logKey.Dispose();
    }
}
