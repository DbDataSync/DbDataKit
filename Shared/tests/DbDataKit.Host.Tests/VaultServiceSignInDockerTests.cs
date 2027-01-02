using System.Net;
using System.Text;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using DbDataKit.Hosting.Startup;
using DbDataKit.Sandbox;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Vault;
using DbDataKit.Trust;

namespace DbDataKit.Host.Tests;

/// <summary>
/// A zone's OpenBao node from the release's image, started and set up by its host with certificates of one suite authority: the zone's reconciler
/// writes the cluster's rules from its part of the policy, and a service of the suite reads a secret the way the Runner and the Gateway read one,
/// signed in with its own suite certificate and the issuing certificate beside it at a role that trusts the suite's root and nothing else. It reads
/// only what its group's rule grants; another group and the console are refused, the read naming the secret. A certificate the policy revokes,
/// a Runner's or a reconciler's, signs in no more once a reconciler writes the policy's revocation list.
/// Skips where no Docker engine answers, and fails there with <c>DBDATAKIT_TEST_REQUIRE_DOCKER=true</c>.
/// </summary>
public sealed class VaultServiceSignInDockerTests(ServiceHostDockerTests.Engine engine) : IClassFixture<ServiceHostDockerTests.Engine>, IAsyncLifetime
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private const string Zone = "main";
    private const string Machine = "v1.test";

    private readonly string root = Directory.CreateTempSubdirectory("vault-sign-in-").FullName;
    private readonly string run = Guid.NewGuid().ToString("N")[..8];
    private readonly LocalSuiteIssuer suite = new();
    private string Prefix => $"dbdatakit-test-{run}-v1";
    private string Network => $"dbdatakit-test-{run}";
    private string address = "";

    // bounded by its own time: a test's timeout does not cover the class's set-up, and the run's token is cancelled only when the run is
    public async ValueTask InitializeAsync()
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Cancel);
        timeout.CancelAfter(TimeSpan.FromMinutes(1));
        if (engine.Docker is { } docker) await docker.EnsureNetworkAsync(Network, new Dictionary<string, string> { [ServiceContainerSpec.HostLabel] = Network }, timeout.Token);
    }

    public async ValueTask DisposeAsync()
    {
        if (engine.Docker is { } docker)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            foreach (var id in await docker.ListAsync($"{ServiceContainerSpec.HostLabel}={Prefix}", timeout.Token)) await docker.RemoveAsync(id, timeout.Token);
            await docker.RemoveVolumeAsync($"{Prefix}-{VaultNodeContainerSpec.Service}", timeout.Token);
            await docker.RemoveNetworkAsync(Network, timeout.Token);
        }
        suite.Dispose();
        Directory.Delete(root, recursive: true);
    }

    [Fact(Timeout = HostTestTimeouts.Docker)]
    public async Task The_reconciler_writes_the_zone_s_rules_from_the_policy_and_a_service_reads_only_what_its_group_is_granted()
    {
        engine.Need();
        var (secrets, _) = await StartAsync();

        // the secrets, written with a root token from the recovery key; the set-up mounted the engine they are kept in
        var token = await RootAsync(secrets);
        using (var http = Client(token))
        {
            (await http.PostAsJsonAsync("v1/secret/data/connections/erp/login", new { data = new { user = "erp", password = "erp-pass" } }, Cancel)).EnsureSuccessStatusCode();
            (await http.PostAsJsonAsync("v1/secret/data/connections/crm/login", new { data = new { password = "crm-pass" } }, Cancel)).EnsureSuccessStatusCode();
            (await http.PostAsync("v1/auth/token/revoke-self", null, Cancel)).EnsureSuccessStatusCode();
        }

        // the zone's reconciler on this machine, with a certificate of its own kind, writes the rules from its part of the policy
        using (var reconcilerCredential = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Reconciler, Zone, Machine), Machine))
            secrets.StoreCertificate(reconcilerCredential.Certificate.ExportCertificatePem() + "\n" + reconcilerCredential.Issuing.ExportCertificatePem() + "\n",
                reconcilerCredential.KeyPem(), suite.RootPem, SuiteKinds.Reconciler);
        var policy = "schema: trust-policy/1\nrules:\n  - caller: runner/eu\n    read_secrets: [connections/erp/*]\n";
        var reconciler = new HostVaultReconciler(secrets, (credential, _) =>
        {
            Assert.Equal(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Reconciler, Zone, Machine), credential.Name);
            return Task.FromResult(Part(policy));
        }, (_, certificate, intermediates) => Client(presented: SuiteCredential.ClientContext(certificate, intermediates)));
        var placed = Placed;
        var applied = await reconciler.LookAsync(placed, Cancel, now: true);
        Assert.Equal(["dbdatakit-read-runner-eu"], applied!.Written);
        // the same policy again changes nothing
        var again = await reconciler.LookAsync(placed, Cancel, now: true);
        Assert.Equal((0, 0), (again!.Written.Count, again.Removed.Count));

        using var runner = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, "eu", "runner-1"));
        using (var read = Chain(runner))
        {
            Assert.Equal("erp-pass", await ReadAsync(read.Chain, "vault:work/connections/erp/login#password"));
            Assert.Equal("erp", await ReadAsync(read.Chain, "vault:work/connections/erp/login#user"));
            var refused = await Assert.ThrowsAsync<VaultReadException>(() => ReadAsync(read.Chain, "vault:work/connections/crm/login#password"));
            Assert.Contains("was refused reading 'connections/crm/login' (HTTP 403)", refused.Message);
        }

        // a group the policy does not list, and the console, are refused, the read naming the secret
        foreach (var name in new[] { SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, "us", "runner-9"), SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Console, null, "console-1") })
        {
            using var other = suite.Peer(name);
            using var read = Chain(other);
            var refused = await Assert.ThrowsAsync<VaultReadException>(() => ReadAsync(read.Chain, "vault:work/connections/erp/login#password"));
            Assert.Contains("was refused signing in with this service's suite certificate to read 'connections/erp/login'", refused.Message);
        }

        // a policy that moves the rule to another group: the old role and policy go, and the Runner of eu signs in no more
        policy = "schema: trust-policy/1\nrules:\n  - caller: runner/us\n    read_secrets: [connections/crm/*]\n";
        applied = await reconciler.LookAsync(placed, Cancel, now: true);
        Assert.Equal(["dbdatakit-read-runner-us"], applied!.Written);
        Assert.Equal(["dbdatakit-read-runner-eu"], applied.Removed);
        using (var read = Chain(runner))
            Assert.Contains("refused signing in", (await Assert.ThrowsAsync<VaultReadException>(() => ReadAsync(read.Chain, "vault:work/connections/erp/login#password"))).Message);
        using (var us = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, "us", "runner-9")))
        using (var read = Chain(us))
            Assert.Equal("crm-pass", await ReadAsync(read.Chain, "vault:work/connections/crm/login#password"));

        // the certificate alone, without the issuing certificate it was issued under, is refused by the node's listener, which trusts only the root
        using var alone = runner.WithKey();
        var handler = new SocketsHttpHandler { UseProxy = false };
        handler.SslOptions.ClientCertificates = [alone];
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) => SuiteServer(certificate);
        using var bare = new HttpClient(handler) { BaseAddress = new Uri($"https://{address}:{HostVaultNodeSettings.ApiPort}/") };
        await Assert.ThrowsAnyAsync<HttpRequestException>(() => bare.PostAsJsonAsync($"v1/auth/{TrustZoneVault.CertificateMount}/login", new { }, Cancel));
    }

    [Fact(Timeout = HostTestTimeouts.Docker)]
    public async Task A_revoked_certificate_signs_in_no_more_once_a_reconciler_writes_the_policy_s_revocation_list()
    {
        engine.Need();
        var (secrets, _) = await StartAsync();
        var token = await RootAsync(secrets);
        using (var http = Client(token))
        {
            (await http.PostAsJsonAsync("v1/secret/data/connections/erp/login", new { data = new { password = "erp-pass" } }, Cancel)).EnsureSuccessStatusCode();
            (await http.PostAsync("v1/auth/token/revoke-self", null, Cancel)).EnsureSuccessStatusCode();
        }

        // two machines of the zone, each with its host's reconciler; the second keeps its certificate in a key folder of its own
        using var first = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Reconciler, Zone, Machine), Machine);
        using var second = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Reconciler, Zone, "v2.test"), "v2.test");
        var otherKeys = Path.Combine(root, "host-2", "keys");
        var otherMaster = new HostMasterKey(otherKeys);
        otherMaster.Ensure();
        var otherSecrets = new HostVaultSecrets(otherKeys, otherMaster);
        foreach (var (kept, credential) in new[] { (secrets, first), (otherSecrets, second) })
            kept.StoreCertificate(credential.Certificate.ExportCertificatePem() + "\n" + credential.Issuing.ExportCertificatePem() + "\n", credential.KeyPem(), suite.RootPem, SuiteKinds.Reconciler);
        const string policy = "schema: trust-policy/1\nrules:\n  - caller: runner/eu\n    read_secrets: [connections/erp/*]\n";
        var revoked = new List<RevokedCertificate>();
        HostVaultReconciler Reconciler(HostVaultSecrets kept, DbDataKit.Monitoring.LinkBook links) => new(kept, (_, _) => Task.FromResult(Part(policy, revoked)),
            (_, certificate, intermediates) => Client(presented: SuiteCredential.ClientContext(certificate, intermediates)), links: links);
        var firstLinks = new DbDataKit.Monitoring.LinkBook();
        var secondLinks = new DbDataKit.Monitoring.LinkBook();
        var onFirst = Reconciler(secrets, firstLinks);
        var onSecond = Reconciler(otherSecrets, secondLinks);

        var applied = await onFirst.LookAsync(Placed, Cancel, now: true);
        Assert.Equal([], applied!.Revoked);
        Assert.Equal(Placed.ApiAddress, firstLinks.All().Single(l => l.Link == DbDataKit.Monitoring.LinkNames.VaultRules) is { FailingSince: null, LastSuccess: not null } link ? link.Peer : null);
        using var runner = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, "eu", "runner-1"));
        using (var read = Chain(runner))
            Assert.Equal("erp-pass", await ReadAsync(read.Chain, "vault:work/connections/erp/login#password"));

        // the signer revokes the Runner and the first machine's reconciler; the second machine's reconciler writes the list at its next pass
        revoked.Add(new RevokedCertificate(runner.Certificate.SerialNumber, runner.Name.ToString(), DateTimeOffset.UtcNow.AddDays(30)));
        revoked.Add(new RevokedCertificate(first.Certificate.SerialNumber, first.Name.ToString(), DateTimeOffset.UtcNow.AddDays(30)));
        applied = await onSecond.LookAsync(Placed, Cancel, now: true);
        Assert.Equal(new[] { runner.Certificate.SerialNumber, first.Certificate.SerialNumber }.Order(StringComparer.Ordinal), applied!.Revoked);

        // the Runner's group still has its role, and its sign-in is refused: the read fails naming the secret
        using (var read = Chain(runner))
            Assert.Contains("was refused signing in with this service's suite certificate to read 'connections/erp/login'",
                (await Assert.ThrowsAsync<VaultReadException>(() => ReadAsync(read.Chain, "vault:work/connections/erp/login#password"))).Message);
        // another Runner of the same group still reads
        using (var other = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, "eu", "runner-2")))
        using (var read = Chain(other))
            Assert.Equal("erp-pass", await ReadAsync(read.Chain, "vault:work/connections/erp/login#password"));

        // the revoked reconciler writes no rule: its sign-in is refused, and its link says so
        Assert.Null(await onFirst.LookAsync(Placed, Cancel, now: true));
        var refused = firstLinks.All().Single(l => l.Link == DbDataKit.Monitoring.LinkNames.VaultRules);
        Assert.Equal(DbDataKit.Monitoring.LinkFailure.Refused, refused.Reason);
        Assert.NotNull(refused.FailingSince);

        // the same list again is written and reported unchanged
        Assert.Null((await onSecond.LookAsync(Placed, Cancel, now: true))!.Revoked);
    }

    [Fact(Timeout = HostTestTimeouts.Docker)]
    public async Task After_the_keys_are_replaced_a_certificate_of_the_old_issuing_key_signs_in_no_more_once_the_reconciler_moved_the_roles_its_own_included()
    {
        engine.Need();
        var (secrets, setUp) = await StartAsync();
        var token = await RootAsync(secrets);
        byte[] snapshot;
        using (var http = Client(token))
        {
            (await http.PostAsJsonAsync("v1/secret/data/connections/erp/login", new { data = new { password = "erp-pass" } }, Cancel)).EnsureSuccessStatusCode();
            // a snapshot from before the keys are replaced (and before any read rule): its roles take the old issuing key
            snapshot = await http.GetByteArrayAsync("v1/sys/storage/raft/snapshot", Cancel);
            (await http.PostAsync("v1/auth/token/revoke-self", null, Cancel)).EnsureSuccessStatusCode();
        }
        using (var first = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Reconciler, Zone, Machine), Machine))
            secrets.StoreCertificate(first.Certificate.ExportCertificatePem() + "\n" + first.Issuing.ExportCertificatePem() + "\n", first.KeyPem(), suite.RootPem, SuiteKinds.Reconciler);
        const string policy = "schema: trust-policy/1\nrules:\n  - caller: runner/eu\n    read_secrets: [connections/erp/*]\n";
        var links = new DbDataKit.Monitoring.LinkBook();
        var reconciler = new HostVaultReconciler(secrets, (_, _) => Task.FromResult(Part(policy)),
            (_, certificate, intermediates) => Client(presented: SuiteCredential.ClientContext(certificate, intermediates)), links: links, repin: setUp.RepinClusterRolesAsync);
        Assert.NotNull(await reconciler.LookAsync(Placed, Cancel, now: true));
        Assert.False(reconciler.Replaced);
        using var runner = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, "eu", "runner-1"));
        using (var read = Chain(runner))
            Assert.Equal("erp-pass", await ReadAsync(read.Chain, "vault:work/connections/erp/login#password"));

        // `replace-keys`: the zone's part is signed with the new keys and carries key list 2; the reconciler's pass signs in with its certificate of the
        // old issuing key, moves every role to the new one, its own last, and says its certificate is to be renewed
        replaced = suite.ReplaceKeys();
        Assert.NotNull(await reconciler.LookAsync(Placed, Cancel, now: true));
        Assert.True(reconciler.Replaced);

        // the Runner's certificate of the old issuing key signs in no more; one of the new key reads
        using (var read = Chain(runner))
            Assert.Contains("was refused signing in with this service's suite certificate to read 'connections/erp/login'",
                (await Assert.ThrowsAsync<VaultReadException>(() => ReadAsync(read.Chain, "vault:work/connections/erp/login#password"))).Message);
        using (var renewedRunner = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, "eu", "runner-1")))
        using (var read = Chain(renewedRunner))
            Assert.Equal("erp-pass", await ReadAsync(read.Chain, "vault:work/connections/erp/login#password"));

        // the node's certificate of the old key no longer signs in at the nodes' role
        using (var asNode = Client(presented: asHost))
            Assert.False((await asNode.PostAsJsonAsync($"v1/auth/{TrustZoneVault.CertificateMount}/login", new { name = TrustZoneVault.NodesRole }, Cancel)).IsSuccessStatusCode);

        // nor does the reconciler's own: its next pass is refused, until the host stores the renewed certificate
        Assert.Null(await reconciler.LookAsync(Placed, Cancel, now: true));
        Assert.Equal(DbDataKit.Monitoring.LinkFailure.Refused, links.All().Single(l => l.Link == DbDataKit.Monitoring.LinkNames.VaultRules).Reason);
        using (var renewed = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Reconciler, Zone, Machine), Machine))
            secrets.StoreCertificate(renewed.Certificate.ExportCertificatePem() + "\n" + renewed.Issuing.ExportCertificatePem() + "\n", renewed.KeyPem(), suite.RootPem, SuiteKinds.Reconciler);
        Assert.NotNull(await reconciler.LookAsync(Placed, Cancel, now: true));
        Assert.False(reconciler.Replaced);

        // the snapshot from before the replacement is restored: its roles take only the old issuing key, so the reconciler's new certificate is
        // refused at its role; the host keeps the zone's recovery key, rewrites the two roles with a root token from it, and the pass goes on
        var restoreToken = await RootAsync(secrets);
        using (var http = Client(restoreToken))
        using (var body = new ByteArrayContent(snapshot))
            (await http.PostAsync("v1/sys/storage/raft/snapshot-force", body, Cancel)).EnsureSuccessStatusCode();
        await WaitAsync(async () => await HealthAsync() == HttpStatusCode.OK, "the node to answer after the restore");
        var restored = await reconciler.LookAsync(Placed, Cancel, now: true);
        Assert.NotNull(restored);
        Assert.Equal(["dbdatakit-read-runner-eu"], restored!.Written);
        using (var read = Chain(runner))
            Assert.Contains("refused signing in", (await Assert.ThrowsAsync<VaultReadException>(() => ReadAsync(read.Chain, "vault:work/connections/erp/login#password"))).Message);
    }

    // the authority the keys replaced, whose issuing key the node's certificate was made with
    private SuiteAuthority? replaced;

    [Fact(Timeout = HostTestTimeouts.Docker)]
    public async Task A_reconciler_whose_part_is_past_the_ceiling_removes_the_read_roles_and_raises_an_alarm_until_a_fresh_part_restores_them()
    {
        engine.Need();
        var (secrets, _) = await StartAsync();
        var token = await RootAsync(secrets);
        using (var http = Client(token))
        {
            (await http.PostAsJsonAsync("v1/secret/data/connections/erp/login", new { data = new { password = "erp-pass" } }, Cancel)).EnsureSuccessStatusCode();
            (await http.PostAsync("v1/auth/token/revoke-self", null, Cancel)).EnsureSuccessStatusCode();
        }
        using (var credential = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Reconciler, Zone, Machine), Machine))
            secrets.StoreCertificate(credential.Certificate.ExportCertificatePem() + "\n" + credential.Issuing.ExportCertificatePem() + "\n", credential.KeyPem(), suite.RootPem, SuiteKinds.Reconciler);
        const string policy = "schema: trust-policy/1\nrules:\n  - caller: runner/eu\n    read_secrets: [connections/erp/*]\n";

        // the console's answer: a part, or nothing at all
        PublishedPolicy? answer = Part(policy);
        var clock = new Later();
        var links = new DbDataKit.Monitoring.LinkBook();
        HostVaultRefusal? refusal = null;
        var reconciler = new HostVaultReconciler(secrets, (_, _) => answer is null ? throw new SuiteTrustException("the console does not answer", refused: false) : Task.FromResult(answer),
            (_, certificate, intermediates) => Client(presented: SuiteCredential.ClientContext(certificate, intermediates)), clock, links: links, refusal: (_, _) => Task.FromResult(refusal));
        DbDataKit.Monitoring.LinkHealth Link() => links.All().Single(l => l.Link == DbDataKit.Monitoring.LinkNames.VaultRules);

        using var runner = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, "eu", "runner-1"));
        async Task ReadsAsync(bool may)
        {
            using var read = Chain(runner);
            if (may) Assert.Equal("erp-pass", await ReadAsync(read.Chain, "vault:work/connections/erp/login#password"));
            else Assert.Contains("refused signing in", (await Assert.ThrowsAsync<VaultReadException>(() => ReadAsync(read.Chain, "vault:work/connections/erp/login#password"))).Message);
        }

        Assert.Equal(["dbdatakit-read-runner-eu"], (await reconciler.LookAsync(Placed, Cancel, now: true))!.Written);
        await ReadsAsync(true);

        // a console that keeps answering with the same part: inside the ceiling the rules stand, and past it they go
        clock.Ahead = TimeSpan.FromDays(6);
        Assert.Null((await reconciler.LookAsync(Placed, Cancel, now: true))!.Stale);
        await ReadsAsync(true);
        clock.Ahead = TimeSpan.FromDays(8);
        var applied = await reconciler.LookAsync(Placed, Cancel, now: true);
        Assert.Equal(["dbdatakit-read-runner-eu"], applied!.Removed);
        Assert.Contains("the staleness ceiling", applied.Stale);
        Assert.Equal(HostVaultReconciler.RefusedStops, Link().AtDeadline);
        Assert.True(Link().Deadline < clock.GetUtcNow());
        Assert.NotNull(Link().FailingSince);
        await ReadsAsync(false);
        Assert.Empty((await reconciler.LookAsync(Placed, Cancel, now: true))!.Removed);

        // a fresh part restores them, and clears the alarm
        answer = Part(policy, issued: clock.GetUtcNow());
        Assert.Equal(["dbdatakit-read-runner-eu"], (await reconciler.LookAsync(Placed, Cancel, now: true))!.Written);
        Assert.Equal((null, null), (Link().Deadline, Link().FailingSince));
        await ReadsAsync(true);

        // a second host that alone holds an old part leaves the rules the cluster's newest keeps fresh
        var fresh = answer;
        answer = Part(policy, issued: clock.GetUtcNow().AddDays(-8));
        Assert.Null(await reconciler.LookAsync(Placed, Cancel, now: true));
        Assert.Null(Link().Deadline);
        await ReadsAsync(true);

        // a console that answers nothing: the rules stand until the ceiling of the part they were written from
        answer = null;
        Assert.Null(await reconciler.LookAsync(Placed, Cancel, now: true));
        await ReadsAsync(true);
        clock.Ahead = TimeSpan.FromDays(16);
        applied = await reconciler.LookAsync(Placed, Cancel, now: true);
        Assert.Equal(["dbdatakit-read-runner-eu"], applied!.Removed);
        await ReadsAsync(false);

        // a host that cannot ask whether the cluster is set up writes nothing into it, and still takes away rules past their ceiling
        answer = Part(policy, issued: clock.GetUtcNow());
        Assert.Equal(["dbdatakit-read-runner-eu"], (await reconciler.LookAsync(Placed, Cancel, now: true))!.Written);
        refusal = new HostVaultRefusal("the console does not answer the question", Error: false);
        Assert.Null(await reconciler.LookAsync(Placed, Cancel, now: true));
        await ReadsAsync(true);
        clock.Ahead = TimeSpan.FromDays(24);
        Assert.Null(await reconciler.LookAsync(Placed, Cancel, now: true));
        await ReadsAsync(false);
        Assert.NotNull(fresh);
    }

    [Fact(Timeout = HostTestTimeouts.Docker)]
    public async Task The_node_s_audit_log_records_a_read_and_cannot_be_turned_off_and_the_host_searches_rotates_prunes_and_copies_it()
    {
        engine.Need();
        var (secrets, _) = await StartAsync();
        var token = await RootAsync(secrets);
        using (var http = Client(token))
            (await http.PostAsJsonAsync("v1/secret/data/connections/erp/login", new { data = new { password = "erp-pass-value" } }, Cancel)).EnsureSuccessStatusCode();
        using (var credential = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Reconciler, Zone, Machine), Machine))
            secrets.StoreCertificate(credential.Certificate.ExportCertificatePem() + "\n" + credential.Issuing.ExportCertificatePem() + "\n", credential.KeyPem(), suite.RootPem, SuiteKinds.Reconciler);
        var reconciler = new HostVaultReconciler(secrets, (_, _) => Task.FromResult(Part("schema: trust-policy/1\nrules:\n  - caller: runner/eu\n    read_secrets: [connections/erp/*]\n")),
            (_, certificate, intermediates) => Client(presented: SuiteCredential.ClientContext(certificate, intermediates)));
        await reconciler.LookAsync(Placed, Cancel, now: true);
        using (var runner = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, "eu", "runner-1")))
        using (var read = Chain(runner))
            Assert.Equal("erp-pass-value", await ReadAsync(read.Chain, "vault:work/connections/erp/login#password"));

        // the device declared in the node's configuration cannot be turned off, nor another added, even with the root token
        using (var http = Client(token))
        {
            using var disabled = await http.DeleteAsync("v1/sys/audit/file", Cancel);
            Assert.Equal(HttpStatusCode.BadRequest, disabled.StatusCode);
            Assert.Contains("cannot disable configuration-managed audit device", await disabled.Content.ReadAsStringAsync(Cancel));
            using var added = await http.PostAsJsonAsync("v1/sys/audit/other", new { type = "file", options = new { file_path = "/tmp/other.log" } }, Cancel);
            Assert.False(added.IsSuccessStatusCode);
        }

        var platform = new DockerServiceContainers(engine.Docker!);
        var container = (string)(await engine.Docker!.InspectAsync($"{Prefix}-{VaultNodeContainerSpec.Service}", Cancel))["Id"]!;
        async Task<string> FileAsync(string name)
        {
            var result = await platform.ExecAsync(container, ["cat", $"{VaultNodeContainerSpec.AuditFolder}/{name}"], Cancel);
            Assert.True(result.ExitCode == 0, result.Stderr);
            return result.Stdout;
        }
        async Task<string> ListAsync() => (await platform.ExecAsync(container, ["ls", VaultNodeContainerSpec.AuditFolder], Cancel)).Stdout;

        // the read is in the file with the certificate and the path, and no value
        var log = await FileAsync(VaultNodeContainerSpec.AuditFile);
        Assert.Contains("\"common_name\":\"runner runner-1\"", log);
        Assert.Contains("secret/data/connections/erp/login", log);
        Assert.DoesNotContain("erp-pass-value", log);

        // the copy goes to a syslog server, one frame for each line
        // the listener is kept bound for the test, and the host connects to the port it holds
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var received = new StringBuilder();
        var reading = Task.Run(async () =>
        {
            using var accepted = await listener.AcceptTcpClientAsync(Cancel);
            using var from = new StreamReader(accepted.GetStream(), Encoding.UTF8);
            var buffer = new char[8192];
            int count;
            while ((count = await from.ReadAsync(buffer, Cancel)) > 0)
                lock (received) received.Append(buffer, 0, count);
        }, Cancel);
        var clock = new Later();
        var links = new DbDataKit.Monitoring.LinkBook();
        var chosen = new VaultAuditSettings(7, $"tcp://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}");
        await using (var audit = new HostVaultAudit(platform, Path.Combine(root, "vault-audit.json"), _ => Task.FromResult(chosen), links, clock, trustDomain: () => DbDataKit.Trust.LocalSuiteIssuer.TestDomain))
        {
            await audit.LookNowAsync(Placed, container, Cancel);
            await audit.Copying;
            await WaitAsync(() => Task.FromResult(Text(received).Contains("secret/data/connections/erp/login", StringComparison.Ordinal)), "the copy at the syslog server");
            Assert.Matches("^[0-9]+ <134>1 [^ ]+ v1\\.test dbdatakit-vault - audit - \\{", Text(received));
            Assert.DoesNotContain("erp-pass-value", Text(received));
            Assert.Null(links.All().Single(l => l.Link == DbDataKit.Monitoring.LinkNames.VaultAuditCopy).FailingSince);
            Assert.Null(links.All().Single(l => l.Link == DbDataKit.Monitoring.LinkNames.VaultAudit).FailingSince);

            // the search finds the read by the certificate's name, in either form, and time
            var found = await audit.SearchAsync(Placed, container, new VaultAuditQuery("spiffe://suite.test/runner/eu/runner-1"), Cancel);
            var entry = found.Entries.Single(e => e.Operation == "read" && e.Path == "secret/data/connections/erp/login");
            Assert.Equal(("spiffe://suite.test/runner/eu/runner-1", "runner runner-1", true), (entry.Name, entry.CommonName, entry.Allowed));
            Assert.Equal(("main", "v1.test"), (found.Zone, found.Node));
            Assert.Contains((await audit.SearchAsync(Placed, container, new VaultAuditQuery("RUNNER RUNNER-1"), Cancel)).Entries, e => e.Path == entry.Path);
            Assert.Empty((await audit.SearchAsync(Placed, container, new VaultAuditQuery("spiffe://suite.test/runner/us/runner-1"), Cancel)).Entries);
            Assert.Empty((await audit.SearchAsync(Placed, container, new VaultAuditQuery("runner-1", To: DateTimeOffset.UtcNow.AddHours(-1)), Cancel)).Entries);

            // the next day the file is renamed, the server writes a new one, and the search still finds the read in the renamed, then compressed, file
            clock.Ahead = TimeSpan.FromDays(1);
            await audit.LookNowAsync(Placed, container, Cancel);
            var day = DateOnly.FromDateTime(DateTime.UtcNow).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
            Assert.Contains($"audit-{day}.log", await ListAsync());
            using (var http = Client(token)) (await http.GetAsync("v1/secret/data/connections/erp/login", Cancel)).EnsureSuccessStatusCode();
            await WaitAsync(async () => (await ListAsync()).Contains("audit.log", StringComparison.Ordinal)
                && (await FileAsync(VaultNodeContainerSpec.AuditFile)).Contains("connections/erp/login", StringComparison.Ordinal), "the server to write a new file");
            await audit.LookNowAsync(Placed, container, Cancel);
            Assert.Contains($"audit-{day}.log.gz", await ListAsync());
            var again = await audit.SearchAsync(Placed, container, new VaultAuditQuery("runner runner-1", From: DateTimeOffset.UtcNow.AddHours(-1)), Cancel);
            Assert.Contains(again.Entries, e => e.Path == entry.Path);

            // a file older than the days kept is removed, one inside them stays
            var old = $"audit-{DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(-8).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}.log.gz";
            var kept = $"audit-{DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime).AddDays(-6).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}.log.gz";
            Assert.Equal(0, (await platform.ExecAsync(container, ["touch", $"{VaultNodeContainerSpec.AuditFolder}/{old}", $"{VaultNodeContainerSpec.AuditFolder}/{kept}"], Cancel)).ExitCode);
            await audit.LookNowAsync(Placed, container, Cancel);
            var left = await ListAsync();
            Assert.DoesNotContain(old, left);
            Assert.Contains(kept, left);
            await audit.Copying;
        }
        listener.Stop();
    }

    private static string Text(StringBuilder received)
    {
        lock (received) return received.ToString();
    }

    // a clock that runs as far ahead of the machine's as a test says, for the reconciler's check of the policy's age
    private sealed class Later : TimeProvider
    {
        public TimeSpan Ahead { get; set; }

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + Ahead;
    }

    [Fact(Timeout = HostTestTimeouts.Docker)]
    public async Task A_cluster_someone_else_initialised_before_its_host_is_refused_with_an_error_and_no_service_gets_a_role_in_it()
    {
        engine.Need();
        var secrets = await StartNodeAsync();

        // a program on the network with no certificate under the suite's root reaches no API of the node, sys/init included
        using (var bare = Client(bare: true))
            await Assert.ThrowsAnyAsync<HttpRequestException>(() => bare.PutAsJsonAsync("v1/sys/init", new { recovery_shares = 1, recovery_threshold = 1 }, Cancel));
        using (var host = Client())
            Assert.False((bool)(await host.GetFromJsonAsync<JsonObject>("v1/sys/init", Cancel))!["initialized"]!);

        // a peer that holds a suite certificate initialises it first, keeps its root token, and lets any reconciler of the zone write rules
        using var intruder = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, "eu", "runner-x"));
        string rootToken;
        using (var http = Client(presented: intruder.ClientContext()))
        {
            using var init = await http.PutAsJsonAsync("v1/sys/init", new { recovery_shares = 1, recovery_threshold = 1 }, Cancel);
            var text = await init.Content.ReadAsStringAsync(Cancel);
            Assert.True(init.IsSuccessStatusCode, text);
            rootToken = (string)JsonNode.Parse(text)!["root_token"]!;
        }
        await WaitAsync(async () => await HealthAsync() == HttpStatusCode.OK, "the node to unseal and become active");
        using (var http = Client(rootToken))
        {
            (await http.PostAsJsonAsync($"v1/sys/auth/{TrustZoneVault.CertificateMount}", new { type = "cert" }, Cancel)).EnsureSuccessStatusCode();
            (await http.PutAsJsonAsync($"v1/sys/policies/acl/{TrustZoneVault.ReconcilerRole}", new { policy = HostVaultSetUp.ReconcilerPolicy }, Cancel)).EnsureSuccessStatusCode();
            (await http.PostAsync($"v1/auth/{TrustZoneVault.CertificateMount}/certs/{TrustZoneVault.ReconcilerRole}",
                JsonContent.Create(HostVaultSetUp.ReconcilerRoleSettings(suite.RootPem, suite.TrustDomain, Zone)), Cancel)).EnsureSuccessStatusCode();
        }

        // the host of the zone's first node finds it initialised, keeps no recovery key, and the signer has no record of a set-up: it refuses it
        var said = new Said();
        var setUp = new HostVaultSetUp(secrets, _ => Client(), (_, _, _) => Task.CompletedTask, (_, _) => Task.FromResult(new DbDataKit.Trust.SealState(false)), log: said);
        Assert.False(await setUp.EnsureAsync(Placed, Cancel));
        Assert.Null(secrets.Recovery(Zone));
        Assert.Contains("someone else initialised it", said.Text);
        Assert.True((await setUp.RefusalAsync(Placed, Cancel))!.Error);

        // the zone's reconciler writes no rule into it, and its link is an error at once
        using (var reconcilerCredential = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Reconciler, Zone, Machine), Machine))
            secrets.StoreCertificate(reconcilerCredential.Certificate.ExportCertificatePem() + "\n" + reconcilerCredential.Issuing.ExportCertificatePem() + "\n",
                reconcilerCredential.KeyPem(), suite.RootPem, SuiteKinds.Reconciler);
        const string policy = "schema: trust-policy/1\nrules:\n  - caller: runner/eu\n    read_secrets: [connections/erp/*]\n";
        HostVaultReconciler Reconciler(DbDataKit.Monitoring.LinkBook links, Func<HostVaultNodeSettings, CancellationToken, Task<HostVaultRefusal?>>? refusal) =>
            new(secrets, (_, _) => Task.FromResult(Part(policy)), (_, certificate, intermediates) => Client(presented: SuiteCredential.ClientContext(certificate, intermediates)),
                links: links, refusal: refusal);
        var links = new DbDataKit.Monitoring.LinkBook();
        Assert.Null(await Reconciler(links, setUp.RefusalAsync).LookAsync(Placed, Cancel, now: true));
        var finding = links.All().Single(l => l.Link == DbDataKit.Monitoring.LinkNames.VaultRules).Evaluate(DateTimeOffset.UtcNow);
        Assert.Equal(DbDataKit.Monitoring.Severity.Error, finding!.Severity);
        Assert.Contains(HostVaultReconciler.RefusedStops, finding.Message);
        Assert.DoesNotContain("dbdatakit-read-runner-eu", await RolesAsync(rootToken));

        // the refusal is what keeps the rules out: a reconciler that does not ask would have given the group a role in the intruder's cluster
        var ungated = await Reconciler(new DbDataKit.Monitoring.LinkBook(), null).LookAsync(Placed, Cancel, now: true);
        Assert.Equal(["dbdatakit-read-runner-eu"], ungated!.Written);
    }

    [Fact(Timeout = HostTestTimeouts.Docker)]
    public async Task A_node_that_lost_its_volume_is_refused_until_a_person_restores_a_snapshot_or_resets_the_cluster()
    {
        engine.Need();
        var (secrets, setUp) = await StartAsync();
        var setUpCluster = secrets.RecoveryRecord(Zone)!.Cluster;
        Assert.NotNull(setUpCluster);
        Assert.Null(await setUp.RefusalAsync(Placed, Cancel));

        // a secret, and a snapshot of the cluster that holds it, taken with a root token from the recovery key
        var token = await RootAsync(secrets);
        byte[] snapshot;
        using (var http = Client(token))
        {
            (await http.PostAsJsonAsync("v1/secret/data/connections/erp/login", new { data = new { password = "erp-pass" } }, Cancel)).EnsureSuccessStatusCode();
            snapshot = await http.GetByteArrayAsync("v1/sys/storage/raft/snapshot", Cancel);
            (await http.PostAsync("v1/auth/token/revoke-self", null, Cancel)).EnsureSuccessStatusCode();
        }

        // the node's volume is lost, and the host makes its node again, empty: the host refuses it as an error and does not initialise it itself
        var container = await LoseVolumeAsync(secrets);
        Assert.False(await setUp.EnsureAsync(Placed, Cancel));
        using (var host = Client())
            Assert.False((bool)(await host.GetFromJsonAsync<JsonObject>("v1/sys/seal-status", Cancel))!["initialized"]!);
        var refused = await setUp.RefusalAsync(Placed, Cancel);
        Assert.True(refused!.Error);
        Assert.Contains("is no longer initialised", refused.Why);

        // a peer that holds a suite certificate initialises it first: another cluster, still refused as an error
        using (var intruder = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Runner, "eu", "runner-x")))
        using (var http = Client(presented: intruder.ClientContext()))
            (await http.PutAsJsonAsync("v1/sys/init", new { recovery_shares = 1, recovery_threshold = 1 }, Cancel)).EnsureSuccessStatusCode();
        await WaitAsync(async () => await HealthAsync() == HttpStatusCode.OK, "the intruder's cluster to become active");
        refused = await setUp.RefusalAsync(Placed, Cancel);
        Assert.True(refused!.Error);
        Assert.Contains($"and the host set up the cluster {setUpCluster}", refused.Why);

        // a person restores the snapshot in the node's container, as docs/vaults.md says: the empty node made again, initialised in the container
        // with the node's certificate, and the snapshot restored with the root token that answers; the cluster comes back with its id and its secret
        container = await LoseVolumeAsync(secrets);
        var bao = new[] { "env", "BAO_ADDR=https://127.0.0.1:8200", $"BAO_TLS_SERVER_NAME={Machine}", $"BAO_CACERT={VaultNodeContainerSpec.RunPath}/authority.pem",
            $"BAO_CLIENT_CERT={VaultNodeContainerSpec.RunPath}/node.pem", $"BAO_CLIENT_KEY={VaultNodeContainerSpec.RunPath}/node.key" };
        var platform = new DockerServiceContainers(engine.Docker!);
        var init = await platform.ExecAsync(container, [.. bao, "bao", "operator", "init", "-recovery-shares=1", "-recovery-threshold=1", "-format=json"], Cancel);
        Assert.True(init.ExitCode == 0, init.Stderr);
        var temporary = (string)JsonNode.Parse(init.Stdout)!["root_token"]!;
        await WaitAsync(async () => await HealthAsync() == HttpStatusCode.OK, "the node initialised in its container to become active");
        var copied = await platform.ExecAsync(container, ["sh", "-c", "cat > /tmp/vault-main.snap"], snapshot, Cancel);
        Assert.True(copied.ExitCode == 0, copied.Stderr);
        var restored = await platform.ExecAsync(container, [.. bao, $"BAO_TOKEN={temporary}", "bao", "operator", "raft", "snapshot", "restore", "-force", "/tmp/vault-main.snap"], Cancel);
        Assert.True(restored.ExitCode == 0, restored.Stderr);
        await WaitAsync(async () => await HealthAsync() == HttpStatusCode.OK, "the restored cluster to become active");
        Assert.Null(await setUp.RefusalAsync(Placed, Cancel));
        token = await RootAsync(secrets);
        using (var http = Client(token))
        {
            Assert.Contains("erp-pass", await http.GetStringAsync("v1/secret/data/connections/erp/login", Cancel));
            (await http.PostAsync("v1/auth/token/revoke-self", null, Cancel)).EnsureSuccessStatusCode();
        }

        // lost again, and a person chooses to start the cluster again with no secrets: the host initialises the empty node as a new cluster
        await LoseVolumeAsync(secrets);
        Assert.True((await setUp.RefusalAsync(Placed, Cancel))!.Error);
        secrets.MarkReset(Zone, true);
        Assert.False((await setUp.RefusalAsync(Placed, Cancel))!.Error);
        Assert.True(await setUp.EnsureAsync(Placed, Cancel));
        var record = secrets.RecoveryRecord(Zone)!;
        Assert.Equal((true, true, false), (record.Configured, record.Reported, record.Reset));
        Assert.NotEqual(setUpCluster, record.Cluster);
        Assert.Null(await setUp.RefusalAsync(Placed, Cancel));
    }

    // removes the node's container and its volume, as when the machine's disk is lost, and starts the node again with the host's same keys; the new
    // container's id
    private async Task<string> LoseVolumeAsync(HostVaultSecrets secrets)
    {
        foreach (var id in await engine.Docker!.ListAsync($"{ServiceContainerSpec.HostLabel}={Prefix}", Cancel)) await engine.Docker.RemoveAsync(id, Cancel);
        await engine.Docker.RemoveVolumeAsync($"{Prefix}-{VaultNodeContainerSpec.Service}", Cancel);
        await StartNodeAsync(secrets);
        return (string)(await engine.Docker.InspectAsync($"{Prefix}-{VaultNodeContainerSpec.Service}", Cancel))["Id"]!;
    }

    // the certificate roles the cluster holds, listed with a root token
    private async Task<string> RolesAsync(string token)
    {
        using var http = Client(token);
        using var listed = await http.SendAsync(new HttpRequestMessage(new HttpMethod("LIST"), $"v1/auth/{TrustZoneVault.CertificateMount}/certs"), Cancel);
        return await listed.Content.ReadAsStringAsync(Cancel);
    }

    // what the set-up wrote, so a step names itself in the assertion
    private sealed class Said : Microsoft.Extensions.Logging.ILogger
    {
        private readonly List<string> lines = [];

        public string Text => string.Join("\n", lines);

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => lines.Add(formatter(state, exception));
    }

    private long sequence;

    // the zone's part of a policy as the signer signs it for the zone's reconciler
    private PublishedPolicy Part(string text, IReadOnlyList<RevokedCertificate>? revoked = null, DateTimeOffset? issued = null)
    {
        var part = PolicyParts.For($"{SuiteKinds.Reconciler}/{Zone}", TrustPolicy.Read(text, TrustPolicy.FileName), revoked ?? [], [], []);
        var signed = PublishedPolicy.Sign(suite.Authority, ++sequence, issued ?? DateTimeOffset.UtcNow, part.Policy, part.Revoked, [], part.Certificates, part.Proxies, $"{SuiteKinds.Reconciler}/{Zone}");
        // verified as a part fetched now would be: the signature, whatever its age
        return PublishedPolicy.Verify(signed, suite.Authority.Root, "the test", DateTimeOffset.UtcNow);
    }

    private static HostVaultNodeSettings Placed => new(HostVaultNodeDockerTests.PinnedImage(), Zone, Machine, Machine, []) { First = true };

    // the zone's one node, started and set up by its host with a node certificate of the test's suite authority
    private async Task<(HostVaultSecrets Secrets, HostVaultSetUp SetUp)> StartAsync()
    {
        var secrets = await StartNodeAsync();
        var setUp = new HostVaultSetUp(secrets, _ => Client(), (_, _, _) => Task.CompletedTask, (_, _) => Task.FromResult(new DbDataKit.Trust.SealState(false)));
        Assert.True(await setUp.EnsureAsync(Placed, Cancel));
        return (secrets, setUp);
    }

    // the zone's one node, started by its host and answering, not initialised; the test's clients call as the host, with the node's certificate;
    // with kept, the host's keys of before, its seal key included
    private async Task<HostVaultSecrets> StartNodeAsync(HostVaultSecrets? kept = null)
    {
        var settings = new HostSettings(DockerApi.DockerSocket, Path.Combine(root, "host"), [new HostedService(SuiteServices.Runner, "unused@sha256:" + new string('0', 64), [])])
        {
            Prefix = Prefix,
            VaultImage = HostVaultNodeDockerTests.PinnedImage(),
        };
        var secrets = kept;
        if (secrets is null)
        {
            using var nodeCredential = suite.Peer(SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Vault, Zone, Machine), Machine);
            var keys = Path.Combine(root, "host", "keys");
            var master = new HostMasterKey(keys);
            master.Ensure();
            secrets = new HostVaultSecrets(keys, master);
            secrets.StoreCertificate(nodeCredential.Certificate.ExportCertificatePem() + "\n" + nodeCredential.Issuing.ExportCertificatePem() + "\n", nodeCredential.KeyPem(), suite.RootPem);
            secrets.StoreSealKey(Zone, RandomNumberGenerator.GetBytes(32));
        }
        asHost = SuiteCredential.ClientContext(secrets.ClientCertificate()!, secrets.ClientIntermediates());
        var node = new HostVaultNode(settings, new HostVaultNodePolicyDockerTests.Networked(new DockerServiceContainers(engine.Docker!), engine.Docker!, Network), secrets, () => (Placed, null));
        Assert.NotNull(await node.EnsureAsync(Cancel));
        var inspected = await engine.Docker!.InspectAsync($"{Prefix}-{VaultNodeContainerSpec.Service}", Cancel);
        address = (string)inspected["NetworkSettings"]!["Networks"]![Network]!["IPAddress"]!;
        await WaitAsync(async () => await HealthAsync() == HttpStatusCode.NotImplemented, "the node to listen, not initialised");
        return secrets;
    }

    // the node's certificate with its issuing certificate, which the test presents when it calls as the host
    private System.Net.Security.SslStreamCertificateContext? asHost;

    // a service's chain over one vault connection of kind openbao to the node, with the service's trust as a joined service holds it
    private Reader Chain(SuiteCredential service)
    {
        var folder = Path.Combine(root, "vaults-" + service.Name.Kind + "-" + service.Name.Instance);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "work.yaml"), $"""
            schema: connection/2
            kind: openbao
            name: work
            endpoint: https://{address}:{HostVaultNodeSettings.ApiPort}
            vault:
              zone: {Zone}
              cache: off
            sign_in:
              method: client_certificate
            """);
        var trust = VaultPeerTrust.Of(service, new SuitePeers(suite.Authority.Root, () => replaced is null ? [suite.Authority.Issuing] : [suite.Authority.Issuing, replaced.Issuing]));
        var vault = new VaultSecretProvider(new VaultConnectionFolder(folder), new VaultProviderOptions { Peer = trust });
        return new Reader(new SecretResolverChain([vault]), vault);
    }

    private sealed record Reader(SecretResolverChain Chain, VaultSecretProvider Vault) : IDisposable
    {
        public void Dispose() => Vault.Dispose();
    }

    private static async Task<string> ReadAsync(SecretResolverChain chain, string reference)
    {
        using var value = await chain.ResolveAsync(SecretRef.Parse(reference), Cancel);
        return value.RevealString();
    }

    private async Task<string> RootAsync(HostVaultSecrets secrets)
    {
        using var http = Client();
        return await VaultRootToken.MakeAsync(http, secrets, Zone, Cancel);
    }

    // a client of the node; it presents the host's certificate unless it is given another, or none with bare
    private HttpClient Client(string? token = null, System.Net.Security.SslStreamCertificateContext? presented = null, bool bare = false)
    {
        var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false };
        if (!bare) handler.SslOptions.ClientCertificateContext = presented ?? asHost;
        handler.SslOptions.RemoteCertificateValidationCallback = (_, certificate, _, _) => SuiteServer(certificate);
        var http = new HttpClient(handler) { BaseAddress = new Uri($"https://{address}:{HostVaultNodeSettings.ApiPort}/"), Timeout = TimeSpan.FromSeconds(30) };
        if (token is not null) http.DefaultRequestHeaders.Add("X-Vault-Token", token);
        return http;
    }

    // the node's certificate chains to the test's suite root through its issuing certificate
    private bool SuiteServer(X509Certificate? certificate)
    {
        if (certificate is null) return false;
        using var chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(suite.Authority.Root);
        chain.ChainPolicy.ExtraStore.Add(suite.Authority.Issuing);
        if (replaced is not null) chain.ChainPolicy.ExtraStore.Add(replaced.Issuing);
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        return chain.Build(new X509Certificate2(certificate));
    }

    private async Task<HttpStatusCode?> HealthAsync()
    {
        using var http = Client();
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
}
