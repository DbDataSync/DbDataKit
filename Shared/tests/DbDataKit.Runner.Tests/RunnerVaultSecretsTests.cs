using DbDataKit.Secrets;
using DbDataKit.Secrets.Vault;
using DbDataKit.State;
using DbDataKit.Testing.State;
using DbDataKit.Testing.Vault;
using DbDataKit.Trust;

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

    private static string Connection(string address) => $"""
        schema: connection/2
        kind: openbao
        name: corp
        endpoint: {address}
        vault:
          zone: main
        sign_in:
          method: client_certificate
        """;

    [Theory]
    [MemberData(nameof(TestEngines.All), MemberType = typeof(TestEngines))]
    public async Task A_slot_s_login_in_a_vault_is_read_through_a_copy_the_console_sent_and_a_file_of_the_runner_wins(string engine)
    {
        // the runner's suite certificate, and two vault nodes of the zone main, each a fake serving a suite certificate of the kind vault
        using var suite = new LocalSuiteIssuer();
        using var credential = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, "main", "runner-1"));
        using var runner = credential.WithKey();
        using var copyNode = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Vault, "main", "node-1"), "127.0.0.1");
        using var fileNode = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Vault, "main", "node-2"), "127.0.0.1");
        await using var copyVault = await FakeVault.StartAsync(https: true, copyNode.WithKey());
        copyVault.TrustCertificate(runner).Put("secret", "db/orders", new Dictionary<string, string> { ["password"] = "from-the-copy" });
        await using var fileVault = await FakeVault.StartAsync(https: true, fileNode.WithKey());
        fileVault.TrustCertificate(runner).Put("secret", "db/orders", new Dictionary<string, string> { ["password"] = "from-the-file" });
        var peer = new VaultProviderOptions { Peer = VaultPeerTrust.Of(credential, new SuitePeers(suite.Authority.Root, () => [suite.Authority.Issuing])) };

        var copies = new ConnectionCopies(_engines.Create(engine).Open([RunnerModule.Module], StateScope.Standalone));
        copies.Put("corp", "openbao", Connection(copyVault.Address), "ada");
        var settings = new RunnerHostSettings(_dir) { Channels = ["prod"] };
        var secrets = RunnerHostSettings.DefaultSecrets(null, RunnerHostSettings.VaultConnections(settings.VaultsDirectory, copies), peer);

        using (var value = await secrets.ResolveAsync(SecretRef.Parse("vault:corp/db/orders#password")))
            Assert.Equal("from-the-copy", value.RevealString());

        Directory.CreateDirectory(settings.VaultsDirectory);
        File.WriteAllText(Path.Combine(settings.VaultsDirectory, "corp.yaml"), Connection(fileVault.Address));
        secrets = RunnerHostSettings.DefaultSecrets(null, RunnerHostSettings.VaultConnections(settings.VaultsDirectory, copies), peer);
        using (var value = await secrets.ResolveAsync(SecretRef.Parse("vault:corp/db/orders#password")))
            Assert.Equal("from-the-file", value.RevealString());
    }
}
