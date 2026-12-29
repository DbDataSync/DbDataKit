namespace DbDataKit.Secrets.Vault;

/// <summary>How a service adds the vault provider to its chain of providers.</summary>
public static class VaultChains
{
    /// <summary>The folder of a server's own vault connections: <c>vaults/</c> in its directory.</summary>
    public const string FolderName = "vaults";

    /// <summary>The folder <c>vaults/</c> in <paramref name="directory"/>.</summary>
    public static string FolderIn(string directory) => Path.Combine(directory, FolderName);

    /// <summary>
    /// <paramref name="providers"/> and, last, the provider of <c>vault:</c> references over <paramref name="connections"/>. The service signs in to a vault as itself
    /// (<see cref="VaultProviderOptions.Peer"/>, or in Azure its managed identity), so no provider is asked for a vault's sign-in.
    /// </summary>
    public static List<ISecretProvider> With(IEnumerable<ISecretProvider> providers, IVaultConnections connections, VaultProviderOptions? options = null)
    {
        var list = providers.ToList();
        list.Add(new VaultSecretProvider(connections, options));
        return list;
    }

    /// <summary>The options of a service that holds a suite trust folder: it signs in with its suite certificate and records each vault link in <paramref name="links"/>.</summary>
    public static VaultProviderOptions Of(DbDataKit.Trust.SuiteTrustFolder folder, DbDataKit.Monitoring.LinkBook links,
        Microsoft.Extensions.Logging.ILogger? log = null) =>
        new() { Peer = VaultPeerTrust.Of(folder), Links = links, Log = log };

    /// <summary>
    /// The options of a service that has its own encrypted store: the last value read of each secret is kept there with <see cref="VaultCacheLimits.Default"/> as its
    /// age limit, so the service runs through an outage of its vault. A service with no store keeps values in memory only.
    /// </summary>
    public static VaultProviderOptions LastReadIn(ISecretProvider? store, VaultProviderOptions? options = null)
    {
        var o = options ?? new VaultProviderOptions();
        return store is ISecretStore writable && o.Cache is null ? o with { Cache = new LastReadVaultCache(writable, store, _ => VaultCacheLimits.Default) } : o;
    }

    /// <summary><see cref="With(IEnumerable{ISecretProvider}, IVaultConnections, VaultProviderOptions?)"/> over the folder <c>vaults/</c> of <paramref name="directory"/>.</summary>
    public static List<ISecretProvider> With(IEnumerable<ISecretProvider> providers, string directory, VaultProviderOptions? options = null) =>
        With(providers, new VaultConnectionFolder(FolderIn(directory)), options);
}
