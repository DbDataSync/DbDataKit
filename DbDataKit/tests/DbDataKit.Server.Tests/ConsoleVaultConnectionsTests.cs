using DbDataKit.Connections;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.Server;
using DbDataKit.Testing.Vault;

namespace DbDataKit.Server.Tests;

/// <summary>The console keeps vault connections on its Connections page: a connection's secret can be a <c>vault:</c> reference to one, Test signs in to it, and each vault kind has a template that reads.</summary>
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

    private async Task KeepAsync(string connection, string field, string value)
    {
        using var secret = SecretValue.From(value);
        await _store.SetAsync(ConsoleConnections.SecretNameFor(connection, field), secret);
    }

    [Fact]
    public async Task An_API_connection_s_key_is_read_from_a_vault_connection_the_console_keeps_and_Test_signs_in_to_the_vault()
    {
        _vault.AddAppRole("role-1", "secret-1").Put("secret", "apis/crm", new Dictionary<string, string> { ["key"] = "crm-api-key" });
        File.WriteAllText(_connections.FileOf("corp"), ConsoleConnections.Template(ConnectionKinds.OpenBao, "corp").Replace("https://vault.example.com:8200", _vault.Address, StringComparison.Ordinal).Replace("00000000-0000-0000-0000-000000000000", "role-1", StringComparison.Ordinal));
        await KeepAsync("corp", "client_secret", "secret-1");
        File.WriteAllText(_connections.FileOf("crm"), "schema: connection/2\nkind: http\nname: crm\nendpoint: https://crm.example.com/api\nsign_in:\n  method: api_key\n  key_secret: vault:corp/apis/crm#key\n");

        Assert.All(_connections.Read(), c => Assert.True(c.Result.Ok, string.Join("\n", c.Result.Diagnostics)));
        using (var key = await _connections.Secrets.ResolveAsync(SecretRef.Parse(_connections.Find("crm")!.SignIn!.KeySecret!)))
            Assert.Equal("crm-api-key", key.RevealString());

        var test = await _connections.TestAsync("corp");
        Assert.NotNull(test);
        Assert.True(test.Ok, test.Message);
        Assert.Contains("Signed in to the vault (approle)", test.Message);
    }

    [Fact]
    public async Task Test_of_a_vault_whose_sign_in_is_refused_says_so_without_a_secret()
    {
        File.WriteAllText(_connections.FileOf("corp"), $"schema: connection/2\nkind: hashicorp-vault\nname: corp\nendpoint: {_vault.Address}\nsign_in:\n  method: token\n  key_secret: {ConsoleConnections.ReferenceFor("corp", "key")}\n");
        await KeepAsync("corp", "key", "s.not-a-token");

        var test = await _connections.TestAsync("corp");
        Assert.NotNull(test);
        Assert.False(test.Ok);
        Assert.True(test.Reached);
        Assert.Contains("HTTP 403", test.Message);
        Assert.DoesNotContain("s.not-a-token", test.Message);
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
