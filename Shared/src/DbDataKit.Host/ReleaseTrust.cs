using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;

namespace DbDataKit.Host;

/// <summary>
/// Who may sign a release of the suite, and the roots its signature is checked against: the release workflow of the suite's repository on its main
/// branch or on the host's version tags (<c>refs/tags/dbdatakit/v*</c>), signed through GitHub's artifact attestations with a certificate from Sigstore's Fulcio and logged in Sigstore's Rekor. The suite holds no
/// signing key of its own. The suite's trust is the file <c>dist/release-trust.json</c> (<c>dbdatakit-release-trust/1</c>), built into the program; <c>dist.py</c>
/// binds the same file into <c>install.sh</c>, so the host and the install trust the same signer.
/// Design: docs/host-service.md#signed-releases
/// </summary>
public sealed class ReleaseTrust
{
    /// <summary>The schema of the trust file.</summary>
    public const string Schema = "dbdatakit-release-trust/1";

    /// <summary>The name of a release's attestation, beside its <c>images.json</c> and <c>SHA256SUMS</c>: one Sigstore bundle whose subjects are the
    /// host's zip, <c>images.json</c>, <c>SHA256SUMS</c> and every image of the release by its digest.</summary>
    public const string BundleFile = "release.sigstore.json";

    private static readonly Lazy<ReleaseTrust> SuiteTrust = new(() =>
    {
        using var stream = typeof(ReleaseTrust).Assembly.GetManifestResourceStream("release-trust.json")
            ?? throw new InvalidOperationException("The program carries no release-trust.json; it was built without dist/release-trust.json.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd(), "the program's release-trust.json");
    });

    private ReleaseTrust(ReleaseSigner signer, FulcioExtensions extensions, IReadOnlyList<TrustedAuthority> authorities, IReadOnlyList<TrustedLog> logs,
        IReadOnlyList<TrustedAuthority> timestamps, IReadOnlyList<string> commits)
    {
        Signer = signer;
        Extensions = extensions;
        Authorities = authorities;
        Logs = logs;
        TimestampAuthorities = timestamps;
        Commits = commits;
    }

    /// <summary>The suite's own trust, built into the program from <c>dist/release-trust.json</c>.</summary>
    public static ReleaseTrust Suite => SuiteTrust.Value;

    /// <summary>The workflow whose attestations the host accepts, and the refs it accepts it on.</summary>
    public ReleaseSigner Signer { get; }

    /// <summary>The certificate extensions of Fulcio the check reads: the token's issuer, the commit and the ref the workflow ran at.</summary>
    public FulcioExtensions Extensions { get; }

    /// <summary>
    /// The further commits this machine trusts (<c>trusted_release_commits</c> of <c>host.yaml</c>): a release the workflow signed at one of them is
    /// accepted from any ref of the repository. Empty for the suite's own trust.
    /// </summary>
    public IReadOnlyList<string> Commits { get; }

    /// <summary>This trust with <paramref name="commits"/> (full commit ids) trusted from any ref as well; the same trust when there are none.</summary>
    public ReleaseTrust WithCommits(IEnumerable<string> commits)
    {
        var listed = commits.Select(c => c.ToLowerInvariant()).Distinct(StringComparer.Ordinal).ToList();
        return listed.Count == 0 ? this : new ReleaseTrust(Signer, Extensions, Authorities, Logs, TimestampAuthorities, [.. Commits.Union(listed, StringComparer.Ordinal)]);
    }

    /// <summary>The suite's trust with the commits <paramref name="settings"/> list (<see cref="HostSettings.TrustedReleaseCommits"/>).</summary>
    public ReleaseTrust For(HostSettings settings) => WithCommits(settings.TrustedReleaseCommits);

    /// <summary>What this trust accepts, in words: the workflow, its refs and the listed commits.</summary>
    public string Describe() => Commits.Count == 0
        ? Signer.Describe()
        : $"{Signer.Describe()}, or that workflow on any ref at the commit{(Commits.Count == 1 ? "" : "s")} {string.Join(", ", Commits)} (trusted_release_commits)";

    internal IReadOnlyList<TrustedAuthority> Authorities { get; }

    internal IReadOnlyList<TrustedLog> Logs { get; }

    internal IReadOnlyList<TrustedAuthority> TimestampAuthorities { get; }

    /// <summary>
    /// Reads a trust file: its signer and, under <c>sigstore</c>, Sigstore's trusted root as Sigstore publishes it (the certificate authorities that
    /// issue the signing certificates, the transparency logs' keys and the timestamp authorities, each with the time it is valid for).
    /// </summary>
    public static ReleaseTrust Parse(string json, string source)
    {
        JsonNode root;
        try
        {
            root = JsonNode.Parse(json) ?? throw new HostSettingsException($"{source} is empty.");
        }
        catch (System.Text.Json.JsonException e)
        {
            throw new HostSettingsException($"{source} is not JSON: {e.Message}", e);
        }
        if ((string?)root["schema"] != Schema) throw new HostSettingsException($"{source}: `schema` is '{(string?)root["schema"]}', and this host reads {Schema}.");
        var signer = root["signer"] ?? throw new HostSettingsException($"{source} names no signer.");
        string Text(JsonNode node, string key) => (string?)node[key] is { Length: > 0 } value ? value : throw new HostSettingsException($"{source}: the signer has no `{key}`.");
        var sigstore = root["sigstore"] ?? throw new HostSettingsException($"{source} has no `sigstore` trusted root.");
        var refs = (signer["refs"] as JsonArray ?? []).Select(r => (string?)r).OfType<string>().Where(r => r.Length > 0).ToList();
        if (refs.Count == 0) throw new HostSettingsException($"{source}: the signer has no `refs`, the refs of the workflow the host trusts.");
        var certificate = root["certificate"] ?? throw new HostSettingsException($"{source} has no `certificate`, the Fulcio extensions the check reads.");
        string Oid(string key) => (string?)certificate[key] is { Length: > 0 } value ? value : throw new HostSettingsException($"{source}: `certificate` has no `{key}`.");
        return new ReleaseTrust(
            new ReleaseSigner(Text(signer, "repository"), Text(signer, "workflow"), refs, Text(signer, "issuer")),
            new FulcioExtensions(Oid("issuer"), Oid("sourceRepositoryDigest"), Oid("sourceRepositoryRef")),
            [.. Chains(sigstore["certificateAuthorities"])],
            [.. (sigstore["tlogs"]?.AsArray() ?? []).Select(log => new TrustedLog(
                Convert.FromBase64String((string)log!["logId"]!["keyId"]!),
                Convert.FromBase64String((string)log["publicKey"]!["rawBytes"]!),
                (string?)log["publicKey"]!["keyDetails"] ?? "",
                Validity(log["publicKey"]!["validFor"])))],
            [.. Chains(sigstore["timestampAuthorities"])],
            []);
    }

    private static IEnumerable<TrustedAuthority> Chains(JsonNode? list) =>
        (list?.AsArray() ?? []).Select(ca => new TrustedAuthority(
            [.. ca!["certChain"]!["certificates"]!.AsArray().Select(c => X509CertificateLoader.LoadCertificate(Convert.FromBase64String((string)c!["rawBytes"]!)))],
            Validity(ca["validFor"])));

    private static (DateTimeOffset Start, DateTimeOffset? End) Validity(JsonNode? node) =>
        (node?["start"] is { } start ? DateTimeOffset.Parse((string)start!, System.Globalization.CultureInfo.InvariantCulture) : DateTimeOffset.MinValue,
         node?["end"] is { } end ? DateTimeOffset.Parse((string)end!, System.Globalization.CultureInfo.InvariantCulture) : null);

    internal static bool Covers((DateTimeOffset Start, DateTimeOffset? End) validity, DateTimeOffset time) =>
        time >= validity.Start && (validity.End is not { } end || time <= end);
}

/// <summary>
/// The workflow a release's signing certificate must name: GitHub Actions signs with the identity of the workflow file at the ref it ran on, so the
/// certificate's subject is <c>https://github.com/&lt;repository&gt;/&lt;workflow&gt;@&lt;ref&gt;</c> and its issuer GitHub's token service.
/// <paramref name="Refs"/> are the refs the host trusts it on: a ref, or a prefix ending in <c>*</c> (<c>refs/tags/dbdatakit/v*</c>).
/// </summary>
public sealed record ReleaseSigner(string Repository, string Workflow, IReadOnlyList<string> Refs, string Issuer)
{
    /// <summary>The workflow's address, the certificate's subject without its ref: <c>https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml</c>.</summary>
    public string WorkflowUri => $"https://github.com/{Repository}/{Workflow}";

