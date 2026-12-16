using System.Security.Cryptography.X509Certificates;

namespace DbDataKit.Hosting.Certificates;

/// <summary>Where a shared certificate is kept: the one served now, and the one made for the next switch.</summary>
public enum CertificateSlot
{
    Current,
    Next,
}

/// <summary>
/// A place the instances of a group keep one certificate for all of them, so every instance behind the group's address presents the same one and a
/// console that trusts it reaches any of them. Each slot holds one certificate with its key; a write that finds another instance's write first keeps that one.
/// </summary>
public interface ICertificateShare
{
    /// <summary>Whether this instance can use the share now; when false, the instance keeps its own certificate.</summary>
    bool Enabled { get; }

    /// <summary>The certificate in the slot; null when there is none or it cannot be read.</summary>
    X509Certificate2? Get(CertificateSlot slot);

    /// <summary>
    /// Puts <paramref name="certificate"/> in the slot when the slot still holds <paramref name="replacing"/> (null: when it is empty), and returns what the
    /// slot holds afterwards: <paramref name="certificate"/>, or what another instance put there first.
    /// </summary>
    X509Certificate2 Offer(CertificateSlot slot, X509Certificate2 certificate, X509Certificate2? replacing);

    /// <summary>Puts <paramref name="certificate"/> in the slot whatever it holds.</summary>
    void Put(CertificateSlot slot, X509Certificate2 certificate);

    /// <summary>Empties the slot.</summary>
    void Clear(CertificateSlot slot);
}
