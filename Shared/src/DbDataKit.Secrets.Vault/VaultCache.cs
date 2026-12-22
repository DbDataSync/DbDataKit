using System.Collections.Concurrent;

namespace DbDataKit.Secrets.Vault;

/// <summary>What a value read from a vault is kept under: the connection, a stamp of its definition (a changed connection reads again) and the path.</summary>
public sealed record VaultCacheKey(string Connection, string Stamp, string Path);

/// <summary>
/// Where the vault provider keeps what it read. <see cref="Fresh"/> answers a read before the vault is asked; <see cref="Fallback"/> answers one the vault could not
/// (it was not reached, or answered 5xx or 429), so a cache that keeps values longer can bridge an outage. The default keeps values in memory only and has no fallback.
/// </summary>
public interface IVaultCache
{
    /// <summary>The fields kept for <paramref name="key"/> while they are fresh; null: ask the vault.</summary>
    IReadOnlyDictionary<string, string>? Fresh(VaultCacheKey key, DateTimeOffset now);

    /// <summary>Keeps what the vault answered, fresh for <paramref name="freshFor"/> (zero: the connection's cache is off, and only a fallback may keep it).</summary>
    void Put(VaultCacheKey key, IReadOnlyDictionary<string, string> fields, DateTimeOffset now, TimeSpan freshFor);

    /// <summary>What to answer when the vault could not be asked; null: the read fails.</summary>
    IReadOnlyDictionary<string, string>? Fallback(VaultCacheKey key, DateTimeOffset now);

    /// <summary>Forgets everything kept.</summary>
    void Forget();
}

/// <summary>The default cache: values in the part's memory for the connection's cache time, never on disk, and no fallback when the vault does not answer.</summary>
public sealed class MemoryVaultCache : IVaultCache
{
    private readonly ConcurrentDictionary<VaultCacheKey, (DateTimeOffset Until, IReadOnlyDictionary<string, string> Fields)> _entries = new();

    public IReadOnlyDictionary<string, string>? Fresh(VaultCacheKey key, DateTimeOffset now) =>
        _entries.TryGetValue(key, out var entry) && entry.Until > now ? entry.Fields : null;

    public void Put(VaultCacheKey key, IReadOnlyDictionary<string, string> fields, DateTimeOffset now, TimeSpan freshFor)
    {
        if (freshFor > TimeSpan.Zero) _entries[key] = (now + freshFor, fields);
        else _entries.TryRemove(key, out _);
    }

    public IReadOnlyDictionary<string, string>? Fallback(VaultCacheKey key, DateTimeOffset now) => null;

    public void Forget() => _entries.Clear();
}
