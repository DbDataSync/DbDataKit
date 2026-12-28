using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Monitoring;
using Microsoft.Extensions.Time.Testing;

namespace DbDataKit.Host.Tests;

/// <summary>
/// A zone's OpenBao cluster that someone other than the host of its first node initialised: the host refuses it while the signer has no record that
/// the cluster was set up, the zone's reconciler writes no rule into it and fails its link at once as an error, and a cluster the signer records
/// as set up is used again. The node's listener takes only a caller with a certificate under the suite's root. Against a node that answers as
/// OpenBao does; the Docker test <see cref="VaultServiceSignInDockerTests"/> does the same on a real node.
/// </summary>
public sealed class HostVaultRefusalTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("hvr-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly HostVaultNodeSettings First = new("openbao@sha256:" + new string('0', 64), "work", "n1.example.com", "n1.example.com", []) { First = true };

    private static readonly HostVaultNodeSettings Second = new("openbao@sha256:" + new string('0', 64), "work", "n2.example.com", "n2.example.com", ["n1.example.com"]);

    private HostVaultSecrets Secrets()
    {
        var keys = Path.Combine(root, "keys");
        var master = new HostMasterKey(keys);
        master.Ensure();
        return new HostVaultSecrets(keys, master);
    }

    [Fact]
    public void The_node_s_listener_takes_only_a_caller_with_a_certificate_and_a_release_that_configures_it_otherwise_replaces_its_container()
    {
        var config = OpenBaoNodeConfig.Render(First);
        Assert.Contains("tls_require_and_verify_client_cert = true", config);
        Assert.Contains("tls_client_ca_file = \"/run/dbdatakit-vault/authority.pem\"", config);
        // the configuration is part of the container's fingerprint, so a node running an older one is made again with the new one
        var spec = new VaultNodeContainerSpec("dbdatakit-vault", First.Image, "dbdatakit-vault", "dbdatakit", First);
        Assert.NotEqual(spec.Fingerprint, (spec with { Node = First with { Voter = false } }).Fingerprint);
        Assert.Equal(spec.Fingerprint, new VaultNodeContainerSpec("dbdatakit-vault", First.Image, "dbdatakit-vault", "dbdatakit", First).Fingerprint);
    }

    [Fact]
    public async Task A_cluster_initialised_while_no_host_reports_its_recovery_key_is_refused_with_an_error_and_its_rules_are_not_written()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        var secrets = Secrets();
        var node = new Initialised();
        var asked = 0;
        var recorded = false;
        string? signerCluster = null;
        var setUp = new HostVaultSetUp(secrets, _ => node.Client(), (_, _, _) => Task.CompletedTask, (zone, _) =>
        {
            Assert.Equal("work", zone);
            asked++;
            return Task.FromResult(new DbDataKit.Trust.SealState(recorded, signerCluster));
        }, clock);

        Assert.False(await setUp.EnsureAsync(First, Cancel));
        Assert.Null(secrets.Recovery("work"));
        Assert.Equal(0, node.Inits);
        var refused = await setUp.RefusalAsync(First, Cancel);
        Assert.True(refused!.Error);
        Assert.Contains("initialised by someone other than the host of its first node", refused.Why);

        // the reconciler writes nothing, needs no certificate to say so, and its link is an error at once
        var links = new LinkBook(clock);
        var reconciler = new HostVaultReconciler(secrets, (_, _) => throw new InvalidOperationException("no part is fetched for a refused cluster"),
            (_, _, _) => throw new InvalidOperationException("no node is called for a refused cluster"), clock, links: links, refusal: setUp.RefusalAsync);
        Assert.Null(await reconciler.LookAsync(First, Cancel, now: true));
        var link = links.All().Single(l => l.Link == LinkNames.VaultRules);
        Assert.Equal((First.ApiAddress, LinkFailure.Refused), (link.Peer, link.Reason));
        var finding = link.Evaluate(clock.GetUtcNow());
        Assert.Equal(Severity.Error, finding!.Severity);
        Assert.Contains(HostVaultReconciler.RefusedStops, finding.Message);

        // the host asks again only after a minute; a set-up the signer records of another cluster is still refused as an error
        var before = asked;
        Assert.False(await setUp.EnsureAsync(First, Cancel));
        Assert.Equal(before, asked);
        recorded = true;
        signerCluster = SetUpCluster;
        clock.Advance(HostVaultSetUp.RetryAfter);
        Assert.False(await setUp.EnsureAsync(First, Cancel));
        refused = await setUp.RefusalAsync(First, Cancel);
        Assert.True(refused!.Error);
        Assert.Contains($"holds the cluster {node.Cluster}, and the signer recorded the cluster {SetUpCluster}", refused.Why);

        // once the signer records the set-up of this cluster by another host, the cluster is used and the error goes
        signerCluster = node.Cluster;
        clock.Advance(HostVaultSetUp.RetryAfter);
        Assert.False(await setUp.EnsureAsync(First, Cancel));
        Assert.Null(await setUp.RefusalAsync(First, Cancel));
        // the host holds no reconciler certificate here, so the pass fails for that, as any pass without one does, and no longer as an error
        Assert.Null(await reconciler.LookAsync(First, Cancel, now: true));
        link = links.All().Single(l => l.Link == LinkNames.VaultRules);
        Assert.Equal((LinkFailure.Certificate, (DateTimeOffset?)null), (link.Reason, link.Deadline));
    }

    [Fact]
    public async Task Another_host_of_the_zone_writes_no_rules_until_the_signer_records_the_cluster_as_set_up()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        var secrets = Secrets();
        var setUp = new HostVaultSetUp(secrets, _ => throw new InvalidOperationException("only the first node's host calls its node to set it up"),
            (_, _, _) => Task.CompletedTask, (_, _) => Task.FromResult(new DbDataKit.Trust.SealState(false)), clock);
        Assert.False(await setUp.EnsureAsync(Second, Cancel));
        var refused = await setUp.RefusalAsync(Second, Cancel);
        Assert.False(refused!.Error);
        Assert.Contains("the signer has no record", refused.Why);

        var links = new LinkBook(clock);
        var reconciler = new HostVaultReconciler(secrets, (_, _) => throw new InvalidOperationException("no part is fetched before the set-up"),
            (_, _, _) => throw new InvalidOperationException("no node is called before the set-up"), clock, links: links, refusal: setUp.RefusalAsync);
        Assert.Null(await reconciler.LookAsync(Second, Cancel, now: true));
        var link = links.All().Single(l => l.Link == LinkNames.VaultRules);
        Assert.Equal((LinkFailure.Answer, (DateTimeOffset?)null), (link.Reason, link.Deadline));
        // a set-up still to come is a warning after an hour, never an error
        Assert.Null(link.Evaluate(clock.GetUtcNow()));
        Assert.Equal(Severity.Warning, link.Evaluate(clock.GetUtcNow() + LinkHealth.WarnAfter)!.Severity);

        // a console that cannot be asked is a refusal too: no rule is written while the host cannot tell
        var unasked = new HostVaultSetUp(secrets, _ => throw new InvalidOperationException("not called"), (_, _, _) => Task.CompletedTask,
            (_, _) => throw new DbDataKit.Trust.SuiteTrustException("The console at https://console.example.com:7802 could not be reached.", refused: false), clock);
        Assert.Contains("could not ask whether", (await unasked.RefusalAsync(Second, Cancel))!.Why);
    }

    [Fact]
    public async Task Another_host_of_the_zone_writes_rules_only_while_its_node_holds_the_cluster_the_signer_recorded()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        var secrets = Secrets();
        var node = new Initialised { Cluster = SetUpCluster };
        var state = new DbDataKit.Trust.SealState(true, SetUpCluster);
        var setUp = new HostVaultSetUp(secrets, _ => node.Client(), (_, _, _) => throw new InvalidOperationException("only the first node's host reports a set-up"),
            (_, _) => Task.FromResult(state), clock);
        Assert.Null(await setUp.RefusalAsync(Second, Cancel));

        // every volume of the zone was lost and someone initialised the nodes again: the cluster is not the one the signer recorded
        node.Cluster = "3c422f67-0523-15d7-6530-7272f41dc9ab";
        var refused = await setUp.RefusalAsync(Second, Cancel);
        Assert.True(refused!.Error);
        Assert.Contains($"holds the cluster 3c422f67-0523-15d7-6530-7272f41dc9ab, and the signer recorded the cluster {SetUpCluster}", refused.Why);
        var links = new LinkBook(clock);
        var reconciler = new HostVaultReconciler(secrets, (_, _) => throw new InvalidOperationException("no part is fetched for a refused cluster"),
            (_, _, _) => throw new InvalidOperationException("no node is called for a refused cluster"), clock, links: links, refusal: setUp.RefusalAsync);
        Assert.Null(await reconciler.LookAsync(Second, Cancel, now: true));
        Assert.Equal(Severity.Error, links.All().Single(l => l.Link == LinkNames.VaultRules).Evaluate(clock.GetUtcNow())!.Severity);

        // a node that is not initialised waits to join the cluster, and a sealed node cannot say which it holds: refusals, and no error
        node.Initialized = false;
        Assert.False((await setUp.RefusalAsync(Second, Cancel))!.Error);
        node.Initialized = true;
        node.Sealed = true;
        Assert.False((await setUp.RefusalAsync(Second, Cancel))!.Error);

        // after a person reset the cluster, the first node's host reports the new id and the node that joined it is used again
        node.Sealed = false;
        state = new DbDataKit.Trust.SealState(true, node.Cluster);
        Assert.Null(await setUp.RefusalAsync(Second, Cancel));

        // a set-up the signer recorded before it kept the id cannot be compared, and the cluster is used
        state = new DbDataKit.Trust.SealState(true);
        node.Cluster = "9f1d0c2e-5b7a-4c1e-8d3f-2a6b4e9c7d10";
        Assert.Null(await setUp.RefusalAsync(Second, Cancel));
    }

    [Fact]
    public async Task The_host_that_set_the_cluster_up_uses_it_while_its_node_holds_that_cluster_without_asking_the_signer()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var secrets = Secrets();
        secrets.StoreRecovery("work", RandomNumberGenerator.GetBytes(32), configured: true, reported: true);
        secrets.MarkCluster("work", SetUpCluster);
        var node = new Initialised { Cluster = SetUpCluster };
        var reports = new List<(string, string)>();
        var setUp = new HostVaultSetUp(secrets, _ => node.Client(), (zone, cluster, _) => { reports.Add((zone, cluster)); return Task.CompletedTask; },
            (_, _) => throw new InvalidOperationException("the host that set the cluster up does not ask"));
        Assert.Null(await setUp.RefusalAsync(First, Cancel));
        Assert.False(await setUp.EnsureAsync(First, Cancel));
        Assert.Equal(0, node.Inits);

        // a record written before the host kept the cluster's id takes the id its node answers, and the host reports it to the signer again
        secrets.StoreRecovery("work", RandomNumberGenerator.GetBytes(32), configured: true, reported: true);
        Assert.Null(await setUp.RefusalAsync(First, Cancel));
        Assert.Equal((SetUpCluster, false), (secrets.RecoveryRecord("work")!.Cluster, secrets.RecoveryRecord("work")!.Reported));
        Assert.True(await setUp.EnsureAsync(First, Cancel));
        Assert.Equal([("work", SetUpCluster)], reports);
        Assert.True(secrets.RecoveryRecord("work")!.Reported);
    }

    [Fact]
    public async Task A_node_that_lost_the_cluster_its_host_set_up_is_refused_with_an_error_until_a_snapshot_brings_the_cluster_back()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        var secrets = Secrets();
        secrets.StoreRecovery("work", RandomNumberGenerator.GetBytes(32), configured: true, reported: true);
        secrets.MarkCluster("work", SetUpCluster);
        var node = new Initialised { Initialized = false };
        var setUp = new HostVaultSetUp(secrets, _ => node.Client(), (_, _, _) => Task.CompletedTask,
            (_, _) => throw new InvalidOperationException("the host that set the cluster up does not ask"), clock);

        // the only node lost its volume: the host does not initialise it again by itself, and the zone's reconciler writes nothing, as an error
        Assert.False(await setUp.EnsureAsync(First, Cancel));
        Assert.Equal(0, node.Inits);
        var refused = await setUp.RefusalAsync(First, Cancel);
        Assert.True(refused!.Error);
        Assert.Contains("is no longer initialised: its only node lost its volume", refused.Why);
        Assert.Contains("`dbdatakit vault reset`", refused.Why);
        var links = new LinkBook(clock);
        var reconciler = new HostVaultReconciler(secrets, (_, _) => throw new InvalidOperationException("no part is fetched for a refused cluster"),
            (_, _, _) => throw new InvalidOperationException("no node is called for a refused cluster"), clock, links: links, refusal: setUp.RefusalAsync);
        Assert.Null(await reconciler.LookAsync(First, Cancel, now: true));
        Assert.Equal(Severity.Error, links.All().Single(l => l.Link == LinkNames.VaultRules).Evaluate(clock.GetUtcNow())!.Severity);

        // a node of a zone with peers waits to join its cluster again: a refusal, and no error
        var joining = await setUp.RefusalAsync(First with { Peers = ["n2.example.com", "n3.example.com"] }, Cancel);
        Assert.False(joining!.Error);
        Assert.Contains("waits to join the zone's cluster again", joining.Why);

        // someone initialised the empty node first: another cluster, refused as an error
        node.Initialized = true;
        node.Cluster = "3c422f67-0523-15d7-6530-7272f41dc9ab";
        refused = await setUp.RefusalAsync(First, Cancel);
        Assert.True(refused!.Error);
        Assert.Contains($"holds the cluster 3c422f67-0523-15d7-6530-7272f41dc9ab, and the host set up the cluster {SetUpCluster}", refused.Why);

        // a sealed node cannot say which cluster it holds
        node.Sealed = true;
        Assert.False((await setUp.RefusalAsync(First, Cancel))!.Error);

        // a snapshot of the cluster restored into the node brings the cluster's id back: the host uses it again, and the error goes
        node.Sealed = false;
        node.Cluster = SetUpCluster;
        Assert.Null(await setUp.RefusalAsync(First, Cancel));
        clock.Advance(HostVaultSetUp.RetryAfter);
        Assert.False(await setUp.EnsureAsync(First, Cancel));
        Assert.Equal(0, node.Inits);
    }

    [Fact]
    public async Task A_reset_is_cleared_when_the_node_still_holds_the_cluster_its_host_set_up()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var secrets = Secrets();
        secrets.StoreRecovery("work", RandomNumberGenerator.GetBytes(32), configured: true, reported: true);
        secrets.MarkCluster("work", SetUpCluster);
        secrets.MarkReset("work", true);
        var node = new Initialised { Cluster = SetUpCluster };
        var setUp = new HostVaultSetUp(secrets, _ => node.Client(), (_, _, _) => Task.CompletedTask, (_, _) => Task.FromResult(new DbDataKit.Trust.SealState(true, SetUpCluster)));
        Assert.False(await setUp.EnsureAsync(First, Cancel));
        Assert.Equal(0, node.Inits);
        Assert.Equal(new HostVaultRecovery("work", true, true, SetUpCluster, false), secrets.RecoveryRecord("work"));

        // a reset waiting for a node that is not initialised is a refusal, and no error
        secrets.MarkReset("work", true);
        node.Initialized = false;
        var waiting = await setUp.RefusalAsync(First, Cancel);
        Assert.False(waiting!.Error);
        Assert.Contains("a person asked the host to set the OpenBao cluster of the zone 'work' up again", waiting.Why);
    }

    // the id of the cluster the host set up, as sys/seal-status answers it
    private const string SetUpCluster = "c808c508-ed91-89e5-64f5-1211abd91324";

    // a node that answers sys/seal-status as OpenBao does, initialised by someone else unless told otherwise; any other call is refused
    private sealed class Initialised : HttpMessageHandler
    {
        public int Inits { get; private set; }

        public bool Initialized { get; set; } = true;

        public bool Sealed { get; set; }

        public string Cluster { get; set; } = "9f1d0c2e-5b7a-4c1e-8d3f-2a6b4e9c7d10";

        public HttpClient Client() => new(this, disposeHandler: false) { BaseAddress = new Uri(First.ApiAddress + "/") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath == "/v1/sys/seal-status" && request.Method == HttpMethod.Get)
                return Answer(HttpStatusCode.OK, !Initialized ? """{"type":"static","initialized":false,"sealed":true}"""
                    : Sealed ? """{"type":"static","initialized":true,"sealed":true}"""
                    : $$"""{"type":"static","initialized":true,"sealed":false,"cluster_id":"{{Cluster}}"}""");
            if (request.RequestUri.AbsolutePath == "/v1/sys/init") Inits++;
            return Answer(HttpStatusCode.Forbidden, """{"errors":["permission denied"]}""");
        }

        private static Task<HttpResponseMessage> Answer(HttpStatusCode status, string json) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") });
    }
}
