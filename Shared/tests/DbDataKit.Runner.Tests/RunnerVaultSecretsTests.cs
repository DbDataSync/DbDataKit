using DbDataKit.Secrets;
using DbDataKit.State;
using DbDataKit.Testing.State;
using DbDataKit.Testing.Vault;

namespace DbDataKit.Runner.Tests;

/// <summary>The runner's chain reads <c>vault:</c> references from the vault connections in its <c>vaults/</c> folder and from the copies the console handed over, the file first.</summary>
public sealed class RunnerVaultSecretsTests : IDisposable
{
    private readonly TestStateDatabases _engines = new();
    private readonly string _dir = Directory.CreateTempSubdirectory("runner-vault-").FullName;

    public void Dispose()
    {
        _engines.Dispose();
        Directory.Delete(_dir, recursive: true);
    }

    private static string Connection(string address, string token) => $"""
        schema: connection/2
        kind: openbao
        name: corp
        endpoint: {address}
        sign_in:
          method: token
          key_secret: env:{token}
        """;

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public async Task A_slot_s_login_in_a_vault_is_read_through_a_copy_the_console_sent_and_a_file_of_the_runner_wins(string engine)
    {
        await using var copyVault = await FakeVault.StartAsync();
        copyVault.AddToken("s.copy").Put("secret", "db/orders", new Dictionary<string, string> { ["password"] = "from-the-copy" });
        await using var fileVault = await FakeVault.StartAsync();
        fileVault.AddToken("s.file").Put("secret", "db/orders", new Dictionary<string, string> { ["password"] = "from-the-file" });
        var variables = new Dictionary<string, string?> { ["DBDATAKIT_TEST_COPY_TOKEN"] = "s.copy", ["DBDATAKIT_TEST_FILE_TOKEN"] = "s.file" };

        var copies = new ConnectionCopies(_engines.Create(engine).Open([RunnerModule.Module], StateScope.Standalone));
        copies.Put("corp", "openbao", Connection(copyVault.Address, "DBDATAKIT_TEST_COPY_TOKEN"), "ada");
        var settings = new RunnerHostSettings(_dir) { Channels = ["prod"] };
        var store = new EnvSecretProvider(variables.GetValueOrDefault);
        var secrets = RunnerHostSettings.DefaultSecrets(store, RunnerHostSettings.VaultConnections(settings.VaultsDirectory, copies));

        using (var value = await secrets.ResolveAsync(SecretRef.Parse("vault:corp/db/orders#password")))
            Assert.Equal("from-the-copy", value.RevealString());

        Directory.CreateDirectory(settings.VaultsDirectory);
        File.WriteAllText(Path.Combine(settings.VaultsDirectory, "corp.yaml"), Connection(fileVault.Address, "DBDATAKIT_TEST_FILE_TOKEN"));
        secrets = RunnerHostSettings.DefaultSecrets(store, RunnerHostSettings.VaultConnections(settings.VaultsDirectory, copies));
        using (var value = await secrets.ResolveAsync(SecretRef.Parse("vault:corp/db/orders#password")))
            Assert.Equal("from-the-file", value.RevealString());
    }
}
