namespace DbDataKit.Secrets.Vault;

/// <summary>How a part adds the vault provider to its chain of providers.</summary>
public static class VaultChains
{
    /// <summary>The folder of a server's own vault connections: <c>vaults/</c> in its directory.</summary>
    public const string FolderName = "vaults";

    /// <summary>The folder <c>vaults/</c> in <paramref name="directory"/>.</summary>
    public static string FolderIn(string directory) => Path.Combine(directory, FolderName);

    /// <summary>
    /// <paramref name="providers"/> and, last, the provider of <c>vault:</c> references over <paramref name="connections"/>. A vault connection's own sign-in secrets
    /// are read from <paramref name="providers"/> alone, so a vault's token is never read from a vault.
    /// </summary>
    public static List<ISecretProvider> With(IEnumerable<ISecretProvider> providers, IVaultConnections connections, VaultProviderOptions? options = null)
    {
        var list = providers.ToList();
        list.Add(new VaultSecretProvider(connections, new SecretResolverChain([.. list]), options));
        return list;
    }

    /// <summary><see cref="With(IEnumerable{ISecretProvider}, IVaultConnections, VaultProviderOptions?)"/> over the folder <c>vaults/</c> of <paramref name="directory"/>.</summary>
    public static List<ISecretProvider> With(IEnumerable<ISecretProvider> providers, string directory, VaultProviderOptions? options = null) =>
        With(providers, new VaultConnectionFolder(FolderIn(directory)), options);
}
