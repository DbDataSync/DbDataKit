using DbDataKit.Trust;
using DbDataKit.Web.Trust;

namespace DbDataKit.State.Api.Tests;

/// <summary>The publisher keys a test's policy names: added and replaced as the signer would, the same for every kind.</summary>
internal sealed class TestPublisherKeys : IPublisherKeys
{
    private readonly List<PolicyPublisher> _keys = [];

    public IReadOnlyList<PolicyPublisher> All()
    {
        lock (_keys) return [.. _keys];
    }

    /// <summary>The policy names <paramref name="key"/> from now on.</summary>
    public void Add(ConsoleSigningKey key)
    {
        lock (_keys) _keys.Add(FixedPublisherKeys.Of(key.PublicKey, DateTimeOffset.UtcNow));
    }

    /// <summary>The signer replaced <paramref name="key"/>: the policy names it as retired; false when it names no such key, or it is retired already.</summary>
    public bool Retire(ConsoleSigningKey key)
    {
        lock (_keys)
        {
            var at = _keys.FindIndex(k => k.KeyId == key.Fingerprint && !k.Retired);
            if (at < 0) return false;
            _keys[at] = _keys[at] with { RetiredAt = DateTimeOffset.UtcNow };
            return true;
        }
    }
}
