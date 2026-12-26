using DbDataKit.Trust;

namespace DbDataKit.State.Api;

/// <summary>
/// The publisher keys a group takes a signed version from: the keys the suite's signed policy names (<see cref="PublishedPolicy.Publishers"/>), the
/// same for every kind and every group. A key the signer replaced (<see cref="PolicyPublisher.Retired"/>) keeps the versions it signed and signs no
/// new one.
/// Design: docs/publishing.md#who-signs-a-version
/// </summary>
public interface IPublisherKeys
{
    /// <summary>Every key the group takes, the current one first; none when the group holds no policy.</summary>
    IReadOnlyList<PolicyPublisher> All();
}

/// <summary>The keys of the policy in a server's trust folder; none while it holds no policy, or one it cannot read.</summary>
public sealed class PolicyPublisherKeys(SuiteTrustFolder folder) : IPublisherKeys
{
    public IReadOnlyList<PolicyPublisher> All()
    {
        try { return folder.Policy()?.Publishers ?? []; }
        // recovery: a policy the server cannot read names no key, so every signed version is refused until the console pushes one it can
        catch (PublishedPolicyException) { return []; }
    }
}

/// <summary>A fixed list of keys: a command line that checks versions against keys a person gave, and tests.</summary>
public sealed class FixedPublisherKeys(params PolicyPublisher[] keys) : IPublisherKeys
{
    /// <summary>No key: every signed version is refused.</summary>
    public static readonly FixedPublisherKeys None = new();

    public IReadOnlyList<PolicyPublisher> All() => keys;

    /// <summary>The key with <paramref name="publicKey"/>, current since <paramref name="since"/>, as the policy names it.</summary>
    public static PolicyPublisher Of(ReadOnlySpan<byte> publicKey, DateTimeOffset since = default, DateTimeOffset? retiredAt = null) =>
        new(DbDataKit.Web.Trust.Fingerprints.Of(publicKey), Url.Encode(publicKey), since, retiredAt);
}
