using DbDataKit.Testing.Vault;
using DbDataStore.Server;

namespace DbDataStore.Tests;

/// <summary>A model's connection may name its write login's password in a vault: the folder's <c>vaults/</c> connection is read, signed in to by the machine's identity, and nothing else is needed.</summary>
public sealed class StoreVaultSecretsTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("store-vault-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public async Task The_write_login_s_password_is_read_from_the_vault_connection_of_the_folder()
    {
        await using var vault = await FakeVault.StartAsync();
        vault.PutAzure("store-customers", "vault-written");
        Directory.CreateDirectory(Path.Combine(_dir, "vaults"));
        File.WriteAllText(Path.Combine(_dir, "vaults", "corp.yaml"), $"schema: connection/2\nkind: azure-key-vault\nname: corp\nendpoint: {vault.Address}\nsign_in:\n  method: integrated\n");
        Directory.CreateDirectory(Path.Combine(_dir, StoreConnections.Folder));
        File.WriteAllText(StoreConnections.FileOf(_dir, "customers"), "schema: connection/1\nname: customers\nengine: postgres\naddress: { host: db01, database: crm }\nwrite_login: { mode: sql, user: writer, password_secret: 'vault:corp/store-customers' }\n");

        var (engine, connectionString) = await new StoreConnections(_dir, vault: new() { ManagedIdentityEndpoint = new Uri(vault.Address + "/metadata/identity/oauth2/token") }).WriteConnectionStringAsync("customers", CancellationToken.None);

        Assert.Equal("postgres", engine);
        Assert.Contains("vault-written", connectionString, StringComparison.Ordinal);
    }
}
