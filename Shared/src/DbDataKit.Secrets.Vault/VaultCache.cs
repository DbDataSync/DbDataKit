using System.Collections.Concurrent;

namespace DbDataKit.Secrets.Vault;

/// <summary>What a value read from a vault is kept under: the connection, a stamp of its definition (a changed connection reads again) and the path.</summary>
public sealed record VaultCacheKey(string Connection, string Stamp, string Path);

/// <summary>A value kept from before the vault stopped answering: its fields, and the time after which it is too old to use.</summary>
public sealed record VaultKept(IReadOnlyDictionary<string, string> Fields, DateTimeOffset Until);

/// <summary>
/// Where the vault provider keeps what it read. <see cref="FreshAsync"/> answers a read before the vault is asked; <see cref="FallbackAsync"/> answers one the vault could not
/// (it was not reached, or answered 5xx or 429), so a cache that keeps values longer can bridge an outage. The default keeps values in memory only and has no fallback.
/// The provider writes nothing to disk itself: a cache that keeps values on disk belongs to the service that gives it (<see cref="LastReadVaultCache"/>).
/// Design: docs/vaults.md#how-long-a-value-is-kept
/// </summary>
public interface IVaultCache
{
    /// <summary>The fields kept for <paramref name="key"/> while they are fresh; null: ask the vault.</summary>
    ValueTask<IReadOnlyDictionary<string, string>?> FreshAsync(VaultCacheKey key, DateTimeOffset now, CancellationToken ct);

    /// <summary>Keeps what the vault answered, fresh for <paramref name="freshFor"/> (zero: the connection's cache is off, and only a fallback may keep it).</summary>
    ValueTask PutAsync(VaultCacheKey key, IReadOnlyDictionary<string, string> fields, DateTimeOffset now, TimeSpan freshFor, CancellationToken ct);

    /// <summary>What to answer when the vault could not be asked, and until when it may be used; null: the read fails with the vault's error.</summary>
    ValueTask<VaultKept?> FallbackAsync(VaultCacheKey key, DateTimeOffset now, CancellationToken ct);

    /// <summary>Forgets everything kept.</summary>
    ValueTask ForgetAsync(CancellationToken ct);
}

/// <summary>The default cache: values in the service's memory for the connection's cache time, never on disk, and no fallback when the vault does not answer.</summary>
public sealed class MemoryVaultCache : IVaultCache
{
    private readonly ConcurrentDictionary<VaultCacheKey, (DateTimeOffset Until, IReadOnlyDictionary<string, string> Fields)> _entries = new();

    public ValueTask<IReadOnlyDictionary<string, string>?> FreshAsync(VaultCacheKey key, DateTimeOffset now, CancellationToken ct) =>
        ValueTask.FromResult(_entries.TryGetValue(key, out var entry) && entry.Until > now ? entry.Fields : null);

    public ValueTask PutAsync(VaultCacheKey key, IReadOnlyDictionary<string, string> fields, DateTimeOffset now, TimeSpan freshFor, CancellationToken ct)
    {
        if (freshFor > TimeSpan.Zero) _entries[key] = (now + freshFor, fields);
        else _entries.TryRemove(key, out _);
        return ValueTask.CompletedTask;
    }

    public ValueTask<VaultKept?> FallbackAsync(VaultCacheKey key, DateTimeOffset now, CancellationToken ct) => ValueTask.FromResult<VaultKept?>(null);

    /// <summary>Forgets what is kept for one connection and path, such as a secret a newer policy no longer grants.</summary>
    public void Forget(string connection, string path)
    {
        foreach (var key in _entries.Keys.Where(k => k.Connection == connection && k.Path == path)) _entries.TryRemove(key, out _);
    }

    public ValueTask ForgetAsync(CancellationToken ct)
    {
        _entries.Clear();
        return ValueTask.CompletedTask;
    }
}
