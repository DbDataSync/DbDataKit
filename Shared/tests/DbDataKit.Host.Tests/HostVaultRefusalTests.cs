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
        var setUp = new HostVaultSetUp(secrets, _ => node.Client(), (_, _) => Task.CompletedTask, (zone, _) =>
        {
            Assert.Equal("work", zone);
            asked++;
            return Task.FromResult(recorded);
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

        // the host asks again only after a minute; once the signer records the set-up by another host, the cluster is used and the error goes
        var before = asked;
        Assert.False(await setUp.EnsureAsync(First, Cancel));
        Assert.Equal(before, asked);
        recorded = true;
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
            (_, _) => Task.CompletedTask, (_, _) => Task.FromResult(false), clock);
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
        var unasked = new HostVaultSetUp(secrets, _ => throw new InvalidOperationException("not called"), (_, _) => Task.CompletedTask,
            (_, _) => throw new DbDataKit.Trust.SuiteTrustException("The console at https://console.example.com:7802 could not be reached.", refused: false), clock);
        Assert.Contains("could not ask whether", (await unasked.RefusalAsync(Second, Cancel))!.Why);
    }

    [Fact]
    public async Task The_host_that_set_the_cluster_up_and_told_the_signer_uses_it_without_asking()
    {
        var secrets = Secrets();
        secrets.StoreRecovery("work", RandomNumberGenerator.GetBytes(32), configured: true, reported: true);
        var setUp = new HostVaultSetUp(secrets, _ => throw new InvalidOperationException("not called"), (_, _) => Task.CompletedTask,
            (_, _) => throw new InvalidOperationException("the host that set the cluster up does not ask"));
        Assert.Null(await setUp.RefusalAsync(First, Cancel));
    }

    // a node that someone else initialised: sys/init answers that it is, and any other call is refused
    private sealed class Initialised : HttpMessageHandler
    {
        public int Inits { get; private set; }

        public HttpClient Client() => new(this, disposeHandler: false) { BaseAddress = new Uri(First.ApiAddress + "/") };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri!.AbsolutePath == "/v1/sys/init" && request.Method == HttpMethod.Get)
                return Answer(HttpStatusCode.OK, """{"initialized":true}""");
            if (request.RequestUri.AbsolutePath == "/v1/sys/init") Inits++;
            return Answer(HttpStatusCode.Forbidden, """{"errors":["permission denied"]}""");
        }

        private static Task<HttpResponseMessage> Answer(HttpStatusCode status, string json) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") });
    }
}
