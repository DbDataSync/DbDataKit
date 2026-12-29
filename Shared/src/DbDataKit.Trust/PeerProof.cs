using System.Globalization;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace DbDataKit.Trust;

/// <summary>
/// The calls a peer signs a request for with its suite certificate's key (<see cref="PeerProof"/>). Each call has a name of its own in the signed
/// text, so a proof made for one call is refused by every other.
/// </summary>
public static class ProofCalls
{
    /// <summary>A renewal of the peer's own certificate; the name is the certificate's.</summary>
    public const string Renew = "renew";

    /// <summary>A certificate of a vault node or of a zone's reconciler, asked by the host of its machine; the name is the certificate asked for.</summary>
    public const string Vault = "vault";

    /// <summary>The console's management key signed for an hour; the name is the console's.</summary>
    public const string ManagementKey = "management-key";

    /// <summary>A zone's seal key for the host of a node, sealed for the key its request names.</summary>
    public const string Seal = "seal";

    /// <summary>The requests for a zone's seal key that wait for a host of its cluster.</summary>
    public const string SealWaiting = "seal-waiting";

    /// <summary>A host of the cluster's answer to a waiting request for the seal key.</summary>
    public const string SealGiven = "seal-given";

    /// <summary>The first node's host says the zone's cluster is set up.</summary>
    public const string SealSetUp = "seal-set-up";

    /// <summary>Whether the zone's cluster was set up by the host of its first node.</summary>
    public const string SealState = "seal-state";

    /// <summary>The number of the published policy the peer holds; the request is the number in decimal.</summary>
    public const string Held = "held";
}

/// <summary>
/// A request signed with the peer's current suite certificate key: the call it is for (<see cref="ProofCalls"/>), the name asked for, the request, a
/// nonce of 16 random bytes and the time. So a call is made only by the holder of that certificate, even when it reaches the signer through the
/// console; a proof made for one call or one name is refused by every other; and the signer takes a proof within the suite's clock tolerance of its own
/// time, and each nonce once (it keeps the nonces it took in its records for <see cref="NonceLife"/>, across a restart).
/// Design: docs/suite-trust.md#renewal
/// </summary>
/// <param name="Nonce">16 random bytes, base64.</param>
/// <param name="Time">When the peer made the proof.</param>
/// <param name="Signature">The peer's current key's signature (IEEE P1363) over <see cref="Payload"/>, base64.</param>
public sealed record PeerProof(string Nonce, DateTimeOffset Time, string Signature)
{
    /// <summary>How long a nonce is kept once taken: a proof is taken within the clock tolerance on either side of the taker's time, so after twice
    /// the tolerance it is refused for its time anyway.</summary>
    public static readonly TimeSpan NonceLife = 2 * SuiteClock.Tolerance;

    /// <summary>What the signature covers: the proof's schema, the call, the name, the request, the nonce and the time in Unix seconds, one per line.</summary>
    public static byte[] Payload(string call, string name, string request, string nonce, DateTimeOffset time) =>
        Encoding.UTF8.GetBytes($"dbdatakit-peer-proof/1\n{call}\n{name}\n{request}\n{nonce}\n{time.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)}");

    /// <summary>A proof of <paramref name="request"/> for <paramref name="call"/> and <paramref name="name"/>, made with <paramref name="key"/> at <paramref name="now"/>.</summary>
    public static PeerProof Make(ECDsa key, string call, string name, string request, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(key);
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        var time = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds());
        return new PeerProof(nonce, time, Convert.ToBase64String(key.SignData(Payload(call, name, request, nonce, time), HashAlgorithmName.SHA256)));
    }

    /// <summary>Whether this proof's signature over <paramref name="request"/> for <paramref name="call"/> and <paramref name="name"/> verifies with
    /// <paramref name="certificate"/>'s key, whatever its time.</summary>
    public bool SignedBy(X509Certificate2 certificate, string call, string name, string request)
    {
        ArgumentNullException.ThrowIfNull(certificate);
        using var key = certificate.GetECDsaPublicKey();
        byte[] signature;
        try { signature = Convert.FromBase64String(Signature ?? ""); }
        catch (FormatException)
        {
            // recovery: a signature that is not base64 verifies nothing; the caller refuses the proof and says why
            return false;
        }
        return key is not null && key.VerifyData(Payload(call, name, request, Nonce ?? "", Time), signature, HashAlgorithmName.SHA256);
    }

    /// <summary>
    /// Why this proof is not good for <paramref name="certificate"/> at <paramref name="now"/>, or null when it is: its time must be within
    /// <see cref="SuiteClock.Tolerance"/>, and its signature verify with the certificate's key over this call, name and request. The nonce is the
    /// taker's to check (each one once, for <see cref="NonceLife"/>).
    /// </summary>
    public string? Problem(X509Certificate2 certificate, string call, string name, string request, DateTimeOffset now)
    {
        if ((now - Time).Duration() > SuiteClock.Tolerance)
            return $"the {call} request was signed at {Time:u}, more than {SuiteClock.Tolerance.TotalMinutes:0} minutes from the signer's time {now:u}; check the peer's clock";
        if (Nonce is not { Length: > 0 }) return $"the {call} request's proof carries no nonce";
        if (!SignedBy(certificate, call, name, request))
            return $"the {call} request for {(name.Length > 0 ? name : "no name")} is not signed with the key of the certificate it was made with, or was signed for another call or name";
        return null;
    }
}
