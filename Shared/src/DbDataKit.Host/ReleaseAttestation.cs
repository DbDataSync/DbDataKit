using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.Pkcs;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Nodes;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;

namespace DbDataKit.Host;

/// <summary>
/// Checks a release's attestation, a Sigstore bundle (<c>application/vnd.dev.sigstore.bundle.v0.3+json</c>, as GitHub's artifact attestations write
/// it), against a <see cref="ReleaseTrust"/>, with nothing but the bundle and the trust: no call to GitHub or to Sigstore. The bundle is accepted when
/// <list type="number">
/// <item>its transparency log entry checks: Rekor's signed entry timestamp, or an inclusion proof up to a checkpoint the log signed together with a
/// timestamp authority's token over the signature; that gives the time the release was signed;</item>
/// <item>its certificate chains to a trusted Fulcio authority and was valid at that time, for code signing;</item>
/// <item>the certificate names the trust's workflow, issued by GitHub's token service; its ref extension is the ref its subject names, and that ref
/// is one the trust names, or the commit extension is a commit the trust lists;</item>
/// <item>the in-toto statement's DSSE signature checks with the certificate's key, and the log entry is of that signature and statement.</item>
/// </list>
/// It returns the statement's subjects and the commit and ref the workflow ran at; whoever asked then looks for its file's or image's digest among
/// them, and for the commit of its release.
/// Design: docs/host-service.md#signed-releases
/// </summary>
public static class ReleaseAttestation
{
    private const string InTotoPayloadType = "application/vnd.in-toto+json";
    private const string CodeSigning = "1.3.6.1.5.5.7.3.3";

