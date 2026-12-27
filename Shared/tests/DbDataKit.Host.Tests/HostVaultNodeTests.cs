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
    public void The_settings_name_only_the_node_s_image_and_the_policy_names_the_rest()
    {
        Assert.Equal(Image, Read($"vault:\n  image: {Image}").VaultImage);
        Assert.Null(Read("").VaultImage);
    }

    [Fact]
    public void A_machine_that_only_holds_a_vault_node_names_no_service()
    {
        var settings = HostSettingsFile.Read(StrictYamlReader.Read($"schema: host/1\nvault:\n  image: {Image}\n", "host.yaml", []), "host.yaml");
        Assert.Empty(settings.Services);
        Assert.Equal(Image, settings.VaultImage);
        var refused = Assert.Throws<HostSettingsException>(() => HostSettingsFile.Read(StrictYamlReader.Read("schema: host/1\n", "host.yaml", []), "host.yaml"));
        Assert.Contains("names `vault:` and no service", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("vault: { image: quay.io/openbao/openbao:2.7.4 }", "not pinned")]
    [InlineData("vault: { }", "`vault.image` is missing")]
    // the zone, the node and its peers are the trust policy's: the earlier keys are refused, naming the file and the key
    [InlineData("vault: { image: IMAGE, zone: work }", "`vault.zone` (line")]
    [InlineData("vault: { image: IMAGE, peers: [a.example.com] }", "`vault.peers` (line")]
    [InlineData("vault: { image: IMAGE, seal_key: x }", "seal_key")]
    public void A_vault_section_that_breaks_a_rule_is_refused_naming_it(string vault, string words)
    {
        var refusal = Assert.Throws<HostSettingsException>(() => Read(vault.Replace("IMAGE", Image, StringComparison.Ordinal)));
        Assert.Contains(words, refusal.Message, StringComparison.Ordinal);
        Assert.StartsWith("host.yaml", refusal.Message, StringComparison.Ordinal);
    }

    private static DbDataKit.Trust.TrustPolicy Policy(string zones) => DbDataKit.Trust.TrustPolicy.Read($"""
        schema: trust-policy/1
        {zones}
        """, "trust-policy.yaml");

    [Fact]
    public void The_policy_places_a_node_on_each_machine_its_zone_names_with_the_others_as_peers()
    {
        var policy = Policy("""
            zones:
              - name: work
                groups: [runner/eu]
                vault:
                  nodes:
                    - machine: runner-1.example.com
                    - machine: runner-2.example.com
                    - machine: runner-3.example.com
                    - machine: report-1.example.com
                      voter: false
              - name: dmz
                groups: [gateway/dmz]
                vault:
                  nodes:
                    - machine: gw-1.example.com
              - name: cloud
                groups: [gateway/azure]
                vault:
                  provider: azure-key-vault
            """);

        var (node, why) = HostVaultPlace.Of(policy, "Runner-2.example.com", consoleMachine: false, Image);
        Assert.Null(why);
        Assert.Equal(("work", "runner-2.example.com", "https://runner-2.example.com:8200", true), (node!.Zone, node.Node, node.ApiAddress, node.Voter));
        Assert.Equal(["runner-1.example.com", "runner-3.example.com", "report-1.example.com"], node.Peers);
        Assert.Equal(Image, node.Image);
        Assert.False(HostVaultPlace.Of(policy, "report-1.example.com", false, Image).Node!.Voter);
        Assert.Equal(("dmz", 0), (HostVaultPlace.Of(policy, "gw-1.example.com", false, Image).Node!.Zone, HostVaultPlace.Of(policy, "gw-1.example.com", false, Image).Node!.Peers.Count));

        // a machine no zone names, the console's machine among them when every zone names its nodes, runs none
        var (none, reason) = HostVaultPlace.Of(policy, "runner-9.example.com", consoleMachine: true, Image);
        Assert.Null(none);
        Assert.Contains("places no zone's OpenBao node on this machine (runner-9.example.com)", reason, StringComparison.Ordinal);
    }

    [Fact]
    public void A_zone_that_names_no_node_and_a_policy_that_names_no_zone_have_their_node_on_the_console_s_machine()
    {
        var (main, _) = HostVaultPlace.Of(DbDataKit.Trust.TrustPolicy.Empty, "console-1.example.com", consoleMachine: true, Image);
        Assert.Equal(("main", "console-1.example.com", 0), (main!.Zone, main.Node, main.Peers.Count));
        Assert.Null(HostVaultPlace.Of(DbDataKit.Trust.TrustPolicy.Empty, "runner-1.example.com", consoleMachine: false, Image).Node);

        var policy = Policy("""
            zones:
              - name: work
                groups: [runner/eu]
              - name: dmz
                groups: [gateway/dmz]
                vault:
                  nodes:
                    - machine: gw-1.example.com
            """);
        Assert.Equal("work", HostVaultPlace.Of(policy, "console-1.example.com", consoleMachine: true, Image).Node!.Zone);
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

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_write_into_the_node_that_does_not_end_fails_after_its_wait_and_the_next_look_gives_the_files_again()
    {
        var platform = new FakeContainers { WritesHang = true };
        var secrets = new FixedSecrets(new VaultNodeSecrets(Enumerable.Repeat((byte)7, 32).ToArray(), "CERT", "KEY", "AUTHORITY"));
        var node = new HostVaultNode(Settings(), platform, secrets, () => (Node, null)) { WriteWait = TimeSpan.FromMilliseconds(100) };

        Assert.Null(await node.EnsureAsync(CancellationToken.None));
        Assert.Empty(platform.Inputs);

        platform.WritesHang = false;
        Assert.NotNull(await node.EnsureAsync(CancellationToken.None));
        Assert.Equal(6, platform.Inputs.Count);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_host_gives_the_node_its_files_through_standard_input_the_ready_mark_last_and_never_again_once_it_has_them()
    {
        var settings = Settings();
        var platform = new FakeContainers();
        var secrets = new FixedSecrets(new VaultNodeSecrets(Enumerable.Repeat((byte)7, 32).ToArray(), "CERT", "KEY", "AUTHORITY"));
        var node = new HostVaultNode(settings, platform, secrets, () => (Node, null));

        var id = await node.EnsureAsync(CancellationToken.None);

        Assert.NotNull(id);
        Assert.Single(platform.Created);
        Assert.Equal(["node.hcl", "seal.key", "node.pem", "node.key", "authority.pem", "ready"], platform.Inputs.Select(i => i.Command[^1].Split('/')[^1]));
        Assert.All(platform.Inputs, i => Assert.Equal(["sh", "-c"], i.Command.Take(2)));
        // each write reads exactly its file's length, so it ends whether or not the platform passes on the end of the input
        Assert.All(platform.Inputs, i => Assert.Contains($"head -c {Encoding.UTF8.GetByteCount(i.Input)} > ", i.Command[^1], StringComparison.Ordinal));
        // the seal key is its hex text with no line end (OpenBao refuses one), and no value is on a command line
        Assert.Equal(string.Concat(Enumerable.Repeat("07", 32)), platform.Inputs[1].Input);
        Assert.DoesNotContain(platform.Inputs, i => string.Join(' ', i.Command).Contains("KEY", StringComparison.Ordinal));
        Assert.Equal("KEY", platform.Inputs[3].Input);

        // the node has its files: the next look starts nothing and writes nothing
        platform.Ready = true;
        Assert.Equal(id, await node.EnsureAsync(CancellationToken.None));
        Assert.Single(platform.Created);
        Assert.Equal(6, platform.Inputs.Count);
        Assert.Empty(platform.Signals);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_renewed_certificate_is_written_into_the_running_node_which_is_told_to_read_it_with_no_restart()
    {
        var platform = new FakeContainers();
        var certificate = "CERT";
        var node = new HostVaultNode(Settings(), platform, new Renewing(() => certificate), () => (Node, null));
        var id = await node.EnsureAsync(CancellationToken.None);
        platform.Ready = true;

        certificate = "CERT-2";
        Assert.Equal(id, await node.EnsureAsync(CancellationToken.None));

        Assert.Single(platform.Created);
        Assert.Equal(["node.pem", "node.key", "authority.pem"], platform.Inputs.Skip(6).Select(i => i.Command[^1].Split('/')[^1]));
        Assert.Equal("CERT-2", platform.Inputs[6].Input);
        Assert.Single(platform.Signals);
        Assert.Equal(id, await node.EnsureAsync(CancellationToken.None));
        Assert.Equal(9, platform.Inputs.Count);
    }

    private sealed class Renewing(Func<string> certificate) : IVaultNodeSecrets
    {
        public Task<(VaultNodeSecrets? Secrets, string? Missing)> ForAsync(HostVaultNodeSettings node, CancellationToken cancel) =>
            Task.FromResult<(VaultNodeSecrets?, string?)>((new VaultNodeSecrets(new byte[32], certificate(), "KEY", "AUTHORITY"), null));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_host_without_the_zone_s_seal_key_or_a_certificate_does_not_start_the_node_and_says_which()
    {
        var settings = Settings();
        var platform = new FakeContainers();
        var master = new HostMasterKey(Path.Combine(root, "host-keys"));
        master.Ensure();
        var kept = new HostVaultSecrets(Path.Combine(root, "host-keys"), master);

        Assert.Null(await new HostVaultNode(settings, platform, kept, () => (Node, null)).EnsureAsync(CancellationToken.None));
        Assert.Contains("no seal key of the zone 'work'", (await kept.ForAsync(Node, CancellationToken.None)).Missing);
        Assert.Empty(platform.Created);

        kept.StoreSealKey("work", Enumerable.Repeat((byte)9, 32).ToArray());
        Assert.Contains("no certificate of the kind vault", (await kept.ForAsync(Node, CancellationToken.None)).Missing);
        kept.StoreSealKey("dmz", Enumerable.Repeat((byte)9, 32).ToArray());
        Assert.Contains("the zone 'dmz''s", (await kept.ForAsync(Node, CancellationToken.None)).Missing);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_rotation_of_the_master_key_wraps_the_node_s_keys_again_so_the_node_starts_and_the_recovery_key_opens_once_the_old_key_is_deleted()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var settings = Settings();
        var folder = settings.KeyFolder;
        var master = new HostMasterKey(folder);
        master.Ensure();
        var kept = new HostVaultSecrets(folder, master);
        var seal = Enumerable.Repeat((byte)7, 32).ToArray();
        var recovery = Enumerable.Range(0, 32).Select(i => (byte)(i * 3)).ToArray();
        kept.StoreSealKey("work", seal);
        kept.StoreCertificate("CERT", "KEY", "AUTHORITY");
        kept.StoreRecovery("work", recovery, configured: true, reported: true);

        var result = await new HostKeyRotation(master, [], (_, _) => Task.FromResult(true), (_, done, _) => { done(); return Task.FromResult<string?>(null); })
        {
            Others = HostKeyRotation.HostRings(settings, master, signer: null),
        }.RunAsync(CancellationToken.None);

        Assert.NotNull(result.Finished);
        Assert.Contains(result.Steps, s => s.Service == HostVaultSecrets.KeyPurpose && s.Rewrapped);
        Assert.Single(Directory.GetFiles(folder, "*.key"));
        // the host after the rotation, with only the new master key: the node starts with its seal key and its key, and the recovery key opens
        var after = new HostVaultSecrets(folder, new HostMasterKey(folder));
        var platform = new FakeContainers();
        Assert.NotNull(await new HostVaultNode(settings, platform, after, () => (Node, null)).EnsureAsync(CancellationToken.None));
        Assert.Equal(string.Concat(Enumerable.Repeat("07", 32)), platform.Inputs[1].Input);
        Assert.Equal("KEY", platform.Inputs[3].Input);
        Assert.Equal(recovery, after.RecoveryKey("work"));
        Assert.Equal((true, true), after.Recovery("work"));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_seal_key_and_the_node_s_key_are_kept_wrapped_under_the_master_key_and_read_back()
    {
        var folder = Path.Combine(root, "host-keys");
        var master = new HostMasterKey(folder);
        master.Ensure();
        var kept = new HostVaultSecrets(folder, master);
        var seal = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();
        kept.StoreSealKey("work", seal);
        kept.StoreCertificate("-----BEGIN CERTIFICATE-----", "-----BEGIN PRIVATE KEY----- node", "-----BEGIN CERTIFICATE----- authority");

        var (read, missing) = await new HostVaultSecrets(folder, new HostMasterKey(folder)).ForAsync(Node, CancellationToken.None);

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

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_node_the_policy_no_longer_places_on_the_machine_has_its_container_removed_and_its_volume_kept()
    {
        var platform = new FakeContainers();
        HostVaultNodeSettings? placed = Node;
        var node = new HostVaultNode(Settings(), platform, new FixedSecrets(new VaultNodeSecrets(new byte[32], "CERT", "KEY", "AUTHORITY")), () => (placed, placed is null ? "the trust policy places no zone's OpenBao node on this machine (runner-1.example.com)." : null));
        Assert.NotNull(await node.EnsureAsync(CancellationToken.None));
        Assert.Single(await platform.ListAsync("dbdatakit", CancellationToken.None));

        placed = null;
        Assert.Null(await node.EnsureAsync(CancellationToken.None));
        Assert.Empty(await platform.ListAsync("dbdatakit", CancellationToken.None));
        Assert.Null(node.Spec());
    }

    private HostSettings Settings() =>
        new("fake", root, [new HostedService(SuiteServices.Runner, "runner@sha256:0a0e20d12b84b081fb737fddb92d8d205edce9ac2dc62796d2aab30f03804498", [])])
        {
            VaultImage = Image,
        };

    private static readonly HostVaultNodeSettings Node = new(Image, "work", "runner-1", "runner-1.example.com", ["runner-2.example.com"]);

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

        public List<IReadOnlyList<string>> Signals { get; } = [];

        // the files written into the node's in-memory folder, by name
        private readonly Dictionary<string, string> files = [];

        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, CancellationToken cancel)
        {
            if (command.SequenceEqual(["test", "-f", VaultNodeContainerSpec.ReadyFile])) return Task.FromResult((Ready ? 0 : 1, "", ""));
            if (command is ["cat", var path]) return Task.FromResult(files.TryGetValue(path.Split('/')[^1], out var text) ? (0, text, "") : (1, "", "no such file"));
            if (command is ["kill", "-HUP", "1"])
            {
                Signals.Add(command);
                return Task.FromResult((0, "", ""));
            }
            return Task.FromResult((127, "", "no such command"));
        }

        // a write whose exec never ends, as the platform sometimes left one, until its token is cancelled
        public bool WritesHang { get; set; }

        public async Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, ReadOnlyMemory<byte> input, CancellationToken cancel)
        {
            if (WritesHang) await Task.Delay(Timeout.Infinite, cancel);
            var text = Encoding.UTF8.GetString(input.Span);
            Inputs.Add((command, text));
            files[command[^1].Split('/')[^1]] = text;
            return (0, "", "");
        }
    }
}