    /// <summary>Whether the host trusts the workflow on <paramref name="gitRef"/>.</summary>
    public bool Trusts(string gitRef) =>
        Refs.Any(r => r.EndsWith('*') ? gitRef.StartsWith(r[..^1], StringComparison.Ordinal) : gitRef == r);

    /// <summary>The page of <paramref name="commit"/> in the repository on GitHub.</summary>
    public string CommitUrl(string commit) => $"https://github.com/{Repository}/commit/{commit}";

    /// <summary>The workflow and its refs, in words.</summary>
    public string Describe() => $"{WorkflowUri} on {string.Join(" or ", Refs)}";
}

/// <summary>
/// The extensions of a Fulcio certificate the check reads, by their OIDs: the issuer of the identity token (a DER UTF8String), the commit the
/// workflow ran at (Source Repository Digest) and its ref (Source Repository Ref).
/// </summary>
public sealed record FulcioExtensions(string Issuer, string SourceRepositoryDigest, string SourceRepositoryRef);

/// <summary>A certificate authority of the trusted root: its chain, the issuing certificate first and the root last, and when it issued.</summary>
internal sealed record TrustedAuthority(IReadOnlyList<X509Certificate2> Chain, (DateTimeOffset Start, DateTimeOffset? End) ValidFor);

/// <summary>A transparency log of the trusted root: its key's id (the SHA-256 of the key), the key, its kind and when it signed.</summary>
internal sealed record TrustedLog(byte[] KeyId, byte[] PublicKey, string KeyDetails, (DateTimeOffset Start, DateTimeOffset? End) ValidFor);
