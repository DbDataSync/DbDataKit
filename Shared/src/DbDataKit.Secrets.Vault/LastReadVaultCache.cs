using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DbDataKit.Secrets.Vault;

/// <summary>The limits of how long a service runs on the last value it read when its vault does not answer.</summary>
public static class VaultCacheLimits
{
    /// <summary>The limit of a secret whose rule names none.</summary>
    public static readonly TimeSpan Default = TimeSpan.FromHours(24);

    /// <summary>The longest limit a rule may give: past it, a value read before an outage is too old to trust.</summary>
    public static readonly TimeSpan Ceiling = TimeSpan.FromHours(72);
}

/// <summary>
/// A service's last-read cache: values are fresh in memory for the connection's cache time, as <see cref="MemoryVaultCache"/> keeps them, and the last
/// value read of each secret is also kept in the service's own encrypted store, so the service runs on it while its vault does not answer. Each secret has
/// an age limit (<paramref name="limitOf"/>, under <see cref="VaultCacheLimits.Ceiling"/>); null turns the last-read copy off for that secret. A value
/// past its limit fails, naming the connection, the path and the time it was read.
/// Design: docs/vaults.md#when-the-vault-does-not-answer
/// </summary>
/// <param name="store">The service's own store; entries are named <c>dbdatakit:server:vault-cache:&lt;hash&gt;</c>.</param>
/// <param name="reader">The same store, read by reference.</param>
/// <param name="limitOf">The age limit of a secret, or null when it may not be kept.</param>
public sealed class LastReadVaultCache(ISecretStore store, ISecretProvider reader, Func<VaultCacheKey, TimeSpan?> limitOf) : IVaultCache
{
    public const string Kind = "vault-cache";
    private const string Product = "server";
    private readonly MemoryVaultCache _memory = new();

    public ValueTask<IReadOnlyDictionary<string, string>?> FreshAsync(VaultCacheKey key, DateTimeOffset now, CancellationToken ct) => _memory.FreshAsync(key, now, ct);

    public async ValueTask PutAsync(VaultCacheKey key, IReadOnlyDictionary<string, string> fields, DateTimeOffset now, TimeSpan freshFor, CancellationToken ct)
    {
        await _memory.PutAsync(key, fields, now, freshFor, ct).ConfigureAwait(false);
        if (Limit(key) is null)
        {
            await store.DeleteAsync(NameOf(key), ct).ConfigureAwait(false);
            return;
        }
        var entry = JsonSerializer.Serialize(new Entry(key.Connection, key.Stamp, key.Path, now, new Dictionary<string, string>(fields, StringComparer.Ordinal)));
        using var value = SecretValue.From(entry);
        await store.SetAsync(NameOf(key), value, ct).ConfigureAwait(false);
    }

    public async ValueTask<VaultKept?> FallbackAsync(VaultCacheKey key, DateTimeOffset now, CancellationToken ct)
    {
        using var value = await reader.TryResolveAsync(NameOf(key).ToRef(), ct).ConfigureAwait(false);
        if (value is null) return null;
        var entry = JsonSerializer.Deserialize<Entry>(value.Reveal());
        // another definition of the connection may name another vault: its values are not this one's
        if (entry is null || entry.Connection != key.Connection || entry.Path != key.Path || entry.Stamp != key.Stamp) return null;
        if (Limit(key) is not { } limit)
        {
            await store.DeleteAsync(NameOf(key), ct).ConfigureAwait(false);
            return null;
        }
        if (now - entry.ReadAt > limit)
            throw new VaultReadException($"vault:{key.Connection}/{key.Path}", key.Connection, key.Path,
                $"The vault connection '{key.Connection}' did not answer, and the last value of '{key.Path}' this service read ({entry.ReadAt:u}) is older than its limit of {Describe(limit)}.", temporary: true);
        return new VaultKept(entry.Fields, entry.ReadAt + limit);
    }

    /// <summary>Forgets one secret, in memory and in the store: a newer policy no longer grants it.</summary>
    public async ValueTask DropAsync(string connection, string path, CancellationToken ct)
    {
        _memory.Forget(connection, path);
        await store.DeleteAsync(NameOf(connection, path), ct).ConfigureAwait(false);
    }

    public async ValueTask ForgetAsync(CancellationToken ct)
    {
        await _memory.ForgetAsync(ct).ConfigureAwait(false);
        var names = new List<SecretName>();
        await foreach (var name in store.ListAsync($"{SecretName.Root}:{Product}:{Kind}:", ct).ConfigureAwait(false)) names.Add(name);
        foreach (var name in names) await store.DeleteAsync(name, ct).ConfigureAwait(false);
    }

    private TimeSpan? Limit(VaultCacheKey key) => limitOf(key) is { } limit && limit > TimeSpan.Zero ? (limit > VaultCacheLimits.Ceiling ? VaultCacheLimits.Ceiling : limit) : null;

    private static SecretName NameOf(VaultCacheKey key) => NameOf(key.Connection, key.Path);

    // one entry per connection and path, so a changed definition replaces the value rather than leaving an old one behind
    private static SecretName NameOf(string connection, string path) =>
        new(Product, Kind, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(connection + "\n" + path)))[..32]);

    private static string Describe(TimeSpan t) => t.TotalHours >= 1 && t.TotalHours == Math.Floor(t.TotalHours) ? $"{t.TotalHours:0}h" : $"{t.TotalMinutes:0}m";

    private sealed record Entry(string Connection, string Stamp, string Path, DateTimeOffset ReadAt, Dictionary<string, string> Fields);
}
