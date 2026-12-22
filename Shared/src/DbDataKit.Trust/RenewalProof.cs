using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace DbDataKit.Trust;

/// <summary>
/// A renewal signed with the member's current certificate key: the new key's request, a nonce of 16 random bytes and the time, so a renewal is made
/// only by the holder of the certificate it replaces, even when the call reaches the authority through another program. The authority takes a proof
/// within the suite's clock tolerance of its own time, and each nonce once.
/// Design: docs/suite-trust.md#renewal
/// </summary>
/// <param name="Nonce">16 random bytes, base64.</param>
/// <param name="Time">When the member made the proof.</param>
/// <param name="Signature">The member's current key's signature (IEEE P1363) over <see cref="Payload"/>, base64.</param>
public sealed record RenewalProof(string Nonce, DateTimeOffset Time, string Signature)
{
    /// <summary>What the signature covers: the proof's kind, the request, the nonce and the time in Unix seconds, one per line.</summary>
    public static byte[] Payload(string request, string nonce, DateTimeOffset time) =>
        Encoding.UTF8.GetBytes($"dbdatakit-renewal/1\n{request}\n{nonce}\n{time.ToUnixTimeSeconds()}");

    /// <summary>A proof of <paramref name="request"/> made with <paramref name="key"/> at <paramref name="now"/>.</summary>
    public static RenewalProof Make(ECDsa key, string request, DateTimeOffset now)
    {
        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));
        var time = DateTimeOffset.FromUnixTimeSeconds(now.ToUnixTimeSeconds());
        return new RenewalProof(nonce, time, Convert.ToBase64String(key.SignData(Payload(request, nonce, time), HashAlgorithmName.SHA256)));
    }

    /// <summary>
    /// Why this proof of <paramref name="request"/> is not good for <paramref name="certificate"/> at <paramref name="now"/>, or null when it is: its
    /// signature must verify with the certificate's key, its time be within <see cref="SuiteClock.Tolerance"/>, and its nonce unseen in <paramref name="seen"/>.
    /// </summary>
    public string? Problem(X509Certificate2 certificate, string request, DateTimeOffset now, RenewalNonces seen)
    {
        if ((now - Time).Duration() > SuiteClock.Tolerance)
            return $"the renewal was signed at {Time:u}, more than {SuiteClock.Tolerance.TotalMinutes:0} minutes from the authority's time {now:u}; check the member's clock";
        using var key = certificate.GetECDsaPublicKey();
        byte[] signature;
        try { signature = Convert.FromBase64String(Signature); }
        catch (FormatException) { return "the renewal's signature is not base64"; }
        if (key is null || !key.VerifyData(Payload(request, Nonce, Time), signature, HashAlgorithmName.SHA256))
            return "the renewal is not signed with the key of the certificate it renews";
        if (!seen.Take(Nonce, now)) return "the renewal's nonce was used before; a renewal is never replayed";
        return null;
    }
}

/// <summary>The nonces of renewals an authority took, kept for twice the clock tolerance, after which a proof is refused for its time anyway.</summary>
public sealed class RenewalNonces
{
    private readonly ConcurrentDictionary<string, DateTimeOffset> _seen = new(StringComparer.Ordinal);

    /// <summary>Takes <paramref name="nonce"/> at <paramref name="now"/>; false when it was taken before.</summary>
    public bool Take(string nonce, DateTimeOffset now)
    {
        foreach (var (old, at) in _seen)
            if (now - at > 2 * SuiteClock.Tolerance) _seen.TryRemove(old, out _);
        return _seen.TryAdd(nonce, now);
    }
}
