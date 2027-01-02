using System.Text.Json;
using System.Text.Json.Serialization;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;

namespace DbDataKit.Signer;

/// <summary>
/// The signer's protocol (<c>signer/1</c>): the console sends one request as one line of JSON, and the signer answers with one line. A request names
/// its schema and its call; an answer the signer's rules refused carries <c>refused</c> with the reason, and one it could not read carries
/// <c>error</c>. The protocol carries no root ceremony: making the root, exporting it and replacing the keys from it are commands on the signer's
/// machine only.
/// Design: docs/suite-trust.md#the-signer
/// </summary>
public static class SignerProtocol
{
    public const string Schema = "signer/1";

    /// <summary>The longest line either side takes: room for a version's longest message (<see cref="DbDataKit.Trust.VersionMessage.MaxLength"/>) in base64.</summary>
    public const int MaxLine = DbDataKit.Trust.VersionMessage.MaxLength / 3 * 4 + 64 * 1024;

    /// <summary>The suite's root, the issuing key's certificate and the policy key's certificate.</summary>
    public const string Authority = "authority";

    /// <summary>Records a join token the console made.</summary>
    public const string Token = "token";

    /// <summary>Ends a token the console cancelled.</summary>
    public const string Cancel = "cancel";

    /// <summary>A server's join: a certificate for a token the signer recorded, the join's proof checked by the signer.</summary>
    public const string Join = "join";

    /// <summary>A machine's join by its host service, the same way.</summary>
    public const string HostJoin = "host-join";

    /// <summary>The console's own certificate, while the signer holds no current one for it.</summary>
    public const string Console = "console";

    /// <summary>A renewal, signed with the key of the certificate it renews.</summary>
    public const string Renew = "renew";

    /// <summary>
    /// A vault node's certificate (<c>spiffe://&lt;trust domain&gt;/vault/&lt;zone&gt;/&lt;machine&gt;</c>), asked by the host of the node's machine with its own certificate
    /// and signed with its key, for a node the policy the signer signed last places on that machine.
    /// </summary>
    public const string Vault = "vault";

    /// <summary>
    /// A zone's seal key for the host of the cluster's first node, asked with the host's certificate and signed with its key, sealed for the key the
    /// request names. The signer makes it and keeps only that it gave one; once the cluster is set up, a host of the cluster gives it to the others.
    /// </summary>
    public const string Seal = "seal";

    /// <summary>
    /// The host of a zone's first node says it set the zone's cluster up (initialised it and revoked its root token): asked with its certificate and
    /// signed with its key, the zone in the request. The signer records it and makes no second seal key for the zone.
    /// </summary>
    public const string SealSetUp = "seal-set-up";

    /// <summary>
    /// Whether a host of a zone's cluster set it up (<see cref="SealSetUp"/> was recorded): asked by the host of any node of the zone with its
    /// certificate and signed with its key, the zone in the request. A host writes the zone's rules into the cluster only once the answer is yes, and
    /// the host of the first node refuses a cluster it finds initialised by someone else while the answer is no.
    /// </summary>
    public const string SealState = "seal-state";

    /// <summary>Revokes every current certificate of an instance.</summary>
    public const string Revoke = "revoke";

    /// <summary>Numbers and signs the policy with the revocation list and the issued list.</summary>
    public const string Publish = "publish";

    /// <summary>The certificates the signer issued that have not ended.</summary>
    public const string Certificates = "certificates";

    /// <summary>
    /// The console's management key for the next hour (<see cref="DbDataKit.Trust.ManagementKey"/>): asked with the console's current certificate and
    /// signed with its key, the public half in the request; the key names the console that certificate names.
    /// </summary>
    public const string ManagementKey = "management-key";

    /// <summary>A version's message signed with the signer's publisher key; the signer signs only a version's message (<see cref="DbDataKit.Trust.VersionMessage"/>).</summary>
    public const string SignVersion = "sign-version";

    /// <summary>The signer's numbers: its root, whether it still holds the root, the policy's number, the certificates.</summary>
    public const string Status = "status";

    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Json);

    public static T? Read<T>(string line) => JsonSerializer.Deserialize<T>(line, Json);
}

/// <summary>A request to the signer; which fields count depends on <see cref="Call"/>.</summary>
public sealed record SignerRequest(string? Schema, string? Call)
{
    /// <summary><see cref="SignerProtocol.Token"/>: the token.</summary>
    public SignerToken? Token { get; init; }

