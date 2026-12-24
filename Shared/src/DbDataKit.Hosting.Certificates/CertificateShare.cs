using System.Security.Cryptography.X509Certificates;

namespace DbDataKit.Hosting.Certificates;

/// <summary>
/// A place the instances of a group keep one certificate for all of them, so every instance behind the group's address presents the same one and a
/// client that trusts it reaches any of them. It holds one certificate with its key; a write that finds another instance's write first keeps that one.
/// </summary>
public interface ICertificateShare
{
    /// <summary>Whether this instance can use the share now; when false, the instance keeps its own certificate.</summary>
    bool Enabled { get; }

    /// <summary>The certificate kept in the share; null when there is none or it cannot be read.</summary>
    X509Certificate2? Get();

    /// <summary>
    /// Keeps <paramref name="certificate"/> when the share still holds <paramref name="replacing"/> (null: when it is empty), and returns what the share
    /// holds afterwards: <paramref name="certificate"/>, or what another instance put there first.
    /// </summary>
    X509Certificate2 Offer(X509Certificate2 certificate, X509Certificate2? replacing);
}
