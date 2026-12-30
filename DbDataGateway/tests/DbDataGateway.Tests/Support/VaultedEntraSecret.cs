using DbDataKit.Secrets.Vault;
using DbDataKit.Testing.Vault;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataGateway.Tests.Support;

/// <summary>
/// The Entra app's secret of a stand-in tenant, kept in a fake vault: an Azure Key Vault connection named <c>corp</c> in a data directory's <c>vaults/</c>,
/// reached with the machine's managed identity, which the fake answers too.
/// </summary>
internal sealed class VaultedEntraSecret : IAsyncDisposable
{
    public const string Reference = "vault:corp/entra";

    private readonly FakeVault _vault;

    private VaultedEntraSecret(FakeVault vault) => _vault = vault;

    /// <summary>A vault that holds <paramref name="secret"/>, with its connection written into each of <paramref name="dataDirectories"/>.</summary>
    public static async Task<VaultedEntraSecret> StartAsync(string secret, params string[] dataDirectories)
    {
        var vault = await FakeVault.StartAsync();
        vault.PutAzure("entra", secret);
        foreach (var directory in dataDirectories)
        {
            var folder = VaultChains.FolderIn(directory);
            Directory.CreateDirectory(folder);
            await File.WriteAllTextAsync(Path.Combine(folder, "corp.yaml"), $"schema: connection/2\nkind: azure-key-vault\nname: corp\nendpoint: {vault.Address}\nsign_in:\n  method: integrated\n");
        }
        return new VaultedEntraSecret(vault);
    }

    /// <summary>Points the Gateway under test at the fake's managed identity, in place of the machine's.</summary>
    public void Services(IServiceCollection services) =>
        services.AddSingleton(new VaultProviderOptions { ManagedIdentityEndpoint = new Uri(_vault.Address + "/metadata/identity/oauth2/token") });

    public ValueTask DisposeAsync() => _vault.DisposeAsync();
}
