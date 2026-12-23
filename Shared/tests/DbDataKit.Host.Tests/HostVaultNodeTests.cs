using System.Text;
using DbDataKit.Config.Yaml;
using DbDataKit.Hosting.Startup;

namespace DbDataKit.Host.Tests;

/// <summary>
/// The vault node a host runs: its section of the settings file, OpenBao's configuration of it, its container's options, the files the host gives it
/// through standard input before its server starts, and the seal key and certificate the host keeps under its master key.
/// </summary>
public sealed class HostVaultNodeTests : IDisposable
{
    private const string Image = "quay.io/openbao/openbao@sha256:6e7c059d654591ae0bc342e9d86d7f8e8c63ecc3353d1b7ea9087da302969908";
    private readonly string root = Directory.CreateTempSubdirectory("host-vault-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private static HostSettings Read(string vault) =>
        HostSettingsFile.Read(StrictYamlReader.Read($"""
            schema: host/1
            services:
              runner:
                image: ghcr.io/example/dbdatakit-runner@sha256:0a0e20d12b84b081fb737fddb92d8d205edce9ac2dc62796d2aab30f03804498
            {vault}
            """, "host.yaml", []), "host.yaml");

    [Fact]
    public void The_settings_name_the_node_s_zone_name_address_and_peers_and_a_node_votes_unless_they_say()
    {
        var settings = Read($"""
            vault:
              image: {Image}
              zone: work
              node: runner-1
              address: runner-1.example.com
              peers: [runner-2.example.com, runner-3.example.com]
            """);
        var node = settings.Vault!;
        Assert.Equal(("work", "runner-1", "https://runner-1.example.com:8200"), (node.Zone, node.Node, node.ApiAddress));
        Assert.Equal(["runner-2.example.com", "runner-3.example.com"], node.Peers);
        Assert.True(node.Voter);
        Assert.Null(Read("").Vault);
        Assert.False(Read($"vault: {{ image: {Image}, zone: dmz, node: gw-1, address: 10.0.0.5, voter: false }}").Vault!.Voter);
    }

    [Theory]
    [InlineData("vault: { image: quay.io/openbao/openbao:2.7.4, zone: work, node: a, address: a.example.com }", "not pinned")]
    [InlineData("vault: { image: IMAGE, node: a, address: a.example.com }", "`vault.zone` is missing")]
    [InlineData("vault: { image: IMAGE, zone: 'w k', node: a, address: a.example.com }", "`vault.zone` is 'w k'")]
    [InlineData("vault: { image: IMAGE, zone: work, node: a, address: a.example.com, peers: [a.example.com] }", "this node's own address")]
    [InlineData("vault: { image: IMAGE, zone: work, node: a, address: a.example.com, voter: maybe }", "write true or false")]
    [InlineData("vault: { image: IMAGE, zone: work, node: a, address: a.example.com, seal_key: x }", "seal_key")]
    public void A_vault_section_that_breaks_a_rule_is_refused_naming_it(string vault, string words)
    {
        var refusal = Assert.Throws<HostSettingsException>(() => Read(vault.Replace("IMAGE", Image, StringComparison.Ordinal)));
        Assert.Contains(words, refusal.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void OpenBao_s_configuration_joins_each_peer_over_the_zone_s_authority_and_unseals_from_the_key_in_memory()
    {
        var voter = OpenBaoNodeConfig.Render(new HostVaultNodeSettings(Image, "work", "runner-1", "runner-1.example.com", ["runner-2.example.com", "runner-3.example.com"]));
        Assert.Contains("api_addr = \"https://runner-1.example.com:8200\"", voter);
        Assert.Contains("node_id = \"runner-1\"", voter);
        Assert.Contains("retry_join_as_non_voter = false", voter);
        Assert.Contains("leader_api_addr = \"https://runner-2.example.com:8200\"", voter);
        Assert.Contains("leader_api_addr = \"https://runner-3.example.com:8200\"", voter);
        Assert.Contains("leader_ca_cert_file = \"/run/dbdatakit-vault/authority.pem\"", voter);
        Assert.Contains("seal \"static\"", voter);
        Assert.Contains("current_key = \"file:///run/dbdatakit-vault/seal.key\"", voter);
        Assert.Contains("tls_cert_file = \"/run/dbdatakit-vault/node.pem\"", voter);
        Assert.Contains("ui = false", voter);
        // the Raft files are in the node's volume; nothing else is written to a disk
        Assert.Contains("path = \"/openbao/file/raft\"", voter);

        var copy = OpenBaoNodeConfig.Render(new HostVaultNodeSettings(Image, "dmz", "gw-1", "10.0.0.5", ["10.0.0.6"]) { Voter = false });
        Assert.Contains("retry_join_as_non_voter = true", copy);
    }

    [Fact]
    public void The_node_s_container_has_the_host_s_fixed_options_its_two_ports_and_its_files_in_memory()
    {
        var spec = new VaultNodeContainerSpec("dbdatakit-vault", Image, "dbdatakit-vault", "dbdatakit", new HostVaultNodeSettings(Image, "work", "a", "a.example.com", []));
        var body = DockerServiceContainers.VaultBody(spec);
        var host = body["HostConfig"]!;

        Assert.Equal("openbao", (string?)body["User"]);
        Assert.True((bool?)host["ReadonlyRootfs"]);
        Assert.Equal(["ALL"], host["CapDrop"]!.AsArray().Select(c => (string?)c));
        Assert.Equal(["no-new-privileges"], host["SecurityOpt"]!.AsArray().Select(c => (string?)c));
        Assert.Equal(["dbdatakit-vault:/openbao/file:rw"], host["Binds"]!.AsArray().Select(c => (string?)c));
        Assert.StartsWith("rw,nosuid,nodev,noexec", (string?)host["Tmpfs"]!["/run/dbdatakit-vault"]);
        Assert.Equal(["8200/tcp", "8201/tcp"], host["PortBindings"]!.AsObject().Select(p => p.Key));
        Assert.Empty(body["Env"]!.AsArray());
        Assert.Equal(spec.Fingerprint, (string?)body["Labels"]![ServiceContainerSpec.FingerprintLabel]);
        // another peer is another container
        Assert.NotEqual(spec.Fingerprint, (spec with { Node = spec.Node with { Peers = ["b.example.com"] } }).Fingerprint);
    }

    [Fact]
    public async Task The_host_gives_the_node_its_files_through_standard_input_the_ready_mark_last_and_never_again_once_it_has_them()
    {
        var settings = Settings();
        var platform = new FakeContainers();
        var secrets = new FixedSecrets(new VaultNodeSecrets(Enumerable.Repeat((byte)7, 32).ToArray(), "CERT", "KEY", "AUTHORITY"));
        var node = new HostVaultNode(settings, platform, secrets);

        var id = await node.EnsureAsync(CancellationToken.None);

        Assert.NotNull(id);
        Assert.Single(platform.Created);
        Assert.Equal(["node.hcl", "seal.key", "node.pem", "node.key", "authority.pem", "ready"], platform.Inputs.Select(i => i.Command[^1].Split('/')[^1]));
        Assert.All(platform.Inputs, i => Assert.Equal(["sh", "-c"], i.Command.Take(2)));
        // the seal key is its hex text with no line end (OpenBao refuses one), and no value is on a command line
        Assert.Equal(string.Concat(Enumerable.Repeat("07", 32)), platform.Inputs[1].Input);
        Assert.DoesNotContain(platform.Inputs, i => string.Join(' ', i.Command).Contains("KEY", StringComparison.Ordinal));
        Assert.Equal("KEY", platform.Inputs[3].Input);

        // the node has its files: the next look starts nothing and writes nothing
        platform.Ready = true;
        Assert.Equal(id, await node.EnsureAsync(CancellationToken.None));
        Assert.Single(platform.Created);
        Assert.Equal(6, platform.Inputs.Count);
    }

    [Fact]
    public async Task A_host_without_the_zone_s_seal_key_or_a_certificate_does_not_start_the_node_and_says_which()
    {
        var settings = Settings();
        var platform = new FakeContainers();
        var master = new HostMasterKey(Path.Combine(root, "host-keys"));
        master.Ensure();
        var kept = new HostVaultSecrets(Path.Combine(root, "host-keys"), master);

        Assert.Null(await new HostVaultNode(settings, platform, kept).EnsureAsync(CancellationToken.None));
        Assert.Contains("no seal key of the zone 'work'", (await kept.ForAsync(settings.Vault!, CancellationToken.None)).Missing);
        Assert.Empty(platform.Created);

        kept.StoreSealKey("work", Enumerable.Repeat((byte)9, 32).ToArray());
        Assert.Contains("no certificate of the kind vault", (await kept.ForAsync(settings.Vault!, CancellationToken.None)).Missing);
        kept.StoreSealKey("dmz", Enumerable.Repeat((byte)9, 32).ToArray());
        Assert.Contains("the zone 'dmz''s", (await kept.ForAsync(settings.Vault!, CancellationToken.None)).Missing);
    }

    [Fact]
    public async Task The_seal_key_and_the_node_s_key_are_kept_wrapped_under_the_master_key_and_read_back()
    {
        var folder = Path.Combine(root, "host-keys");
        var master = new HostMasterKey(folder);
        master.Ensure();
        var kept = new HostVaultSecrets(folder, master);
        var seal = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        kept.StoreSealKey("work", seal);
        kept.StoreCertificate("-----BEGIN CERTIFICATE-----", "-----BEGIN PRIVATE KEY----- node", "-----BEGIN CERTIFICATE----- authority");

        var (read, missing) = await new HostVaultSecrets(folder, new HostMasterKey(folder)).ForAsync(Settings().Vault!, CancellationToken.None);

        Assert.Null(missing);
        Assert.Equal(seal, read!.SealKey);
        Assert.Equal("-----BEGIN PRIVATE KEY----- node", read.KeyPem);
        Assert.Equal("-----BEGIN CERTIFICATE----- authority", read.AuthorityPem);
        foreach (var file in Directory.GetFiles(folder, "vault-*.json"))
        {
            var text = File.ReadAllText(file);
            Assert.DoesNotContain("PRIVATE KEY", text, StringComparison.Ordinal);
            Assert.DoesNotContain(Convert.ToHexStringLower(seal), text, StringComparison.Ordinal);
            if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));
        }
    }

    private HostSettings Settings() =>
        new("fake", root, [new HostedService(SuiteServices.Runner, "runner@sha256:0a0e20d12b84b081fb737fddb92d8d205edce9ac2dc62796d2aab30f03804498", [])])
        {
            Vault = new HostVaultNodeSettings(Image, "work", "runner-1", "runner-1.example.com", ["runner-2.example.com"]),
        };

    private sealed class FixedSecrets(VaultNodeSecrets secrets) : IVaultNodeSecrets
    {
        // a copy each time: the host clears the seal key once it gave it
        public Task<(VaultNodeSecrets? Secrets, string? Missing)> ForAsync(HostVaultNodeSettings node, CancellationToken cancel) =>
            Task.FromResult<(VaultNodeSecrets?, string?)>((secrets with { SealKey = [.. secrets.SealKey] }, null));
    }

    private sealed class FakeContainers : IServiceContainers
    {
        private readonly Dictionary<string, ServiceContainer> containers = [];

        public List<VaultNodeContainerSpec> Created { get; } = [];
        public List<(IReadOnlyList<string> Command, string Input)> Inputs { get; } = [];
        public bool Ready { get; set; }

        public string Name => "fake";

        public Task<ServiceImage?> ImageAsync(string image, CancellationToken cancel) => Task.FromResult<ServiceImage?>(new ServiceImage(image, "openbao"));

        public Task PullAsync(string image, CancellationToken cancel) => Task.CompletedTask;

        public Task<IReadOnlyList<ServiceContainer>> ListAsync(string host, CancellationToken cancel) => Task.FromResult<IReadOnlyList<ServiceContainer>>([.. containers.Values]);

        public Task<ServiceContainer?> FindAsync(string name, CancellationToken cancel) => Task.FromResult(containers.Values.FirstOrDefault(c => c.Name == name));

        public Task<string> CreateAsync(ServiceContainerSpec spec, CancellationToken cancel) => throw new NotSupportedException();

        public Task<string> CreateAsync(StateContainerSpec spec, CancellationToken cancel) => throw new NotSupportedException();

        public Task<string> CreateAsync(VaultNodeContainerSpec spec, CancellationToken cancel)
        {
            Created.Add(spec);
            var id = "vault-" + Created.Count;
            containers[id] = new ServiceContainer(id, spec.Name, spec.Labels, ServiceContainerState.Created, null, 0);
            return Task.FromResult(id);
        }

        public Task StartAsync(string id, CancellationToken cancel)
        {
            containers[id] = containers[id] with { State = ServiceContainerState.Running };
            return Task.CompletedTask;
        }

        public Task StopAsync(string id, int seconds, CancellationToken cancel) => Task.CompletedTask;

        public Task RemoveAsync(string id, CancellationToken cancel)
        {
            containers.Remove(id);
            return Task.CompletedTask;
        }

        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, CancellationToken cancel) =>
            Task.FromResult(command.SequenceEqual(["test", "-f", VaultNodeContainerSpec.ReadyFile]) ? (Ready ? 0 : 1, "", "") : (127, "", "no such command"));

        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, ReadOnlyMemory<byte> input, CancellationToken cancel)
        {
            Inputs.Add((command, Encoding.UTF8.GetString(input.Span)));
            return Task.FromResult((0, "", ""));
        }
    }
}
