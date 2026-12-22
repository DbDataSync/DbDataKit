using DbDataKit.Connections;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.Server;
using DbDataKit.Testing.Vault;

namespace DbDataKit.Server.Tests;

/// <summary>The console keeps vault connections on its Connections page and sends them to the services that read from them; it reads no value from a vault itself, and each vault kind has a template that reads.</summary>
public sealed class ConsoleVaultConnectionsTests : IAsyncLifetime
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ddk-console-vault-" + Guid.NewGuid().ToString("N")[..8]);
    private FakeVault _vault = null!;
    private ConsoleConnections _connections = null!;
    private EncryptedFileSecretStore _store = null!;

    public async ValueTask InitializeAsync()
    {
        _vault = await FakeVault.StartAsync();
        var settings = new ConsoleSettings(_directory, new Uri("https://localhost:0"));
        Directory.CreateDirectory(settings.Volume);
        _store = new EncryptedFileSecretStore(SecretKeys.StoreDirectory(settings.Volume), SecretKeys.Open(settings.Volume, new SecretKeyOptions()));
        _connections = new ConsoleConnections(settings, _store);
        Directory.CreateDirectory(_connections.Folder);
    }

    public async ValueTask DisposeAsync()
    {
        await _vault.DisposeAsync();
        TestFolders.Delete(_directory);
    }

    [Fact]
    public async Task The_console_keeps_a_vault_connection_but_reads_no_value_from_it_and_Test_says_who_signs_in()
    {
        File.WriteAllText(_connections.FileOf("corp"), ConsoleConnections.Template(ConnectionKinds.OpenBao, "corp").Replace("https://vault.example.com:8200", _vault.Address.Replace("http:", "https:", StringComparison.Ordinal), StringComparison.Ordinal));
        File.WriteAllText(_connections.FileOf("crm"), "schema: connection/2\nkind: http\nname: crm\nendpoint: https://crm.example.com/api\nsign_in:\n  method: api_key\n  key_secret: vault:corp/apis/crm#key\n");

        Assert.All(_connections.Read(), c => Assert.True(c.Result.Ok, string.Join("\n", c.Result.Diagnostics)));
        var refused = await Assert.ThrowsAsync<SecretNotFoundException>(async () => await _connections.Secrets.ResolveAsync(SecretRef.Parse(_connections.Find("crm")!.SignIn!.KeySecret!)));
        Assert.Contains("The console reads no value from a vault", refused.Message);

        var test = await _connections.TestAsync("corp");
        Assert.NotNull(test);
        Assert.False(test.Ok);
        Assert.Contains("does not sign in to the vault 'corp'", test.Message);
        Assert.Empty(_vault.Requests);
    }

    [Theory]
    [InlineData(ConnectionKinds.OpenBao)]
    [InlineData(ConnectionKinds.HashiCorpVault)]
    [InlineData(ConnectionKinds.AzureKeyVault)]
    public void The_template_of_each_vault_kind_reads(string kind)
    {
        var read = ConsoleConnections.Check("corp", ConsoleConnections.Template(kind, "corp"));
        Assert.True(read.Ok, string.Join("\n", read.Diagnostics));
        Assert.Contains(kind, ConnectionOperations.Kinds);
    }
}
