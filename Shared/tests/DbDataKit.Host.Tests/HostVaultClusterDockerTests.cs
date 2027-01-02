using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using DbDataKit.Hosting.Startup;
using DbDataKit.Monitoring;
using DbDataKit.Sandbox;

namespace DbDataKit.Host.Tests;

/// <summary>
/// OpenBao clusters from the release's image, each node started by its own host (<see cref="HostVaultNode"/>) and set up by the host of the zone's
/// first node (<see cref="HostVaultSetUp"/>), on one Docker engine: each node is in a network of the test with its machine's name as its alias, in
/// place of the machine's published ports, so several nodes run on one engine. A three-node cluster keeps accepting writes with one node stopped,
/// and the stopped node unseals with no person when its host starts it again, and the snapshot the host's watch kept restores into a new cluster
/// unsealed with the zone's seal key; two zones' clusters hold none of each other's secrets and refuse each
/// other's nodes; the host's watch, signed in as its node, reads the cluster's health and keeps a snapshot. What a node's sign-in may not do
/// (mounting an engine, writing and reading secrets, reading the Raft configuration, restoring a snapshot) runs with a root token made from the
/// recovery key (<see cref="VaultRootToken"/>), as a person would. Skips where no Docker engine answers, and fails there with
/// <c>DBDATAKIT_TEST_REQUIRE_DOCKER=true</c>.
/// </summary>
public sealed class HostVaultClusterDockerTests(ServiceHostDockerTests.Engine engine) : IClassFixture<ServiceHostDockerTests.Engine>, IAsyncLifetime
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private readonly string root = Directory.CreateTempSubdirectory("host-vault-cluster-").FullName;
    private readonly string run = Guid.NewGuid().ToString("N")[..8];
    private readonly List<string> prefixes = [];
    private string Network => $"dbdatakit-test-{run}";

    public async ValueTask InitializeAsync()
    {
        if (engine.Docker is { } docker) await docker.EnsureNetworkAsync(Network, new Dictionary<string, string> { [ServiceContainerSpec.HostLabel] = Network }, Cancel);
    }

    public async ValueTask DisposeAsync()
    {
        if (engine.Docker is { } docker)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            foreach (var prefix in prefixes)
            {
                foreach (var id in await docker.ListAsync($"{ServiceContainerSpec.HostLabel}={prefix}", timeout.Token)) await docker.RemoveAsync(id, timeout.Token);
                await docker.RemoveVolumeAsync($"{prefix}-{VaultNodeContainerSpec.Service}", timeout.Token);
            }
            await docker.RemoveNetworkAsync(Network, timeout.Token);
        }
        Directory.Delete(root, recursive: true);
    }

    // a hang in a cluster test fails that test by name, and the test's token stops every call it makes, well inside the CI job's own limit
    private const int TestTimeout = 6 * 60 * 1000;

    [Fact(Timeout = TestTimeout)]
    public async Task A_three_node_cluster_keeps_accepting_writes_with_its_leader_stopped_the_stopped_node_unseals_with_no_person_and_its_snapshot_restores()
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        engine.Need();
        var authority = Authority();
        using var authorityCertificate = authority;
        var seal = RandomNumberGenerator.GetBytes(32);
        string[] machines = ["n1.test", "n2.test", "n3.test"];
        var hosts = machines.Select((m, i) => Host("work", m, [.. machines.Where(o => o != m)], first: i == 0, seal, authority)).ToList();
        var ids = new List<string>();
        foreach (var host in hosts)
        {
            ids.Add((await host.Node.EnsureAsync(Cancel))!);
            await ResolveAsync(host);
        }
        await WaitAsync(async () => await HealthAsync(hosts[0], authority) == HttpStatusCode.NotImplemented, "the first node to listen, not initialised");

        Assert.True(await hosts[0].SetUp.EnsureAsync(hosts[0].Placed, Cancel), hosts[0].Said.Text);
        // the root token is kept in the cluster's data, so the snapshot below carries it into the restored cluster too
        var token = await RootAsync(hosts[0], authority);
        using (var http = await ClientAsync(hosts[0], authority, token))
        {
            await WaitAsync(async () => await VotersAsync(http) == 3, "three voters in the cluster");
            (await http.PostAsJsonAsync("v1/secret/data/db/orders", new { data = new { password = "one" } }, Cancel)).EnsureSuccessStatusCode();
        }

        // the host's watch reads the autopilot's state as the node and keeps the day's snapshot
        var links = new LinkBook();
        var folder = Path.Combine(root, "snapshots");
        await Watch(hosts[0], authority, folder, links).LookNowAsync(hosts[0].Placed, Cancel);
        await WaitAsync(async () =>
        {
            await Watch(hosts[0], authority, folder, links).LookNowAsync(hosts[0].Placed, Cancel, snapshot: false);
            return links.All().Single(l => l.Link == LinkNames.Raft) is { FailingSince: null, LastSuccess: not null };
        }, "the autopilot to call the cluster healthy");
        var snapshot = Assert.Single(new HostVaultSnapshots(folder).Of("work"));
        Assert.True(new FileInfo(snapshot).Length > 0);
        Assert.Equal(new HostVaultSnapshots(folder).Deadline("work"), links.All().Single(l => l.Link == LinkNames.Snapshot).Deadline);

        // the leader stops: the other two choose a new one and a write through either goes in
        var leader = await LeaderAsync(hosts, authority, token);
        await engine.Docker!.StopAsync(ids[leader], 10, Cancel);
        var other = hosts[(leader + 1) % 3];
        await WaitAsync(async () =>
        {
            using var http = await ClientAsync(other, authority, token);
            try
            {
                using var write = await http.PostAsJsonAsync("v1/secret/data/db/orders", new { data = new { password = "two" } }, Cancel);
                return write.IsSuccessStatusCode;
            }
            catch (HttpRequestException)
            {
                // retry: the node is choosing a new leader
                return false;
            }
        }, "a write with the leader stopped");

        // its host starts it again and gives it its files; the node unseals from the seal key and joins as a standby
        await engine.Docker!.StartAsync(ids[leader], Cancel);
        Assert.Equal(ids[leader], await hosts[leader].Node.EnsureAsync(Cancel));
        await ResolveAsync(hosts[leader]);
        await WaitAsync(async () => await HealthAsync(hosts[leader], authority) is HttpStatusCode.OK or HttpStatusCode.TooManyRequests, "the restarted node to unseal");
        // a standby answers reads from its own copy of the log, so the write made while it was stopped reaches it once it has caught up
        using (var http = await ClientAsync(hosts[leader], authority, token))
            await WaitAsync(async () =>
            {
                using var read = await http.GetAsync("v1/secret/data/db/orders", Cancel);
                return read.IsSuccessStatusCode && (string?)JsonNode.Parse(await read.Content.ReadAsStringAsync(Cancel))!["data"]!["data"]!["password"] == "two";
            }, "the restarted node to read the write made while it was stopped");

        // the snapshot restores into a new cluster unsealed with the zone's seal key: the zone's secrets come back as they were when it was taken
        var restored = Host("work", "r1.test", [], first: true, seal, authority);
        Assert.NotNull(await restored.Node.EnsureAsync(Cancel));
        await ResolveAsync(restored);
        await WaitAsync(async () => await HealthAsync(restored, authority) == HttpStatusCode.NotImplemented, "the new node to listen, not initialised");
        Assert.True(await restored.SetUp.EnsureAsync(restored.Placed, Cancel), restored.Said.Text);
        var restoredToken = await RootAsync(restored, authority);
        using (var http = await ClientAsync(restored, authority, restoredToken))
        {
            using var body = new StreamContent(File.OpenRead(snapshot));
            using var restore = await http.PostAsync("v1/sys/storage/raft/snapshot-force", body, Cancel);
            Assert.True(restore.IsSuccessStatusCode, await restore.Content.ReadAsStringAsync(Cancel));
        }
        // the restored data holds the first cluster's root token, made before the snapshot
        await WaitAsync(async () =>
        {
            using var http = await ClientAsync(restored, authority, token);
            try
            {
                using var read = await http.GetAsync("v1/secret/data/db/orders", Cancel);
                return read.IsSuccessStatusCode && (string?)JsonNode.Parse(await read.Content.ReadAsStringAsync(Cancel))!["data"]!["data"]!["password"] == "one";
            }
            catch (HttpRequestException)
            {
                // retry: the node is taking the restored data in
                return false;
            }
        }, "the restored secret");
    }

    [Fact(Timeout = TestTimeout)]
    public async Task A_node_the_policy_no_longer_places_is_removed_from_the_cluster_at_the_reconciler_s_next_pass()
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        engine.Need();
        // the suite's certificates, as the console issues them: the reconciler writes the cluster's own roles with the issuing key the zone's part of
        // the policy names, so the nodes' and the reconciler's certificates are made with it
        using var suite = new DbDataKit.Trust.LocalSuiteIssuer();
        var authority = X509CertificateLoader.LoadCertificate(suite.Authority.Root.RawData);
        using var authorityCertificate = authority;
        string[] machines = ["n1.test", "n2.test", "n3.test"];
        var (hosts, ids, token) = await ClusterAsync(machines, suite, authority);
        var listed = machines;
        var reconciler = Reconciler(hosts, suite, authority, () => listed);

        // every node is in the policy: none leaves
        Assert.Empty((await reconciler.LookAsync(hosts[0].Placed, Cancel, now: true))!.Left!);

        // the policy leaves the zone with the first node alone; the third machine's host has removed its node already, the second's not yet. The
        // third goes first: removing the second while the third is gone would leave one of the two voters answering, no majority to commit it
        listed = ["n1.test"];
        await engine.Docker!.RemoveAsync(ids[2], Cancel);
        var placed = hosts[0].Placed with { Peers = [] };
        var applied = await reconciler.LookAsync(placed, Cancel, now: true);
        Assert.NotNull(applied);
        Assert.Equal(["n3.test", "n2.test"], applied.Left!);
        using (var http = await ClientAsync(hosts[0], authority, token))
        {
            Assert.Equal(["n1.test"], await ServersAsync(http));
            // the cluster accepts writes with the removed nodes gone, and nothing more is removed
            await engine.Docker.RemoveAsync(ids[1], Cancel);
            (await http.PostAsJsonAsync("v1/secret/data/db/orders", new { data = new { password = "two" } }, Cancel)).EnsureSuccessStatusCode();
        }
        Assert.Empty((await reconciler.LookAsync(placed, Cancel, now: true))!.Left!);

        // the machines are placed again. A removed server does not rejoin on the data it kept, so each volume is removed first
        // (docs/vaults.md, "A node that leaves the zone"); each host then makes its node again, and it joins with an empty one
        listed = machines;
        foreach (var host in hosts.Skip(1))
        {
            await engine.Docker.RemoveVolumeAsync($"{host.Prefix}-{VaultNodeContainerSpec.Service}", Cancel);
            Assert.NotNull(await host.Node.EnsureAsync(Cancel));
            await ResolveAsync(host);
        }
        using (var http = await ClientAsync(hosts[0], authority, token))
            await WaitAsync(async () => await VotersAsync(http) == 3, "the removed nodes to rejoin the cluster");
    }

    [Fact(Timeout = TestTimeout)]
    public async Task A_node_the_policy_no_longer_places_stays_while_its_removal_would_leave_no_majority_answering_and_a_placed_node_that_stopped_stays()
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        engine.Need();
        using var suite = new DbDataKit.Trust.LocalSuiteIssuer();
        var authority = X509CertificateLoader.LoadCertificate(suite.Authority.Root.RawData);
        using var authorityCertificate = authority;
        string[] machines = ["n1.test", "n2.test", "n3.test"];
        var (hosts, ids, token) = await ClusterAsync(machines, suite, authority);
        // the policy no longer places the third node, which still runs, and keeps the second as a node that does not vote (a zone has one, three or
        // five voters); the second node stopped a moment ago. Its host has not made it a non-voter yet, so removing the third would leave the first and
        // the second as the voters, one of them answering: nothing is removed, and the cluster keeps all three
        string[] listed = ["n1.test", "n2.test"];
        var reconciler = Reconciler(hosts, suite, authority, () => listed, nonVoters: ["n2.test"]);
        await engine.Docker!.StopAsync(ids[1], 10, Cancel);
        var applied = await reconciler.LookAsync(hosts[0].Placed, Cancel, now: true);
        Assert.NotNull(applied);
        Assert.Empty(applied.Left!);
        using (var http = await ClientAsync(hosts[0], authority, token))
        {
            Assert.Equal(machines, await ServersAsync(http));
            // the cluster still has its majority: the first and third nodes take a write, once they chose a leader if the second was it
            await WaitAsync(async () =>
            {
                using var write = await http.PostAsJsonAsync("v1/secret/data/db/orders", new { data = new { password = "two" } }, Cancel);
                return write.IsSuccessStatusCode;
            }, "a write with the second node stopped");
        }

        // the second node's host starts it again; once it is back, the next pass removes the third, and the second stays
        await engine.Docker.StartAsync(ids[1], Cancel);
        Assert.Equal(ids[1], await hosts[1].Node.EnsureAsync(Cancel));
        await ResolveAsync(hosts[1]);
        await WaitAsync(async () => await HealthAsync(hosts[1], authority) is HttpStatusCode.OK or HttpStatusCode.TooManyRequests, "the second node to unseal");
        // the autopilot may still call it healthy from before it stopped; it counts again once the leader's log reaches it
        using (var http = await ClientAsync(hosts[0], authority, token))
            await BackAsync(http, hosts[1], authority, token);
        applied = await reconciler.LookAsync(hosts[0].Placed, Cancel, now: true);
        Assert.True(applied is not null, hosts[0].Said.Text);
        Assert.True(applied!.Left!.SequenceEqual(["n3.test"]), hosts[0].Said.Text);
        using (var http = await ClientAsync(hosts[0], authority, token))
        {
            Assert.Equal(["n1.test", "n2.test"], await ServersAsync(http));
            (await http.PostAsJsonAsync("v1/secret/data/db/orders", new { data = new { password = "three" } }, Cancel)).EnsureSuccessStatusCode();
        }
    }

    [Fact(Timeout = TestTimeout)]
    public async Task A_node_the_policy_no_longer_places_stays_while_a_voter_that_still_answers_no_longer_receives_the_leader_s_log()
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        engine.Need();
        using var suite = new DbDataKit.Trust.LocalSuiteIssuer();
        var authority = X509CertificateLoader.LoadCertificate(suite.Authority.Root.RawData);
        using var authorityCertificate = authority;
        string[] machines = ["n1.test", "n2.test", "n3.test"];
        var (hosts, _, token) = await ClusterAsync(machines, suite, authority);
        string[] listed = ["n1.test", "n2.test"];
        var reconciler = Reconciler(hosts, suite, authority, () => listed, nonVoters: ["n2.test"]);
        Assert.Equal(0, await LeaderAsync(hosts, authority, token));

        // the second node comes back to the network at another address and without its name: the leader cannot reach it, while it answers this
        // host at the new address, unsealed, and the autopilot calls it healthy for some seconds more. Removing the third now would leave the first
        // and the second as the voters, and the leader would lose its majority
        var name = $"{hosts[1].Prefix}-{VaultNodeContainerSpec.Service}";
        var before = await ResolveAsync(hosts[1]);
        var holder = $"{Network}-holder";
        await DockerCliAsync("network", "disconnect", Network, name);
        // a container that takes the address the node had, so the node gets another and the leader's open connections to it end
        await DockerCliAsync("run", "-d", "--name", holder, "--network", Network, "--entrypoint", "sleep", HostVaultNodeDockerTests.PinnedImage(), "120");
        try { await DockerCliAsync("network", "connect", Network, name); }
        finally { await DockerCliAsync("rm", "-f", holder); }
        Assert.NotEqual(before, await ResolveAsync(hosts[1]));
        var applied = await reconciler.LookAsync(hosts[0].Placed, Cancel, now: true);
        Assert.True(applied is not null, hosts[0].Said.Text);
        Assert.Empty(applied!.Left!);
        using (var http = await ClientAsync(hosts[0], authority, token))
        {
            Assert.Equal(machines, await ServersAsync(http));
            (await http.PostAsJsonAsync("v1/secret/data/db/orders", new { data = new { password = "two" } }, Cancel)).EnsureSuccessStatusCode();
        }

        // with its name back, the leader's log reaches it again, and a pass removes the third node
        await DockerCliAsync("network", "disconnect", Network, name);
        await DockerCliAsync("network", "connect", "--alias", "n2.test", Network, name);
        await ResolveAsync(hosts[1]);
        using (var http = await ClientAsync(hosts[0], authority, token))
            await BackAsync(http, hosts[1], authority, token);
        applied = await reconciler.LookAsync(hosts[0].Placed, Cancel, now: true);
        Assert.True(applied is not null, hosts[0].Said.Text);
        Assert.True(applied!.Left!.SequenceEqual(["n3.test"]), hosts[0].Said.Text);
    }

    // waits until the node counts as answering again: it has applied what the cluster committed with a write made now, through http, and the
    // leader's autopilot calls it healthy
    private async Task BackAsync(HttpClient http, NodeHost node, X509Certificate2 authority, string token)
    {
        long? committed = null;
        await WaitAsync(async () =>
        {
            using var write = await http.PostAsJsonAsync("v1/secret/data/db/caught-up", new { data = new { at = "now" } }, Cancel);
            if (!write.IsSuccessStatusCode) return false;
            committed = (long?)(await http.GetFromJsonAsync<JsonObject>("v1/sys/leader", Cancel))!["raft_committed_index"];
            return committed is not null;
        }, "a write to commit");
        using var peer = await ClientAsync(node, authority, token);
        await WaitAsync(async () =>
        {
            try { return (long?)(await peer.GetFromJsonAsync<JsonObject>("v1/sys/leader", Cancel))!["raft_applied_index"] >= committed; }
            catch (HttpRequestException) { return false; } // retry: the node is not listening yet
        }, $"{node.Placed.Node} to apply the entry {committed}");
        // the autopilot reads the servers every few seconds, so it may still call a node that is back unhealthy
        await WaitAsync(async () => await HealthyAsync(http, node.Placed.Node), $"the autopilot to call {node.Placed.Node} healthy");
    }

    private static async Task DockerCliAsync(params string[] arguments)
    {
        using var docker = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("docker", arguments) { RedirectStandardError = true })!;
        var errors = await docker.StandardError.ReadToEndAsync(Cancel);
        await docker.WaitForExitAsync(Cancel);
        Assert.True(docker.ExitCode == 0, $"docker {string.Join(' ', arguments)}: {errors}");
    }

    [Fact(Timeout = TestTimeout)]
    public async Task The_first_node_s_host_rewrites_roles_that_name_a_replaced_key_while_its_node_is_a_standby_and_leaves_no_token_behind()
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        engine.Need();
        using var suite = new DbDataKit.Trust.LocalSuiteIssuer();
        var authority = X509CertificateLoader.LoadCertificate(suite.Authority.Root.RawData);
        using var authorityCertificate = authority;
        string[] machines = ["n1.test", "n2.test", "n3.test"];
        var (hosts, _, token) = await ClusterAsync(machines, suite, authority);
        var mount = DbDataKit.Trust.TrustZoneVault.CertificateMount;
        string[] roles = [DbDataKit.Trust.TrustZoneVault.NodesRole, DbDataKit.Trust.TrustZoneVault.ReconcilerRole];

        // the cluster's own roles name another issuing key, as a snapshot from before `replace-keys` brings back
        using var replaced = new DbDataKit.Trust.LocalSuiteIssuer();
        var old = replaced.Authority.Issuing.ExportCertificatePem() + "\n";
        using (var http = await ClientAsync(hosts[0], authority, token))
        {
            (await http.PostAsJsonAsync($"v1/auth/{mount}/certs/{roles[0]}", HostVaultSetUp.NodesRoleSettings(old, DbDataKit.Trust.LocalSuiteIssuer.TestDomain, "work"), Cancel)).EnsureSuccessStatusCode();
            (await http.PostAsJsonAsync($"v1/auth/{mount}/certs/{roles[1]}", HostVaultSetUp.ReconcilerRoleSettings(old, DbDataKit.Trust.LocalSuiteIssuer.TestDomain, "work"), Cancel)).EnsureSuccessStatusCode();
        }

        // the first node gives up leading: another node leads, and the first answers as a standby
        await WaitAsync(async () =>
        {
            var health = await HealthAsync(hosts[0], authority);
            if (health == HttpStatusCode.OK)
                using (var http = await ClientAsync(hosts[0], authority, token))
                    await http.PutAsync("v1/sys/step-down", null, Cancel);
            return health == HttpStatusCode.TooManyRequests && await LeaderAsync(hosts, authority, token) > 0;
        }, "the first node to be a standby");

        // the host of the first node rewrites both roles through its standby node, which passes the calls on to the leader
        var listed = suite.Authority.Issuing.ExportCertificatePem() + "\n";
        Assert.True(await hosts[0].SetUp.RepinClusterRolesAsync(hosts[0].Placed, listed, Cancel), hosts[0].Said.Text);
        using (var http = await ClientAsync(hosts[0], authority, token))
            foreach (var role in roles)
            {
                var held = (await http.GetFromJsonAsync<JsonObject>($"v1/auth/{mount}/certs/{role}", Cancel))!["data"]!["certificate"]!.GetValue<string>();
                Assert.Equal(suite.Authority.Issuing.Thumbprint, X509Certificate2.CreateFromPem(held).Thumbprint);
            }

        // the roles take the listed key now: a second call writes nothing and says the refusal has another cause
        Assert.False(await hosts[0].SetUp.RepinClusterRolesAsync(hosts[0].Placed, listed, Cancel));
        Assert.Contains("the refusal has another cause", hosts[0].Said.Text);

        // neither the root tokens the host made from the recovery key nor the short tokens it wrote with are left: the test's own is the one root token
        using (var http = await ClientAsync(hosts[0], authority, token))
        {
            var own = (string)(await http.GetFromJsonAsync<JsonObject>("v1/auth/token/lookup-self", Cancel))!["data"]!["accessor"]!;
            var left = await TokensAsync(http);
            Assert.DoesNotContain(left, t => t.Policies.Contains(HostVaultSetUp.RepinPolicyName));
            Assert.Equal([own], left.Where(t => t.Policies.Contains("root")).Select(t => t.Accessor));
        }

        // the reconciler signs in with its certificate of the listed key and writes the zone's rules
        Assert.NotNull(await Reconciler(hosts, suite, authority, () => machines).LookAsync(hosts[0].Placed, Cancel, now: true));
    }

    // every token the cluster holds, by its accessor, with its policies
    private static async Task<IReadOnlyList<(string Accessor, string[] Policies)>> TokensAsync(HttpClient http)
    {
        using var listed = await http.SendAsync(new HttpRequestMessage(new HttpMethod("LIST"), "v1/auth/token/accessors"), Cancel);
        listed.EnsureSuccessStatusCode();
        var tokens = new List<(string, string[])>();
        foreach (var accessor in JsonNode.Parse(await listed.Content.ReadAsStringAsync(Cancel))!["data"]!["keys"]!.AsArray().Select(k => (string)k!))
        {
            using var looked = await http.PostAsJsonAsync("v1/auth/token/lookup-accessor", new { accessor }, Cancel);
            looked.EnsureSuccessStatusCode();
            var policies = JsonNode.Parse(await looked.Content.ReadAsStringAsync(Cancel))!["data"]!["policies"]!.AsArray().Select(p => (string)p!).ToArray();
            tokens.Add((accessor, policies));
        }
        return tokens;
    }

    // three nodes, each started by its host, set up by the first node's host, with a secret written; the hosts, their containers and a root token
    // the nodes' certificates are the suite's, made with its issuing key, as the reconciler writes the cluster's own roles with that key
    private async Task<(List<NodeHost> Hosts, List<string> Ids, string Token)> ClusterAsync(string[] machines, DbDataKit.Trust.LocalSuiteIssuer suite, X509Certificate2 authority)
    {
        var seal = RandomNumberGenerator.GetBytes(32);
        var hosts = machines.Select((m, i) => Host("work", m, [.. machines.Where(o => o != m)], first: i == 0, seal, authority, suite)).ToList();
        var ids = new List<string>();
        foreach (var host in hosts)
        {
            ids.Add((await host.Node.EnsureAsync(Cancel))!);
            await ResolveAsync(host);
        }
        await WaitAsync(async () => await HealthAsync(hosts[0], authority) == HttpStatusCode.NotImplemented, "the first node to listen, not initialised");
        Assert.True(await hosts[0].SetUp.EnsureAsync(hosts[0].Placed, Cancel), hosts[0].Said.Text);
        var token = await RootAsync(hosts[0], authority);
        using (var http = await ClientAsync(hosts[0], authority, token))
        {
            await WaitAsync(async () => await VotersAsync(http) == 3, "three voters in the cluster");
            (await http.PostAsJsonAsync("v1/secret/data/db/orders", new { data = new { password = "one" } }, Cancel)).EnsureSuccessStatusCode();
            // the reconciler counts a node as answering only once the leader's autopilot calls it healthy
            foreach (var machine in machines)
                await WaitAsync(async () => await HealthyAsync(http, machine), $"the autopilot to call {machine} healthy");
        }
        return (hosts, ids, token);
    }

    // the zone's reconciler on the first node's machine, with its certificate, fetching a part of the policy that places the machines listed now,
    // those in nonVoters as nodes that do not vote; it reaches each node at the node's own address, as a host reaches the machines of its zone
    private HostVaultReconciler Reconciler(List<NodeHost> hosts, DbDataKit.Trust.LocalSuiteIssuer suite, X509Certificate2 authority, Func<string[]> listed, string[]? nonVoters = null)
    {
        using (var reconcilerCredential = suite.Peer(suite.Name(DbDataKit.Trust.SuiteKinds.Reconciler, "work", hosts[0].Placed.Node), hosts[0].Placed.Node))
            hosts[0].Secrets.StoreCertificate(reconcilerCredential.Certificate.ExportCertificatePem() + "\n" + reconcilerCredential.Issuing.ExportCertificatePem() + "\n",
                reconcilerCredential.KeyPem(), suite.RootPem, DbDataKit.Trust.SuiteKinds.Reconciler);
        var sequence = 0L;
        DbDataKit.Trust.PublishedPolicy Part()
        {
            var text = "schema: trust-policy/1\nzones:\n  - name: work\n    groups: [runner/eu]\n    secrets: [db/*]\n    vault:\n      nodes:\n"
                + string.Concat(listed().Select(m => $"        - machine: {m}\n" + (nonVoters?.Contains(m) == true ? "          voter: false\n" : "")));
            var key = $"{DbDataKit.Trust.SuiteKinds.Reconciler}/work";
            var part = DbDataKit.Trust.PolicyParts.For(key, DbDataKit.Trust.TrustPolicy.Read(text, DbDataKit.Trust.TrustPolicy.FileName), [], [], []);
            var signed = DbDataKit.Trust.PublishedPolicy.Sign(suite.Authority, ++sequence, DateTimeOffset.UtcNow, part.Policy, part.Revoked, [], part.Certificates, part.Proxies, key);
            return DbDataKit.Trust.PublishedPolicy.Verify(signed, suite.Authority.Root, "the test", DateTimeOffset.UtcNow);
        }
        return new HostVaultReconciler(hosts[0].Secrets, (_, _) => Task.FromResult(Part()),
            (node, certificate, intermediates) => Client(hosts.Single(h => h.Placed.Node == node.Node), authority, certificate, intermediates), log: hosts[0].Said);
    }

    [Fact(Timeout = TestTimeout)]
    public async Task Two_zones_clusters_hold_none_of_each_other_s_secrets_and_refuse_each_other_s_nodes()
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        engine.Need();
        var authority = Authority();
        using var authorityCertificate = authority;
        var work = Host("work", "w1.test", [], first: true, RandomNumberGenerator.GetBytes(32), authority);
        var edge = Host("edge", "e1.test", [], first: true, RandomNumberGenerator.GetBytes(32), authority);
        foreach (var host in new[] { work, edge })
        {
            Assert.NotNull(await host.Node.EnsureAsync(Cancel));
            await ResolveAsync(host);
            await WaitAsync(async () => await HealthAsync(host, authority) == HttpStatusCode.NotImplemented, $"the node {host.Placed.Node} to listen, not initialised");
            Assert.True(await host.SetUp.EnsureAsync(host.Placed, Cancel), host.Said.Text);
        }
        var token = await RootAsync(work, authority);
        using (var http = await ClientAsync(work, authority, token))
        {
            (await http.PostAsJsonAsync("v1/secret/data/db/orders", new { data = new { password = "work's" } }, Cancel)).EnsureSuccessStatusCode();
            // the cluster is its own node only
            var configuration = (await http.GetFromJsonAsync<JsonObject>("v1/sys/storage/raft/configuration", Cancel))!;
            Assert.Equal(["w1.test"], configuration["data"]!["config"]!["servers"]!.AsArray().Select(s => (string)s!["node_id"]!));
        }
        var edgeToken = await RootAsync(edge, authority);
        using (var http = await ClientAsync(edge, authority, edgeToken))
        {
            using var read = await http.GetAsync("v1/secret/data/db/orders", Cancel);
            Assert.NotEqual(HttpStatusCode.OK, read.StatusCode);
        }
        // the edge zone's node presents its certificate at the work zone's node: the role takes only the work zone's nodes
        using var edgeCertificate = edge.Secrets.ClientCertificate()!;
        using var crossed = Client(work, authority, edgeCertificate);
        using var login = await crossed.PostAsJsonAsync($"v1/auth/{DbDataKit.Trust.TrustZoneVault.CertificateMount}/login", new { name = DbDataKit.Trust.TrustZoneVault.NodesRole }, Cancel);
        Assert.False(login.IsSuccessStatusCode, await login.Content.ReadAsStringAsync(Cancel));
    }

    [Fact(Timeout = TestTimeout)]
    public async Task Every_host_of_a_zone_that_lost_all_its_volumes_refuses_a_cluster_someone_else_initialised_until_a_person_resets_it()
    {
        TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
        engine.Need();
        var authority = Authority();
        using var authorityCertificate = authority;
        var seal = RandomNumberGenerator.GetBytes(32);
        string[] machines = ["m1.test", "m2.test", "m3.test"];
        var hosts = machines.Select((m, i) => Host("work", m, [.. machines.Where(o => o != m)], first: i == 0, seal, authority)).ToList();
        // the signer's record of the zone's set-up, as the first node's host reports it and every host asks for it
        DbDataKit.Trust.SealState signer = new(false);
        var setUps = hosts.Select(h => new HostVaultSetUp(h.Secrets, _ => Client(h, authority), (_, cluster, _) =>
        {
            Assert.True(h.Placed.First, "only the first node's host reports a set-up");
            signer = new DbDataKit.Trust.SealState(true, cluster);
            return Task.CompletedTask;
        }, (_, _) => Task.FromResult(signer), log: h.Said)).ToList();
        async Task StartAllAsync()
        {
            foreach (var host in hosts)
            {
                Assert.NotNull(await host.Node.EnsureAsync(Cancel));
                await ResolveAsync(host);
            }
            await WaitAsync(async () => await HealthAsync(hosts[0], authority) == HttpStatusCode.NotImplemented, "the first node to listen, not initialised");
        }
        // every host uses the cluster: the other two once their nodes joined it
        async Task AllUseAsync(string what)
        {
            for (var i = 0; i < hosts.Count; i++)
            {
                var index = i;
                await WaitAsync(async () => await setUps[index].RefusalAsync(hosts[index].Placed, Cancel) is null, $"{hosts[index].Placed.Node} to use the cluster {what}");
            }
        }

        await StartAllAsync();
        Assert.True(await setUps[0].EnsureAsync(hosts[0].Placed, Cancel), hosts[0].Said.Text);
        var setUpCluster = signer.Cluster;
        Assert.Equal(hosts[0].Secrets.RecoveryRecord("work")!.Cluster, setUpCluster);
        await AllUseAsync("set up");

        // every machine of the zone lost its node's volume; the hosts make their nodes again, and a peer with a suite certificate initialises the
        // first node before its host could; the other nodes join that cluster
        await LoseAllAsync(hosts);
        await StartAllAsync();
        using (var http = Client(hosts[0], authority))
            (await http.PutAsJsonAsync("v1/sys/init", new { recovery_shares = 1, recovery_threshold = 1 }, Cancel)).EnsureSuccessStatusCode();
        await WaitAsync(async () =>
        {
            using var http = Client(hosts[1], authority);
            try { return (string?)(await http.GetFromJsonAsync<JsonObject>("v1/sys/seal-status", Cancel))!["cluster_id"] is { } joined && joined != setUpCluster; }
            catch (HttpRequestException) { return false; } // retry: the node is not listening yet
        }, "the second node to join the other cluster");

        // each host refuses it as an error, the other hosts by the id the signer keeps; the first node's host does not initialise it
        Assert.False(await setUps[0].EnsureAsync(hosts[0].Placed, Cancel));
        Assert.Equal(setUpCluster, signer.Cluster);
        Assert.Contains("someone other than the host initialised the node again", (await setUps[0].RefusalAsync(hosts[0].Placed, Cancel))!.Why);
        var refused = await setUps[1].RefusalAsync(hosts[1].Placed, Cancel);
        Assert.True(refused!.Error);
        Assert.Contains($"and the signer recorded the cluster {setUpCluster}", refused.Why);

        // a person removes the volumes again and resets the cluster on the first node's machine: the host sets it up, the signer keeps the new id,
        // and every host uses it once its node joined
        await LoseAllAsync(hosts);
        await StartAllAsync();
        hosts[0].Secrets.MarkReset("work", true);
        // a host started now: the one above waits a minute after its refusal before it looks again
        var again = new HostVaultSetUp(hosts[0].Secrets, _ => Client(hosts[0], authority), (_, cluster, _) => { signer = new DbDataKit.Trust.SealState(true, cluster); return Task.CompletedTask; },
            (_, _) => Task.FromResult(signer), log: hosts[0].Said);
        setUps[0] = again;
        Assert.True(await again.EnsureAsync(hosts[0].Placed, Cancel), hosts[0].Said.Text);
        Assert.NotEqual(setUpCluster, signer.Cluster);
        Assert.Equal(hosts[0].Secrets.RecoveryRecord("work")!.Cluster, signer.Cluster);
        await AllUseAsync("after the reset");
    }

    // removes every node's container and volume, as when each machine's disk is lost; the hosts keep their keys
    private async Task LoseAllAsync(IEnumerable<NodeHost> hosts)
    {
        foreach (var host in hosts)
        {
            foreach (var id in await engine.Docker!.ListAsync($"{ServiceContainerSpec.HostLabel}={host.Prefix}", Cancel)) await engine.Docker.RemoveAsync(id, Cancel);
            await engine.Docker!.RemoveVolumeAsync($"{host.Prefix}-{VaultNodeContainerSpec.Service}", Cancel);
        }
    }

    private sealed record NodeHost(HostVaultNodeSettings Placed, HostVaultNode Node, HostVaultSecrets Secrets, HostVaultSetUp SetUp, Said Said, string Prefix);

    // a machine's host: its own key folder with the node's certificate, the node the policy would place, and the set-up of the zone's first node
    // with suite, the node's certificate is the suite's, made with its issuing key; without, the authority issues it, and is its issuer in the chain kept
    private NodeHost Host(string zone, string machine, string[] peers, bool first, byte[] seal, X509Certificate2 authority, DbDataKit.Trust.LocalSuiteIssuer? suite = null)
    {
        var prefix = $"dbdatakit-test-{run}-{machine.Split('.')[0]}";
        prefixes.Add(prefix);
        string nodePem, keyPem;
        if (suite is null)
        {
            var (pem, key) = NodeCertificate(authority, zone, machine);
            (nodePem, keyPem) = (pem + "\n" + authority.ExportCertificatePem() + "\n", key);
        }
        else
        {
            using var credential = suite.Peer(DbDataKit.Trust.SuiteName.Of(DbDataKit.Trust.LocalSuiteIssuer.TestDomain, DbDataKit.Trust.SuiteKinds.Vault, zone, machine), machine);
            (nodePem, keyPem) = (credential.Certificate.ExportCertificatePem() + "\n" + credential.Issuing.ExportCertificatePem() + "\n", credential.KeyPem());
        }
        var settings = new HostSettings(DockerApi.DockerSocket, Path.Combine(root, machine), [new HostedService(SuiteServices.Runner, "unused@sha256:" + new string('0', 64), [])])
        {
            Prefix = prefix,
            VaultImage = HostVaultNodeDockerTests.PinnedImage(),
        };
        var placed = new HostVaultNodeSettings(HostVaultNodeDockerTests.PinnedImage(), zone, machine, machine, peers) { First = first };
        var keys = Path.Combine(root, machine, "keys");
        var master = new HostMasterKey(keys);
        master.Ensure();
        var secrets = new HostVaultSecrets(keys, master);
        secrets.StoreCertificate(nodePem, keyPem, authority.ExportCertificatePem());
        secrets.StoreSealKey(zone, seal);
        var node = new HostVaultNode(settings, new Networked(new DockerServiceContainers(engine.Docker!), engine.Docker!, Network), secrets, () => (placed, null));
        var said = new Said();
        var host = new NodeHost(placed, node, secrets, null!, said, prefix);
        return host with { SetUp = new HostVaultSetUp(secrets, _ => Client(host, authority), (_, _, _) => Task.CompletedTask, (_, _) => Task.FromResult(new DbDataKit.Trust.SealState(false)), log: said) };
    }

    private HostVaultWatch Watch(NodeHost host, X509Certificate2 authority, string folder, LinkBook links) =>
        new(host.Secrets, (_, certificate) => Client(host, authority, certificate), new HostVaultSnapshots(folder), links);

    // each node's address in the test's network, the container's own, which the test reaches from the engine's machine; read again after a restart
    private readonly Dictionary<string, string> addresses = [];

    private async Task<string> ResolveAsync(NodeHost host)
    {
        var inspected = await engine.Docker!.InspectAsync($"{host.Prefix}-{VaultNodeContainerSpec.Service}", Cancel);
        return addresses[host.Prefix] = (string)inspected["NetworkSettings"]!["Networks"]![Network]!["IPAddress"]!;
    }

    private HttpClient Client(NodeHost host, X509Certificate2 authority, X509Certificate2? presented = null, X509Certificate2Collection? intermediates = null)
    {
        // the nodes' addresses are the engine's own network, which a proxy the machine names cannot reach
        var handler = new SocketsHttpHandler { UseProxy = false };
        // the node takes only a caller with a certificate under the suite's root; the test calls as the host, with the node's certificate and the
        // certificate it was issued under
        handler.SslOptions.ClientCertificateContext = System.Net.Security.SslStreamCertificateContext.Create(presented ?? host.Secrets.ClientCertificate()!,
            presented is null ? host.Secrets.ClientIntermediates() : intermediates ?? []);
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, sent, _) =>
        {
            if (certificate is null) return false;
            using var chain = new X509Chain();
            chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
            chain.ChainPolicy.CustomTrustStore.Add(authority);
            // the issuing certificate the node sent beside its own
            if (sent is not null) foreach (var element in sent.ChainElements) chain.ChainPolicy.ExtraStore.Add(element.Certificate);
            chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
            return chain.Build(new X509Certificate2(certificate));
        };
        return new HttpClient(handler) { BaseAddress = new Uri($"https://{addresses[host.Prefix]}:{HostVaultNodeSettings.ApiPort}/"), Timeout = TimeSpan.FromSeconds(30) };
    }

    private Task<HttpClient> ClientAsync(NodeHost host, X509Certificate2 authority, string token)
    {
        var http = Client(host, authority);
        http.DefaultRequestHeaders.Add("X-Vault-Token", token);
        return Task.FromResult(http);
    }

    // a root token made from the recovery key the host of the zone's first node keeps, as a person makes one
    private async Task<string> RootAsync(NodeHost host, X509Certificate2 authority)
    {
        using var http = Client(host, authority);
        return await VaultRootToken.MakeAsync(http, host.Secrets, host.Placed.Zone, Cancel);
    }

    private async Task<HttpStatusCode?> HealthAsync(NodeHost host, X509Certificate2 authority)
    {
        using var http = Client(host, authority);
        try
        {
            using var response = await http.GetAsync("v1/sys/health", Cancel);
            return response.StatusCode;
        }
        catch (HttpRequestException)
        {
            // retry: the node is not listening yet
            return null;
        }
    }

    private static async Task<int> VotersAsync(HttpClient http)
    {
        using var response = await http.GetAsync("v1/sys/storage/raft/configuration", Cancel);
        if (!response.IsSuccessStatusCode) return 0;
        var answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(Cancel))!;
        return answer["data"]!["config"]!["servers"]!.AsArray().Count(s => (bool?)s!["voter"] == true);
    }

    // the node ids of the cluster's Raft configuration, in ordinal order
    private static async Task<IReadOnlyList<string>> ServersAsync(HttpClient http)
    {
        var configuration = (await http.GetFromJsonAsync<JsonObject>("v1/sys/storage/raft/configuration", Cancel))!;
        return [.. configuration["data"]!["config"]!["servers"]!.AsArray().Select(s => (string)s!["node_id"]!).Order(StringComparer.Ordinal)];
    }

    // whether the leader's autopilot calls the server healthy
    private static async Task<bool> HealthyAsync(HttpClient http, string server)
    {
        using var response = await http.GetAsync("v1/sys/storage/raft/autopilot/state", Cancel);
        if (!response.IsSuccessStatusCode) return false;
        return (bool?)JsonNode.Parse(await response.Content.ReadAsStringAsync(Cancel))!["data"]?["servers"]?[server]?["healthy"] == true;
    }

    private async Task<int> LeaderAsync(List<NodeHost> hosts, X509Certificate2 authority, string token)
    {
        using var http = await ClientAsync(hosts[0], authority, token);
        var configuration = (await http.GetFromJsonAsync<JsonObject>("v1/sys/storage/raft/configuration", Cancel))!;
        var leader = (string)configuration["data"]!["config"]!["servers"]!.AsArray().Single(s => (bool?)s!["leader"] == true)!["node_id"]!;
        return hosts.FindIndex(h => h.Placed.Node == leader);
    }

    // 90 seconds by the clock, however long each try takes: a try that waits out its client's timeout counts against the same limit
    private static async Task WaitAsync(Func<Task<bool>> done, string what)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.Elapsed < TimeSpan.FromSeconds(90))
        {
            if (await done()) return;
            await Task.Delay(TimeSpan.FromSeconds(1), Cancel);
        }
        Assert.Fail($"waited {watch.Elapsed.TotalSeconds:0} seconds for {what}");
    }

    private static X509Certificate2 Authority()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=test vault authority", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
    }

    // the node's certificate of the kind vault: its machine's name, which the other nodes check when they join, and its suite name
    private static (string NodePem, string KeyPem) NodeCertificate(X509Certificate2 authority, string zone, string machine)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={machine}", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(machine);
        names.AddUri(new Uri(DbDataKit.Trust.SuiteName.Of(DbDataKit.Trust.LocalSuiteIssuer.TestDomain, DbDataKit.Trust.SuiteKinds.Vault, zone, machine).ToString()));
        request.CertificateExtensions.Add(names.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1"), new Oid("1.3.6.1.5.5.7.3.2")], false));
        using var node = request.Create(authority, DateTimeOffset.UtcNow.AddMinutes(-5), authority.NotAfter.AddHours(-1), RandomNumberGenerator.GetBytes(8));
        return (node.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem());
    }

    // the platform of the test's engine, with each vault node in the test's network under its machine's name in place of the machine's ports
    private sealed class Networked(DockerServiceContainers inner, DockerApi docker, string network) : IServiceContainers
    {
        public string Name => inner.Name;
        public Task<ServiceImage?> ImageAsync(string image, CancellationToken cancel) => inner.ImageAsync(image, cancel);
        public Task PullAsync(string image, CancellationToken cancel) => inner.PullAsync(image, cancel);
        public Task<IReadOnlyList<ServiceContainer>> ListAsync(string host, CancellationToken cancel) => inner.ListAsync(host, cancel);
        public Task<ServiceContainer?> FindAsync(string name, CancellationToken cancel) => inner.FindAsync(name, cancel);
        public Task<string> CreateAsync(ServiceContainerSpec spec, CancellationToken cancel) => inner.CreateAsync(spec, cancel);
        public Task StartAsync(string id, CancellationToken cancel) => inner.StartAsync(id, cancel);
        public Task StopAsync(string id, int seconds, CancellationToken cancel) => inner.StopAsync(id, seconds, cancel);
        public Task RemoveAsync(string id, CancellationToken cancel) => inner.RemoveAsync(id, cancel);
        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, CancellationToken cancel) => inner.ExecAsync(id, command, cancel);
        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, ReadOnlyMemory<byte> input, CancellationToken cancel) =>
            inner.ExecAsync(id, command, input, cancel);
        public Task<string> CreateAsync(StateContainerSpec spec, CancellationToken cancel) => inner.CreateAsync(spec, cancel);

        public async Task<string> CreateAsync(VaultNodeContainerSpec spec, CancellationToken cancel)
        {
            await docker.EnsureVolumeAsync(spec.Volume, new Dictionary<string, string> { [ServiceContainerSpec.HostLabel] = spec.Host }, cancel);
            var body = DockerServiceContainers.VaultBody(spec);
            body["HostConfig"]!["PortBindings"] = new JsonObject();
            body["HostConfig"]!["NetworkMode"] = network;
            body["NetworkingConfig"] = new JsonObject { ["EndpointsConfig"] = new JsonObject { [network] = new JsonObject { ["Aliases"] = new JsonArray(spec.Node.Address) } } };
            return await docker.CreateAsync(body, cancel, spec.Name);
        }
    }

    // what the set-up wrote, so a failed step names itself in the assertion
    private sealed class Said : Microsoft.Extensions.Logging.ILogger
    {
        private readonly List<string> lines = [];

        public string Text => string.Join("\n", lines);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => lines.Add(formatter(state, exception) + (exception is null ? "" : " | " + exception));
    }
}
