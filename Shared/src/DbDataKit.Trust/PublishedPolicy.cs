using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DbDataKit.Hosting.Certificates;

namespace DbDataKit.Trust;

/// <summary>
/// A certificate the signer issued, as the published policy lists it: a peer refuses a peer's certificate the list does not hold. The list matches a
/// certificate by its SHA-256 fingerprint as well as its serial, kind and group, so a certificate made with an issuing key outside the signer that
/// copies a listed serial, kind and group is still refused.
/// Design: docs/suite-trust.md#revocation
/// </summary>
/// <param name="Serial">Its serial (upper-case hex).</param>
/// <param name="Kind">The kind it names.</param>
/// <param name="Group">The group it names; null for none.</param>
/// <param name="Fingerprint">The SHA-256 of the certificate, 64 lower-case hex digits (<see cref="CertificateFingerprint"/>).</param>
public sealed record IssuedCertificate(string Serial, string Kind, string? Group, string Fingerprint)
{
    /// <summary>The entry for <paramref name="certificate"/>, which names <paramref name="name"/>.</summary>
    public static IssuedCertificate Of(X509Certificate2 certificate, SuiteName name)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        ArgumentNullException.ThrowIfNull(name);
        return new IssuedCertificate(certificate.SerialNumber, name.Kind, name.Group, CertificateFingerprint.Of(certificate));
    }

    /// <summary>Whether <paramref name="list"/> holds <paramref name="certificate"/>, which names <paramref name="name"/>: the same fingerprint, serial, kind and group.</summary>
    public static bool Lists(IEnumerable<IssuedCertificate> list, X509Certificate2 certificate, SuiteName name)
    {
        var fingerprint = CertificateFingerprint.Of(certificate);
        var serial = certificate.SerialNumber;
        return list.Any(i => string.Equals(i.Fingerprint, fingerprint, StringComparison.OrdinalIgnoreCase) && string.Equals(i.Serial, serial, StringComparison.OrdinalIgnoreCase)
            && i.Kind == name.Kind && (i.Group ?? "") == (name.Group ?? ""));
    }
}

/// <summary>
/// A publisher key the published policy names: every Runner and Gateway group takes a version signed with it. The signer's current key has no
/// <see cref="RetiredAt"/>; a key it replaced keeps the versions it signed and signs no new one.
/// </summary>
/// <param name="KeyId">The first 16 hex digits of the SHA-256 of the public key, as a version's signature names it.</param>
/// <param name="PublicKey">The 32-byte Ed25519 public key, base64url.</param>
/// <param name="Since">When the signer made it.</param>
/// <param name="RetiredAt">When the signer replaced it; null for the key it signs with now.</param>
public sealed record PolicyPublisher(string KeyId, string PublicKey, DateTimeOffset Since, DateTimeOffset? RetiredAt = null)
{
    public bool Retired => RetiredAt is not null;
}