    /// <summary>Reads and checks the bundle at <paramref name="path"/>; a bundle that does not check fails naming the file and what is wrong.</summary>
    public static AttestedSubjects Verify(string path, ReleaseTrust trust)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full)) throw new HostSettingsException($"{full}: the release's attestation is not there.");
        return Verify(File.ReadAllText(full), trust, full);
    }

    /// <summary>Checks the bundle <paramref name="json"/>, named <paramref name="source"/> in what it says.</summary>
    public static AttestedSubjects Verify(string json, ReleaseTrust trust, string source)
    {
        try
        {
            return Check(JsonNode.Parse(json) ?? throw Refused("it is empty"), trust, source);
        }
        catch (BundleException e)
        {
            throw new HostSettingsException($"{source}: {e.Message} The host trusts only a release attested by {trust.Describe()}.", e);
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or FormatException or InvalidOperationException or CryptographicException or ArgumentException or AsnContentException
            // a bundle is read as it comes: a missing member is a null the next step trips on
            or NullReferenceException or InvalidCastException or OverflowException)
        {
            throw new HostSettingsException($"{source} is not a Sigstore bundle the host can read ({e.Message}). The host trusts only a release attested by {trust.Describe()}.", e);
        }
    }

    private static AttestedSubjects Check(JsonNode bundle, ReleaseTrust trust, string source)
    {
        if ((string?)bundle["mediaType"] is not { } media || !media.StartsWith("application/vnd.dev.sigstore.bundle", StringComparison.Ordinal))
            throw Refused("it is not a Sigstore bundle (no `mediaType` application/vnd.dev.sigstore.bundle...).");
        var material = bundle["verificationMaterial"] ?? throw Refused("it has no verification material.");
        var leafBytes = (string?)material["certificate"]?["rawBytes"] ?? (string?)material["x509CertificateChain"]?["certificates"]?[0]?["rawBytes"]
            ?? throw Refused("it has no signing certificate.");
        using var leaf = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(leafBytes));
        var envelope = bundle["dsseEnvelope"] ?? throw Refused("it holds no DSSE envelope, so it signs no in-toto statement.");
        if ((string?)envelope["payloadType"] != InTotoPayloadType) throw Refused($"its envelope's payload is '{(string?)envelope["payloadType"]}', not an in-toto statement.");
        var payload = Convert.FromBase64String((string)envelope["payload"]!);
        var signatures = envelope["signatures"]?.AsArray() ?? [];
        if (signatures.Count != 1) throw Refused($"its envelope has {signatures.Count} signatures, and a release's has one.");
        var signature = Convert.FromBase64String((string)signatures[0]!["sig"]!);
        var pae = Pae(InTotoPayloadType, payload);

        using (var key = leaf.GetECDsaPublicKey() ?? throw Refused("its certificate's key is not an ECDSA key."))
            if (!key.VerifyData(pae, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence))
                throw Refused("its signature does not match its statement: the statement was changed after it was signed.");
        var (identity, commit, gitRef, byCommit) = CheckIdentity(leaf, trust);

        // the time it was signed, from the log or a timestamp authority: the certificate lives ten minutes, and must have been valid then
        foreach (var time in SignedTimes(material, trust, pae, payload, signature)) CheckChain(leaf, trust, time);
        return new AttestedSubjects(source, Subjects(payload)) { Identity = identity, Commit = commit, Ref = gitRef, ByListedCommit = byCommit };
    }

    // DSSE's pre-authentication encoding, what the signature is over
    private static byte[] Pae(string type, byte[] payload)
    {
        var head = Encoding.UTF8.GetBytes($"DSSEv1 {Encoding.UTF8.GetByteCount(type)} {type} {payload.Length} ");
        return [.. head, .. payload];
    }

    private static List<DateTimeOffset> SignedTimes(JsonNode material, ReleaseTrust trust, byte[] pae, byte[] payload, byte[] signature)
    {
        var entries = material["tlogEntries"]?.AsArray() ?? [];
        if (entries.Count == 0) throw Refused("it has no transparency log entry, so nothing shows when it was signed.");
        var tsaTimes = TimestampTimes(material, trust, signature);
        var times = new List<DateTimeOffset>();
        var logged = false;
        foreach (var entry in entries)
        {
            var keyId = Convert.FromBase64String((string)entry!["logId"]!["keyId"]!);
            var log = trust.Logs.FirstOrDefault(l => l.KeyId.AsSpan().SequenceEqual(keyId))
                ?? throw Refused($"its log entry is in a log the trust does not hold (key {Convert.ToHexStringLower(keyId)}).");
            var body = Convert.FromBase64String((string)entry["canonicalizedBody"]!);
            if (!BodyIsOf(body, pae, payload, signature)) throw Refused("its log entry is not of its signature and statement.");
            if (entry["inclusionPromise"]?["signedEntryTimestamp"] is { } promise)
            {
                var integrated = long.Parse((string)entry["integratedTime"]!, System.Globalization.CultureInfo.InvariantCulture);
                var signed = Encoding.UTF8.GetBytes(
                    $"{{\"body\":\"{(string)entry["canonicalizedBody"]!}\",\"integratedTime\":{integrated},\"logID\":\"{Convert.ToHexStringLower(keyId)}\",\"logIndex\":{long.Parse((string)entry["logIndex"]!, System.Globalization.CultureInfo.InvariantCulture)}}}");
                if (!VerifyLog(log, signed, Convert.FromBase64String((string)promise!)))
                    throw Refused("its log entry's signed timestamp does not check with the log's key.");
                var time = DateTimeOffset.FromUnixTimeSeconds(integrated);
                if (!ReleaseTrust.Covers(log.ValidFor, time)) throw Refused($"its log entry is dated {time:u}, when the log's key was not in use.");
                times.Add(time);
                logged = true;
            }
            else if (entry["inclusionProof"] is { } proof)
            {
                CheckInclusion(proof, body, log);
                logged = true;
            }
        }
        if (!logged) throw Refused("its log entry has neither a signed timestamp nor an inclusion proof.");
        times.AddRange(tsaTimes);
        if (times.Count == 0) throw Refused("nothing in it shows when it was signed: no signed log timestamp and no timestamp authority's token.");
        return times;
    }

    // Does the log's entry record this signature over this statement? Rekor's kinds each keep the two in their own place.
    private static bool BodyIsOf(byte[] body, byte[] pae, byte[] payload, byte[] signature)
    {
        var node = JsonNode.Parse(body)!;
        var spec = node["spec"]!;
        var sig = Convert.ToBase64String(signature);
        var payloadHex = Convert.ToHexStringLower(SHA256.HashData(payload));
        var paeHex = Convert.ToHexStringLower(SHA256.HashData(pae));
        switch ((string?)node["kind"], (string?)node["apiVersion"])
        {
            case ("intoto", _):
                var content = spec["content"]!;
                return (string?)content["payloadHash"]?["value"] == payloadHex &&
                    content["envelope"]!["signatures"]!.AsArray().Any(s => Encoding.UTF8.GetString(Convert.FromBase64String((string)s!["sig"]!)) == sig);
            case ("dsse", "0.0.1"):
                return (string?)spec["payloadHash"]?["value"] == payloadHex && spec["signatures"]!.AsArray().Any(s => (string?)s!["signature"] == sig);
            case ("dsse", _):
                var v2 = spec["dsseV002"]!;
                return (string?)v2["payloadHash"]?["digest"] == Convert.ToBase64String(SHA256.HashData(payload)) &&
                    v2["signatures"]!.AsArray().Any(s => (string?)s!["content"] == sig);
            case ("hashedrekord", "0.0.1"):
                return (string?)spec["data"]?["hash"]?["value"] == paeHex && (string?)spec["signature"]?["content"] == sig;
            case ("hashedrekord", _):
                var hashed = spec["hashedRekordV002"]!;
                return (string?)hashed["data"]?["digest"] == Convert.ToBase64String(SHA256.HashData(pae)) && (string?)hashed["signature"]?["content"] == sig;
            default:
                return false;
        }
    }

    // RFC 6962: the leaf's hash, the proof's hashes up to the root, and the root in a checkpoint the log signed
    private static void CheckInclusion(JsonNode proof, byte[] body, TrustedLog log)
    {
        var index = long.Parse((string)proof["logIndex"]!, System.Globalization.CultureInfo.InvariantCulture);
        var size = long.Parse((string)proof["treeSize"]!, System.Globalization.CultureInfo.InvariantCulture);
        var hashes = proof["hashes"]!.AsArray().Select(h => Convert.FromBase64String((string)h!)).ToList();
        var root = Convert.FromBase64String((string)proof["rootHash"]!);
        if (index < 0 || index >= size) throw Refused("its inclusion proof names a place outside the log.");
        var inner = 64 - long.LeadingZeroCount(index ^ (size - 1));
        var border = long.PopCount(index >> (int)inner);
        if (hashes.Count != inner + border) throw Refused("its inclusion proof has the wrong number of hashes.");
        var seed = SHA256.HashData([0, .. body]);
        for (var i = 0; i < inner; i++)
            seed = ((index >> i) & 1) == 0 ? SHA256.HashData([1, .. seed, .. hashes[i]]) : SHA256.HashData([1, .. hashes[i], .. seed]);
        foreach (var hash in hashes.Skip((int)inner)) seed = SHA256.HashData([1, .. hash, .. seed]);
        if (!seed.AsSpan().SequenceEqual(root)) throw Refused("its inclusion proof does not lead to the log's root.");

        // a signed note: the text, a blank line, then lines "— <name> <base64 of the key's 4-byte hint and the signature>"
        var note = (string?)proof["checkpoint"]?["envelope"] ?? throw Refused("its inclusion proof has no checkpoint.");
        var split = note.IndexOf("\n\n", StringComparison.Ordinal);
        if (split < 0) throw Refused("its checkpoint is not a signed note.");
        var text = note[..(split + 1)];
        var lines = text.Split('\n');
        if (lines.Length < 3 || lines[1] != size.ToString(System.Globalization.CultureInfo.InvariantCulture) || lines[2] != (string)proof["rootHash"]!)
            throw Refused("its checkpoint is of another tree than its inclusion proof.");
        var signed = false;
        foreach (var line in note[(split + 2)..].Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.StartsWith("— ", StringComparison.Ordinal)) continue;
            var raw = Convert.FromBase64String(line[(line.LastIndexOf(' ') + 1)..]);
            if (raw.Length <= 4 || !raw.AsSpan(0, 4).SequenceEqual(log.KeyId.AsSpan(0, 4))) continue;
            if (VerifyLog(log, Encoding.UTF8.GetBytes(text), raw[4..])) signed = true;
        }
        if (!signed) throw Refused("its checkpoint is not signed by the log's key.");
    }

    private static bool VerifyLog(TrustedLog log, byte[] data, byte[] signature)
    {
        if (log.KeyDetails.Contains("ED25519", StringComparison.Ordinal))
        {
            var key = (Ed25519PublicKeyParameters)PublicKeyFactory.CreateKey(log.PublicKey);
            var verifier = new Ed25519Signer();
            verifier.Init(false, key);
            verifier.BlockUpdate(data, 0, data.Length);
            return verifier.VerifySignature(signature);
        }
        using var ecdsa = ECDsa.Create();
        ecdsa.ImportSubjectPublicKeyInfo(log.PublicKey, out _);
        return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
    }

    // RFC 3161 tokens over the signature, each from a timestamp authority of the trust
    private static List<DateTimeOffset> TimestampTimes(JsonNode material, ReleaseTrust trust, byte[] signature)
    {
        var times = new List<DateTimeOffset>();
        foreach (var stamp in material["timestampVerificationData"]?["rfc3161Timestamps"]?.AsArray() ?? [])
        {
            if (!Rfc3161TimestampToken.TryDecode(TokenOf(Convert.FromBase64String((string)stamp!["signedTimestamp"]!)), out var token, out _))
                throw Refused("its timestamp authority's token cannot be read.");
            var extra = new X509Certificate2Collection();
            foreach (var authority in trust.TimestampAuthorities) extra.AddRange(authority.Chain.ToArray());
            if (!token.VerifySignatureForData(signature, out var signer, extra) || signer is null)
                throw Refused("its timestamp authority's token is not over its signature.");
            var time = token.TokenInfo.Timestamp;
            if (!trust.TimestampAuthorities.Any(a => ReleaseTrust.Covers(a.ValidFor, time) && Chains(signer, a.Chain, time, null)))
                throw Refused("its timestamp is not from a timestamp authority the trust holds.");
            times.Add(time);
        }
        return times;
    }

    // Sigstore keeps the authority's whole answer (TimeStampResp: a status, then the token), or the token alone
    private static byte[] TokenOf(byte[] stamp)
    {
        var answer = new AsnReader(stamp, AsnEncodingRules.DER).ReadSequence();
        if (answer.PeekTag() != Asn1Tag.Sequence) return stamp;
        var status = answer.ReadSequence();
        if (status.ReadInteger() is var granted && granted > 1) throw Refused($"its timestamp authority refused the timestamp (status {granted}).");
        return answer.HasData ? answer.ReadEncodedValue().ToArray() : throw Refused("its timestamp authority's answer holds no token.");
    }

    private static void CheckChain(X509Certificate2 leaf, ReleaseTrust trust, DateTimeOffset time)
    {
        if (!trust.Authorities.Any(a => ReleaseTrust.Covers(a.ValidFor, time) && Chains(leaf, a.Chain, time, CodeSigning)))
            throw Refused($"its certificate does not chain to a Fulcio authority the trust holds, or was not valid for code signing at {time:u}, when it was signed.");
    }

    private static bool Chains(X509Certificate2 leaf, IReadOnlyList<X509Certificate2> chain, DateTimeOffset time, string? usage)
    {
        using var builder = new X509Chain();
        builder.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        builder.ChainPolicy.CustomTrustStore.Add(chain[^1]);
        foreach (var between in chain.Take(chain.Count - 1)) builder.ChainPolicy.ExtraStore.Add(between);
        builder.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        builder.ChainPolicy.VerificationTime = time.UtcDateTime;
        builder.ChainPolicy.VerificationTimeIgnored = false;
        if (usage is not null) builder.ChainPolicy.ApplicationPolicy.Add(new Oid(usage));
        return builder.Build(leaf);
    }

    // The workflow, at a ref the trust names or at a commit it lists; the certificate's ref and commit extensions say where the workflow ran, and its
    // subject's ref must be that same ref
    private static (string Identity, string Commit, string Ref, bool ByListedCommit) CheckIdentity(X509Certificate2 leaf, ReleaseTrust trust)
    {
        var signer = trust.Signer;
        var uris = SubjectUris(leaf);
        var prefix = signer.WorkflowUri + "@";
        var identity = uris.FirstOrDefault(u => u.StartsWith(prefix, StringComparison.Ordinal))
            ?? throw Refused($"it was signed by {(uris.Count == 0 ? "a certificate that names no workflow" : string.Join(", ", uris))}, another repository or workflow than {signer.WorkflowUri}.");
        var issuer = Utf8Extension(leaf, trust.Extensions.Issuer);
        if (issuer != signer.Issuer) throw Refused($"its certificate was issued for a token of {issuer ?? "no issuer"}, not of {signer.Issuer}.");
        var named = identity[prefix.Length..];
        var gitRef = Utf8Extension(leaf, trust.Extensions.SourceRepositoryRef)
            ?? throw Refused($"its certificate names no ref (the extension {trust.Extensions.SourceRepositoryRef}), so nothing shows where {identity} ran.");
        if (gitRef != named) throw Refused($"its certificate's ref {gitRef} is not the ref of the workflow it names, {named}.");
        var commit = Utf8Extension(leaf, trust.Extensions.SourceRepositoryDigest) is { } digest && IsCommit(digest) ? digest.ToLowerInvariant()
            : throw Refused($"its certificate names no commit (the extension {trust.Extensions.SourceRepositoryDigest}), so nothing shows what {identity} built.");
        if (signer.Trusts(gitRef)) return (identity, commit, gitRef, false);
        if (trust.Commits.Contains(commit, StringComparer.Ordinal)) return (identity, commit, gitRef, true);
        throw Refused($"it was signed by {identity} at the commit {commit}, and the host trusts that workflow only on {string.Join(" or ", signer.Refs)}" +
            (trust.Commits.Count == 0 ? "" : $" and at the commits {string.Join(", ", trust.Commits)}") +
            $". A machine meant to run this release lists {commit} in trusted_release_commits of host.yaml.");
    }

    /// <summary>Whether <paramref name="text"/> is a full commit id: 40 hex digits.</summary>
    public static bool IsCommit(string? text) => text is { Length: 40 } && text.All(char.IsAsciiHexDigit);

    // an extension of Fulcio's v2 kind: a DER UTF8String
    private static string? Utf8Extension(X509Certificate2 leaf, string oid) =>
        leaf.Extensions[oid] is { } extension ? new AsnReader(extension.RawData, AsnEncodingRules.DER).ReadCharacterString(UniversalTagNumber.UTF8String) : null;

    // the certificate's subject alternative names of the URI kind ([6] IA5String)
    private static List<string> SubjectUris(X509Certificate2 leaf)
    {
        var found = new List<string>();
        if (leaf.Extensions["2.5.29.17"] is not { } san) return found;
        var names = new AsnReader(san.RawData, AsnEncodingRules.DER).ReadSequence();
        var uri = new Asn1Tag(TagClass.ContextSpecific, 6);
        while (names.HasData)
        {
            var tag = names.PeekTag();
            if (tag == uri) found.Add(names.ReadCharacterString(UniversalTagNumber.IA5String, uri));
            else names.ReadEncodedValue();
        }
        return found;
    }

    private static List<ReleaseSubject> Subjects(byte[] payload)
    {
        var statement = JsonNode.Parse(payload) ?? throw Refused("its statement is empty.");
        if ((string?)statement["_type"] is not ("https://in-toto.io/Statement/v1" or "https://in-toto.io/Statement/v0.1"))
            throw Refused($"its statement is '{(string?)statement["_type"]}', not an in-toto statement.");
        return [.. (statement["subject"]?.AsArray() ?? []).Select(s => new ReleaseSubject(
            (string?)s!["name"] ?? "",
            s["digest"]?.AsObject().ToDictionary(d => d.Key, d => ((string?)d.Value ?? "").ToLowerInvariant(), StringComparer.Ordinal) ?? []))];
    }

    private static BundleException Refused(string why) => new(why);

    private sealed class BundleException(string message) : Exception(message);
}