    /// <summary><see cref="SignerProtocol.Cancel"/>: the token's verifier.</summary>
    public string? Verifier { get; init; }

    /// <summary><see cref="SignerProtocol.Join"/>: the server's join request as it sent it.</summary>
    public JoinRequest? ServerJoin { get; init; }

    /// <summary><see cref="SignerProtocol.HostJoin"/>: the host's join request as it sent it.</summary>
    public HostJoinRequest? MachineJoin { get; init; }

    /// <summary>The name the console expects the certificate to carry (<c>spiffe://suite.example.com/runner/eu/runner-1</c>); the signer refuses a join whose token gives another.</summary>
    public string? Name { get; init; }

    /// <summary><see cref="SignerProtocol.Console"/>, <see cref="SignerProtocol.Renew"/>, <see cref="SignerProtocol.Vault"/>: the certificate request, base64 DER;
    /// <see cref="SignerProtocol.ManagementKey"/>: the management key's public half, base64url; <see cref="SignerProtocol.SignVersion"/>: the message, base64.</summary>
    public string? Request { get; init; }

    /// <summary><see cref="SignerProtocol.Console"/>: the DNS names and addresses the console's certificate names.</summary>
    public string[]? Addresses { get; init; }

    /// <summary><see cref="SignerProtocol.Renew"/>, <see cref="SignerProtocol.Vault"/>: the certificate the peer presented, base64 DER;
    /// <see cref="SignerProtocol.ManagementKey"/>: the console's own.</summary>
    public string? Certificate { get; init; }

    /// <summary><see cref="SignerProtocol.Renew"/>, <see cref="SignerProtocol.Vault"/>, <see cref="SignerProtocol.ManagementKey"/> and the seal calls: the
    /// proof signed with that certificate's key for the call and the name asked for (<see cref="DbDataKit.Trust.ProofCalls"/>).</summary>
    public PeerProof? Proof { get; init; }

    /// <summary>
    /// <see cref="SignerProtocol.Vault"/>: true when the console says the host is the host of the console's own machine, which holds the node of a zone
    /// that names no machine.
    /// </summary>
    public bool? ConsoleMachine { get; init; }

    /// <summary><see cref="SignerProtocol.Revoke"/>, <see cref="SignerProtocol.Certificates"/>: the instance (every instance when null for the list);
    /// <see cref="SignerProtocol.Console"/>: the console's id.</summary>
    public string? Instance { get; init; }

    /// <summary><see cref="SignerProtocol.Publish"/>: the text of <c>trust-policy.yaml</c>; null to sign the text the signer signed last.</summary>
    public string? PolicyText { get; init; }

    /// <summary><see cref="SignerProtocol.Publish"/>: the number of the policy a peer holds, when a peer asked, with the peer's certificate and its proof.</summary>
    public SignerHeld? Held { get; init; }

    /// <summary>
    /// <see cref="SignerProtocol.Publish"/>: the ODBC proxies the console manages, with their Flight listeners; the signer lists only those it holds a
    /// current certificate for, of the same group.
    /// </summary>
    public JoinedProxy[]? Proxies { get; init; }

    /// <summary><see cref="SignerProtocol.Publish"/>: the parts of the policy to sign beside the whole (<see cref="DbDataKit.Trust.PolicyParts.KeyOf(DbDataKit.Trust.SuiteName)"/>).</summary>
    public string[]? Parts { get; init; }
}

/// <summary>A join token, as the console tells the signer of it; <see cref="Machine"/> is the machine a machine's token joins, null for a server's.</summary>
public sealed record SignerToken(string? Verifier, string? Product, string? Group, string[]? Ceiling, DateTimeOffset? ExpiresAt, string? Machine = null);

/// <summary>
/// The number of the policy a peer holds, as the console passes it on: the number, the certificate the peer presented (base64 DER) and the peer's
/// proof of the number signed with that certificate's key (<see cref="DbDataKit.Trust.ProofCalls.Held"/>). The signer takes a number at or above its
/// own only when the proof holds and the number is at most <see cref="SuiteSigner.HeldAhead"/> above its time.
/// </summary>
public sealed record SignerHeld(long Number, string? Certificate, DbDataKit.Trust.PeerProof? Proof);