/// <summary>A published policy that is not used; the message names the file (or the answer) and what is wrong.</summary>
public sealed class PublishedPolicyException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The policy as the console publishes it to every peer (<c>published-policy/1</c>): the rules and zones of <c>trust-policy.yaml</c>, a sequence number,
/// the time it was made and the time of the next one, the revocation list, the list of every certificate the console issued, the publisher keys the
/// groups take (<see cref="Publishers"/>), the issuing keys' certificates and the ODBC proxies that joined it (<see cref="Proxies"/>), signed with the
/// policy key, with the root's key list beside it (<see cref="SuiteKeyList"/>). A peer keeps the newest it was given in <c>trust/policy.json</c> and
/// decides by it while the console is down. It takes one only when the policy key that signed it is the one the key list names, under the root it holds,
/// and never one with a lower number than it holds.
/// Design: docs/suite-trust.md#the-policy
/// </summary>
/// <param name="Sequence">The number the console gave it; it only grows, also across a restore of the console.</param>
/// <param name="Issued">When the console made it; a peer warns on Monitoring when the one it holds is older than <see cref="StaleAfter"/>.</param>
/// <param name="Authority">The SHA-256 of the root certificate.</param>
/// <param name="Policy">The rules.</param>
/// <param name="Revoked">The certificates revoked and not yet ended.</param>
/// <param name="Publishers">The publisher keys every Runner and Gateway group takes a version signed with.</param>
/// <param name="Issuing">The issuing keys' certificates, which peers' certificates chain through.</param>
/// <param name="NextUpdate">When the console publishes the next one at the latest.</param>
/// <param name="Certificates">Every certificate the signer issued that has not ended and is not revoked, with its fingerprint.</param>
public sealed record PublishedPolicy(long Sequence, DateTimeOffset Issued, string Authority, TrustPolicy Policy, IReadOnlyList<RevokedCertificate> Revoked,
    IReadOnlyList<PolicyPublisher> Publishers, IReadOnlyList<X509Certificate2> Issuing, DateTimeOffset NextUpdate, IReadOnlyList<IssuedCertificate> Certificates)
{
    /// <summary>The ODBC proxies joined to the console: where a caller that names a proxy by its name finds it, also while the console is down.</summary>
    public IReadOnlyList<JoinedProxy> Proxies { get; init; } = [];

    /// <summary>
    /// The key list the policy was checked by: the one it carries, or a higher one the peer held. Its policy key signed the policy, its issuing key is
    /// the one <see cref="Issuing"/> holds, and its publisher key is the only one in <see cref="Publishers"/> that signs a new version.
    /// </summary>
    public SuiteKeyList? Keys { get; init; }

    /// <summary>
    /// The role ceiling of each peer, by its full name (<c>spiffe://suite.example.com/gateway/main/gateway-1</c>): the most the console may grant a person
    /// on that peer. The signer writes them from its own records, the ceiling of the join token each peer's certificate was issued for, so the console
    /// cannot raise one by editing its policy text; a renewed certificate keeps its name, so its ceiling holds at once. A part lists only its own peers'.
    /// Design: docs/suite-trust.md#a-peers-role-ceiling
    /// </summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>> Ceilings { get; init; } = new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>The role names of <paramref name="name"/>'s ceiling; empty when the policy names none, so no token of the console is taken.</summary>
    public IReadOnlyList<string> CeilingOf(SuiteName name) => Ceilings.TryGetValue(name.ToString(), out var roles) ? roles : [];

    /// <summary>Null when <paramref name="roles"/> are role names (letters, digits, <c>-</c> and <c>_</c>); otherwise why not.</summary>
    public static string? CeilingProblem(IReadOnlyList<string> roles) =>
        roles.FirstOrDefault(r => r.Length == 0 || !r.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')) is { } bad
            ? $"'{bad}' is not a role name: a role name is letters, digits, '-' and '_'" : null;

    /// <summary>
    /// The peers this policy is the part for (<see cref="PolicyParts.KeyOf(SuiteName)"/>: <c>runner/eu</c>, <c>host</c>); null for the whole policy, which only
    /// the console holds. A peer takes only the whole policy or its own part.
    /// </summary>
    public string? For { get; init; }

    /// <summary>How long after its issue the console publishes the next policy at the latest: it publishes every hour.</summary>
    public static readonly TimeSpan UpdateEvery = TimeSpan.FromHours(1);

    public const string Schema = "published-policy/1";
    public const string FileName = "policy.json";

    /// <summary>How old a policy may be before the peer that holds it warns.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromDays(1);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private sealed record Body(string? Schema, long Sequence, DateTimeOffset Issued, DateTimeOffset NextUpdate, string? Authority, int StaleDays, TrustZone[]? Zones, TrustRule[]? Rules,
        RevokedCertificate[]? Revoked, IssuedCertificate[]? Certificates, PolicyPublisher[]? Publishers, string[]? Issuing, JoinedProxy[]? Proxies = null,
        Dictionary<string, int>? GroupStaleDays = null, string? For = null, Dictionary<string, string[]>? Ceilings = null, TrustZoneVault? Vault = null);

    private sealed record Signed(string? Policy, string? Signature, string? Signer, string? Keys = null);

    /// <summary>Whether the policy is older than <see cref="StaleAfter"/> at <paramref name="now"/>: the peer serves and warns.</summary>
    public bool Stale(DateTimeOffset now) => now - Issued > StaleAfter + SuiteClock.Tolerance;

    /// <summary>When a peer that holds this policy starts refusing secret reads, source reads and calls from peers: its issue time and the policy's
    /// <see cref="TrustPolicy.StaleDays"/>. The console signs the policy again every hour, so the time counts from the peer's last contact with it.</summary>
    public DateTimeOffset ExpiresAt => Issued + TimeSpan.FromDays(Policy.StaleDays);

    /// <summary>Why a peer that holds this policy at <paramref name="now"/> refuses secret reads, source reads and calls from peers; null while it does not.</summary>
    public string? Expired(DateTimeOffset now) =>
        now > ExpiresAt + SuiteClock.Tolerance
            ? $"this peer's policy (number {Sequence}) was issued at {Issued:u}, more than {Policy.StaleDays} days ago, so it refuses secret reads, source reads and calls from peers until it fetches a newer one from the console"
            : null;

    /// <summary>
    /// The policy signed by <paramref name="authority"/>'s policy key, with the authority's key list beside it, as the console sends it and a peer keeps
    /// it. <paramref name="part"/> names the peers a part is for (<see cref="PolicyParts"/>); null for the whole policy. <paramref name="ceilings"/> are
    /// the peers' role ceilings by name (<see cref="Ceilings"/>). Throws
    /// <see cref="InvalidOperationException"/> for an authority that holds no key list, whose policy no peer takes.
    /// </summary>
    public static string Sign(SuiteAuthority authority, long sequence, DateTimeOffset issued, TrustPolicy policy, IReadOnlyList<RevokedCertificate> revoked,
        IReadOnlyList<PolicyPublisher>? publishers, IReadOnlyList<IssuedCertificate>? certificates = null, IReadOnlyList<JoinedProxy>? proxies = null, string? part = null,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? ceilings = null)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(new Body(Schema, sequence, issued, issued + UpdateEvery, authority.Fingerprint, policy.StaleDays, [.. policy.Zones], [.. policy.Rules],
            [.. revoked], [.. certificates ?? []], [.. publishers ?? []], [Convert.ToBase64String(authority.Issuing.RawData)], [.. proxies ?? []],
            policy.GroupStaleDays.Count > 0 ? new Dictionary<string, int>(policy.GroupStaleDays) : null, part,
            ceilings is { Count: > 0 } ? ceilings.OrderBy(c => c.Key, StringComparer.Ordinal).ToDictionary(c => c.Key, c => c.Value.ToArray(), StringComparer.Ordinal) : null,
            policy.Zones.Count == 0 ? policy.DefaultVault : null), Json);
        var keys = authority.KeyList ?? throw new InvalidOperationException("The suite's keys have no key list signed by the root, so no peer would take a policy they sign.");
        return JsonSerializer.Serialize(new Signed(Convert.ToBase64String(body), Convert.ToBase64String(authority.SignPolicy(body)), Convert.ToBase64String(authority.Policy.RawData), keys), Json);
    }

    /// <summary>
    /// The policy in <paramref name="text"/>, checked against <paramref name="root"/> at <paramref name="now"/> and the key list it carries, or
    /// <paramref name="held"/> when that is higher; throws <see cref="PublishedPolicyException"/> naming <paramref name="source"/> (a file, or the
    /// console's answer) when it is not a policy of this schema signed by the policy key of that list, carries no key list, or carries one numbered below
    /// <paramref name="held"/>. Its issuing keys are only the listed one, and every publisher key but the listed one reads as replaced.
    /// </summary>
    public static PublishedPolicy Verify(string text, X509Certificate2 root, string source, DateTimeOffset now, SuiteKeyList? held = null)
    {
        Signed? signed;
        try { signed = JsonSerializer.Deserialize<Signed>(text, Json); }
        catch (JsonException ex) { throw new PublishedPolicyException($"The published policy {source} is not valid JSON: {ex.Message}", ex); }
        byte[] body, signature;
        X509Certificate2 signer;
        try
        {
            body = Convert.FromBase64String(signed?.Policy ?? throw new PublishedPolicyException($"The published policy {source} has no 'policy'."));
            signature = Convert.FromBase64String(signed.Signature ?? throw new PublishedPolicyException($"The published policy {source} has no 'signature'; a policy is used only signed by the suite's policy key."));
            signer = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(signed.Signer ?? throw new PublishedPolicyException($"The published policy {source} has no 'signer'.")));
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException) { throw new PublishedPolicyException($"The published policy {source} is not base64 of what it should be.", ex); }
        SuiteKeyList keys;
        try
        {
            if (signed.Keys is null)
                throw new PublishedPolicyException($"The published policy {source} carries no key list signed by the suite's root, so it is not used: its signer was set up before key lists, " +
                    "and `dbdatakit signer replace-keys` on the signer's machine makes the keys again with one.");
            keys = SuiteKeyList.Newest(held, SuiteKeyList.Verify(signed.Keys, root, $"of the published policy {source}"), $"of the published policy {source}");
        }
        catch (SuiteKeyListException ex) { throw new PublishedPolicyException(ex.Message, ex); }
        using (signer)
        {
            if (!PolicyKeySignature.Holds(body, signature, signer, root, now))
                throw new PublishedPolicyException($"The published policy {source} is not signed by this suite's policy key (the suite's root is {CertificateFingerprint.Of(root)}), so its rules and revocation list are not used.");
            if (!keys.ListsPolicy(signer))
                throw new PublishedPolicyException($"The published policy {source} is signed by the policy key {CertificateFingerprint.Of(signer)[..16]}, which {keys.Describe()} does not name: the key was replaced, so the policy is not used.");
        }
        Body? read;
        try { read = JsonSerializer.Deserialize<Body>(body, Json); }
        catch (JsonException ex) { throw new PublishedPolicyException($"The published policy {source} is signed, but its contents are not a policy: {ex.Message}", ex); }
        if (read?.Schema != Schema) throw new PublishedPolicyException($"The published policy {source} is {read?.Schema ?? "of no schema"}; this program reads {Schema}.");
        var issuing = new List<X509Certificate2>();
        foreach (var each in read.Issuing ?? [])
        {
            X509Certificate2 certificate;
            try { certificate = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(each)); }
            catch (Exception ex) when (ex is FormatException or CryptographicException) { throw new PublishedPolicyException($"The published policy {source} lists an issuing key that is not a certificate.", ex); }
            if (SuitePeers.Chain(certificate, root, [], now, length: 2) is not null || certificate.Extensions.OfType<X509BasicConstraintsExtension>().FirstOrDefault() is not { CertificateAuthority: true })
                throw new PublishedPolicyException($"The published policy {source} lists an issuing key the suite's root did not sign.");
            // an issuing key the key list does not name was replaced: a peer's certificate made with it is refused
            if (keys.ListsIssuing(certificate)) issuing.Add(certificate);
            else certificate.Dispose();
        }
        // a list made before it carried fingerprints matches no certificate: the policy is refused whole, naming where it came from
        foreach (var listed in read.Certificates ?? [])
            if (listed?.Fingerprint is not { Length: 64 })
                throw new PublishedPolicyException($"The published policy {source} lists the issued certificate {listed?.Serial ?? "(empty)"} with no SHA-256 fingerprint; " +
                    "this program matches issued certificates by their fingerprint, so the policy is not used; the peer fetches a new one from the console.");
        return new PublishedPolicy(read.Sequence, read.Issued, read.Authority ?? "",
            new TrustPolicy(read.Rules ?? [])
            {
                Zones = read.Zones ?? [], DefaultVault = read.Zones is { Length: > 0 } ? null : read.Vault, StaleDays = read.StaleDays is >= 1 and <= TrustPolicy.MaxStaleDays ? read.StaleDays : TrustPolicy.DefaultStaleDays,
                GroupStaleDays = (read.GroupStaleDays ?? []).Where(g => g.Value is >= 1 and <= TrustPolicy.MaxStaleDays).ToDictionary(g => g.Key, g => g.Value, StringComparer.Ordinal),
            },
            read.Revoked ?? [], [.. (read.Publishers ?? []).Where(p => p is { KeyId.Length: > 0, PublicKey.Length: > 0 })
                // a publisher key the key list does not name was replaced: the versions it signed stay, and it signs no new one
                .Select(p => p.KeyId == keys.Publisher || p.Retired ? p : p with { RetiredAt = read.Issued })], issuing, read.NextUpdate, read.Certificates ?? [])
        {
            Keys = keys,
            Proxies = [.. (read.Proxies ?? []).Where(p => p is { Name.Length: > 0, Instance.Length: > 0, Group.Length: > 0, Address.Scheme: "https" })],
            For = read.For,
            // an entry whose roles are not role names grants nothing: the peer it names reads an empty ceiling and takes no token of the console
            Ceilings = (read.Ceilings ?? []).Where(c => c.Value is { } roles && CeilingProblem(roles) is null)
                .ToDictionary(c => c.Key, c => (IReadOnlyList<string>)c.Value, StringComparer.Ordinal),
        };
    }

    /// <summary>The publisher key <paramref name="keyId"/> the policy names; null when it names none of that id.</summary>
    public PolicyPublisher? Publisher(string keyId) => Publishers.FirstOrDefault(p => p.KeyId == keyId);

    /// <summary>The policy in the file at <paramref name="path"/>, checked as <see cref="Verify"/> does; null when there is none.</summary>
    public static PublishedPolicy? ReadFile(string path, X509Certificate2 root, DateTimeOffset now, SuiteKeyList? held = null)
    {
        if (!File.Exists(path)) return null;
        string text;
        try { text = File.ReadAllText(path, Encoding.UTF8); }
        catch (IOException ex) { throw new PublishedPolicyException($"The published policy '{path}' cannot be read: {ex.Message}", ex); }
        return Verify(text, root, $"'{path}'", now, held);
    }
}

/// <summary>
/// The check of what the suite's policy key signed: the signer's certificate is the policy key's (<see cref="SuiteCertificates.ForPolicy"/>), the
/// suite's root signed it and it is valid now, and the signature holds over the bytes. The published policy and the console's management key are
/// signed this way; each carries a schema of its own, so one is never read as the other. Each caller also checks that the key list it holds names
/// the policy key.
/// </summary>
internal static class PolicyKeySignature
{
    public static bool Holds(byte[] body, byte[] signature, X509Certificate2 signer, X509Certificate2 root, DateTimeOffset now)
    {
        if (!SuiteCertificates.ForPolicy(signer) || SuitePeers.Chain(signer, root, [], now, length: 2) is not null) return false;
        using var key = signer.GetECDsaPublicKey();
        return key is not null && key.VerifyData(body, signature, HashAlgorithmName.SHA256);
    }
}