/// <summary>One subject of a release's statement: a file by its name, or an image by its repository, with its digests (<c>sha256</c> and others).</summary>
public sealed record ReleaseSubject(string Name, IReadOnlyDictionary<string, string> Digests)
{
    /// <summary>Its SHA-256 in hex, or null when the statement gives none.</summary>
    public string? Sha256 => Digests.GetValueOrDefault("sha256");
}

/// <summary>The subjects of an attestation that checked, the file it came from, and who signed it where.</summary>
public sealed record AttestedSubjects(string Source, IReadOnlyList<ReleaseSubject> Subjects)
{
    /// <summary>The certificate's subject: the workflow at its ref.</summary>
    public string Identity { get; init; } = "";

    /// <summary>The commit the workflow ran at (the certificate's Source Repository Digest), 40 lower-case hex digits.</summary>
    public string Commit { get; init; } = "";

    /// <summary>The ref the workflow ran on (the certificate's Source Repository Ref).</summary>
    public string Ref { get; init; } = "";

    /// <summary>Whether the trust accepted it only because it lists <see cref="Commit"/>, on a ref it does not name.</summary>
    public bool ByListedCommit { get; init; }

    /// <summary>Whether a subject has the SHA-256 <paramref name="hex"/>.</summary>
    public bool Names(string hex) => Subjects.Any(s => s.Sha256 == hex.ToLowerInvariant());
}