/// <summary>A certificate the signer issued, as its list shows it.</summary>
public sealed record SignerCertificate(string Serial, string Name, string Instance, DateTimeOffset IssuedAt, DateTimeOffset NotAfter, DateTimeOffset? RevokedAt);

/// <summary>The signer's answer; which fields are set depends on the call.</summary>
public sealed record SignerAnswer(string? Schema)
{
    /// <summary>Why the signer's rules refused the call; null when they did not.</summary>
    public string? Refused { get; init; }

    /// <summary>Why the signer could not read the request; null when it could.</summary>
    public string? Error { get; init; }

    /// <summary>The root certificate, base64 DER.</summary>
    public string? Root { get; init; }

    /// <summary>The issuing key's certificate, base64 DER.</summary>
    public string? Issuing { get; init; }

    /// <summary>The policy key's certificate, base64 DER.</summary>
    public string? PolicyKey { get; init; }

    /// <summary>Whether the signer still holds the root's key, waiting for it to be exported.</summary>
    public bool? RootHeld { get; init; }

    /// <summary><see cref="SignerProtocol.Authority"/>: the key list of the signer's keys, as the root signed it (<c>key-list/1</c>); null when they have none.</summary>
    public string? KeyList { get; init; }

    /// <summary>A certificate the signer issued, base64 DER.</summary>
    public string? Certificate { get; init; }

    /// <summary>The policy, signed (<c>published-policy/1</c>).</summary>
    public string? Policy { get; init; }

    /// <summary>The policy's number.</summary>
    public long? Sequence { get; init; }

    /// <summary>When the signer found its records were restored from a backup, until a person confirms it on the signer's machine.</summary>
    public DateTimeOffset? RestoredAt { get; init; }

    /// <summary>The reads of a secret or a source the new policy grants that the one the signer signed before did not.</summary>
    public string[]? Widened { get; init; }

    /// <summary><see cref="SignerProtocol.Publish"/>: why the signer did not take the number a peer holds (<see cref="SignerRequest.Held"/>); null when it
    /// took it or did not need it.</summary>
    public string? HeldRefused { get; init; }

    /// <summary><see cref="SignerProtocol.Publish"/>: each part asked for, signed, by its key.</summary>
    public Dictionary<string, string>? Parts { get; init; }

    /// <summary><see cref="SignerProtocol.Seal"/>: the zone's seal key, sealed for the request's key.</summary>
    public DbDataKit.Trust.WrappedSealKey? SealKey { get; init; }

    /// <summary><see cref="SignerProtocol.Seal"/>: true when the signer gave the zone's seal key before and its cluster is set up, so a host of the cluster gives it.</summary>
    public bool? SealHeld { get; init; }

    /// <summary><see cref="SignerProtocol.SealState"/>: true when the host of the zone's first node recorded that it set the zone's cluster up.</summary>
    public bool? SetUp { get; init; }

    /// <summary>
    /// <see cref="SignerProtocol.SealState"/>: the id of the cluster the host of the zone's first node set up last; null when the signer recorded the
    /// set-up before it kept the id.
    /// </summary>
    public string? Cluster { get; init; }

    /// <summary>How many certificates a revocation revoked.</summary>
    public int? Revoked { get; init; }

    /// <summary>The certificates asked for.</summary>
    public SignerCertificate[]? Certificates { get; init; }

    /// <summary><see cref="SignerProtocol.ManagementKey"/>: the signed key (<c>management-key/1</c>).</summary>
    public string? ManagementKey { get; init; }

    /// <summary><see cref="SignerProtocol.ManagementKey"/>: when the key stops being taken.</summary>
    public DateTimeOffset? NotAfter { get; init; }

    /// <summary><see cref="SignerProtocol.SignVersion"/>: the signature, <c>ed25519:&lt;key id&gt;:&lt;base64url&gt;</c>.</summary>
    public string? Signature { get; init; }

    /// <summary><see cref="SignerProtocol.Status"/>: the id of the publisher key the signer signs versions with.</summary>
    public string? Publisher { get; init; }

    public static SignerAnswer Ok() => new(SignerProtocol.Schema);

    public static SignerAnswer Refuse(string why) => new(SignerProtocol.Schema) { Refused = why };

    public static SignerAnswer Fail(string why) => new(SignerProtocol.Schema) { Error = why };
}
