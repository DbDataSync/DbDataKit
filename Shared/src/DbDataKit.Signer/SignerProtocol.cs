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

    /// <summary>The longest line either side takes: a hand-over carries the whole records file.</summary>
    public const int MaxLine = 4 * 1024 * 1024;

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

    /// <summary>Revokes every current certificate of an instance.</summary>
    public const string Revoke = "revoke";

    /// <summary>Numbers and signs the policy with the revocation list and the issued list.</summary>
    public const string Publish = "publish";

    /// <summary>The certificates the signer issued that have not ended.</summary>
    public const string Certificates = "certificates";

    /// <summary>The signer's numbers: its root, whether it still holds the root, the policy's number, the certificates.</summary>
    public const string Status = "status";

    /// <summary>Takes over the certificates and the policy's number the console kept before the signer, once, while the signer has none.</summary>
    public const string Adopt = "adopt";

    /// <summary>
    /// Takes the keys and the records a signer in the console's process kept, once, while this signer has issued no certificate and signed no policy:
    /// how they move when the host first runs the signer in a container of its own.
    /// </summary>
    public const string HandOver = "hand-over";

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

    /// <summary>The name the console expects the certificate to carry (<c>dbdatakit:runner:eu:runner-1</c>); the signer refuses a join whose token gives another.</summary>
    public string? Name { get; init; }

    /// <summary><see cref="SignerProtocol.Console"/>, <see cref="SignerProtocol.Renew"/>: the certificate request, base64 DER.</summary>
    public string? Request { get; init; }

    /// <summary><see cref="SignerProtocol.Console"/>: the DNS names and addresses the console's certificate names.</summary>
    public string[]? Addresses { get; init; }

    /// <summary><see cref="SignerProtocol.Renew"/>: the certificate the peer presented, base64 DER.</summary>
    public string? Certificate { get; init; }

    /// <summary><see cref="SignerProtocol.Renew"/>: the proof signed with that certificate's key.</summary>
    public RenewalProof? Proof { get; init; }

    /// <summary><see cref="SignerProtocol.Revoke"/>, <see cref="SignerProtocol.Certificates"/>: the instance (every instance when null for the list);
    /// <see cref="SignerProtocol.Console"/>: the console's id.</summary>
    public string? Instance { get; init; }

    /// <summary><see cref="SignerProtocol.Publish"/>: the text of <c>trust-policy.yaml</c>; null to sign the text the signer signed last.</summary>
    public string? PolicyText { get; init; }

    /// <summary><see cref="SignerProtocol.Publish"/>: the console's token key, base64url Ed25519, which the policy carries.</summary>
    public string? ConsoleKey { get; init; }

    /// <summary><see cref="SignerProtocol.Publish"/>, <see cref="SignerProtocol.Renew"/>: the number of the policy a peer holds, when a peer asked.</summary>
    public long? Held { get; init; }

    /// <summary>
    /// <see cref="SignerProtocol.Publish"/>: the ODBC proxies the console manages, with their Flight listeners; the signer lists only those it holds a
    /// current certificate for, of the same group.
    /// </summary>
    public JoinedProxy[]? Proxies { get; init; }

    /// <summary><see cref="SignerProtocol.Adopt"/>: what the console kept before the signer.</summary>
    public SignerAdoption? Adoption { get; init; }

    /// <summary><see cref="SignerProtocol.HandOver"/>: what the signer in the console's process kept.</summary>
    public SignerHandOver? HandOver { get; init; }
}

/// <summary>
/// What a signer in the console's process kept, handed to the signer in its own container.
/// </summary>
/// <param name="Authority">The issuing key, the policy key and their certificates, as the signer's secret store keeps them.</param>
/// <param name="Root">The root's key and certificate, when the signer still held them; null once a person exported the root.</param>
/// <param name="Records">The records file's text (<c>signer-records/1</c>); null when it had none.</param>
public sealed record SignerHandOver(string Authority, string? Root, string? Records);

/// <summary>A join token, as the console tells the signer of it.</summary>
public sealed record SignerToken(string? Verifier, string? Product, string? Group, string[]? Ceiling, DateTimeOffset? ExpiresAt);

/// <summary>What the console kept before the signer: the certificates it issued and the policy's number.</summary>
public sealed record SignerAdoption(SignerCertificateRow[]? Certificates, long? Sequence, string? Digest, string? PolicyText, DateTimeOffset? RestoredAt);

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

    /// <summary>How many certificates a revocation revoked.</summary>
    public int? Revoked { get; init; }

    /// <summary>The certificates asked for.</summary>
    public SignerCertificate[]? Certificates { get; init; }

    /// <summary>When the console's records were taken over.</summary>
    public DateTimeOffset? AdoptedAt { get; init; }

    public static SignerAnswer Ok() => new(SignerProtocol.Schema);

    public static SignerAnswer Refuse(string why) => new(SignerProtocol.Schema) { Refused = why };

    public static SignerAnswer Fail(string why) => new(SignerProtocol.Schema) { Error = why };
}
