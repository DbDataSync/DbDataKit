using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using DbDataKit.Config.Yaml;
using DbDataKit.Monitoring;
using Microsoft.Extensions.Time.Testing;

namespace DbDataKit.Host.Tests;

/// <summary>
/// The host's watch of its vault node, against a node that answers as OpenBao does: it signs in with the node's certificate, records the autopilot's
/// state as the link <c>raft</c>, keeps one snapshot a day (the newest fourteen) and their age as the link <c>snapshot</c>, and revokes its sign-in;
/// the <c>vault.backup_directory</c> setting; and the host's links in its answer to the console's health call.
/// </summary>
public sealed class HostVaultWatchTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory("hvw-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static readonly HostVaultNodeSettings First = new("openbao@sha256:" + new string('0', 64), "work", "n1.example.com", "n1.example.com", []) { First = true };

    private HostVaultSecrets Secrets()
    {
        var keys = Path.Combine(root, "keys");
        var master = new HostMasterKey(keys);
        master.Ensure();
        var secrets = new HostVaultSecrets(keys, master);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=n1.example.com", key, HashAlgorithmName.SHA256);
        using var self = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(1));
        secrets.StoreCertificate(self.ExportCertificatePem(), key.ExportPkcs8PrivateKeyPem(), self.ExportCertificatePem());
        return secrets;
    }

    [Fact]
    public void The_host_signs_in_as_its_node_with_the_issuing_certificate_beside_the_node_s_own()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        // root, issuing and node, as the signer issues a node's certificate: OpenBao's sign-in trusts the root alone, so the host sends the issuing one
        var now = DateTimeOffset.UtcNow;
        using var rootKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var rootRequest = new CertificateRequest("CN=root", rootKey, HashAlgorithmName.SHA256);
        rootRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var suiteRoot = rootRequest.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(2));
        using var issuingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var issuingRequest = new CertificateRequest("CN=issuing", issuingKey, HashAlgorithmName.SHA256);
        issuingRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var issuingPublic = issuingRequest.Create(suiteRoot, now.AddMinutes(-5), now.AddDays(1), [1]);
        using var issuing = issuingPublic.CopyWithPrivateKey(issuingKey);
        using var nodeKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var node = new CertificateRequest("CN=n1.example.com", nodeKey, HashAlgorithmName.SHA256).Create(issuing, now.AddMinutes(-5), now.AddHours(12), [2]);
        var keys = Path.Combine(root, "chain-keys");
        var master = new HostMasterKey(keys);
        master.Ensure();
        var secrets = new HostVaultSecrets(keys, master);
        secrets.StoreCertificate(node.ExportCertificatePem() + "\n" + issuing.ExportCertificatePem() + "\n", nodeKey.ExportPkcs8PrivateKeyPem(), suiteRoot.ExportCertificatePem());

        using var presented = secrets.ClientCertificate()!;
        Assert.Equal(node.Thumbprint, presented.Thumbprint);
        var intermediates = secrets.ClientIntermediates();
        Assert.Equal([issuing.Thumbprint], intermediates.Select(c => c.Thumbprint));
        var context = DbDataKit.Trust.SuiteCredential.ClientContext(presented, intermediates);
        Assert.Equal(node.Thumbprint, context.TargetCertificate.Thumbprint);
        Assert.Contains(context.IntermediateCertificates, c => c.Thumbprint == issuing.Thumbprint);
        foreach (var c in intermediates) c.Dispose();
    }

    [Fact]
    public async Task A_set_up_that_failed_because_the_node_did_not_answer_yet_is_tried_again_after_a_minute()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        var tries = 0;
        var setUp = new HostVaultSetUp(Secrets(), _ =>
        {
            tries++;
            throw new HttpRequestException("The SSL connection could not be established: the node's server does not answer yet.");
        }, (_, _, _) => Task.CompletedTask, (_, _) => Task.FromResult(new DbDataKit.Trust.SealState(false)), clock);

        Assert.False(await setUp.EnsureAsync(First, Cancel));
        Assert.Equal(1, tries);
        clock.Advance(HostVaultSetUp.RetryAfter - TimeSpan.FromSeconds(1));
        Assert.False(await setUp.EnsureAsync(First, Cancel));
        Assert.Equal(1, tries);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(await setUp.EnsureAsync(First, Cancel));
        Assert.Equal(2, tries);
    }

    [Fact]
    public async Task A_healthy_cluster_is_a_working_raft_link_and_one_snapshot_a_day_is_kept_with_its_age_as_the_snapshot_link()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        var node = new Node();
        var links = new LinkBook(clock);
        var folder = Path.Combine(root, "snapshots");
        var watch = new HostVaultWatch(Secrets(), (_, certificate) => node.Client(certificate), new HostVaultSnapshots(folder, clock), links, clock);

        await watch.LookAsync(First, Cancel);
        var raft = links.All().Single(l => l.Link == LinkNames.Raft);
        Assert.Equal((First.ApiAddress, (DateTimeOffset?)clock.GetUtcNow(), (DateTimeOffset?)null), (raft.Peer, raft.LastSuccess, raft.FailingSince));
        Assert.True(node.SignedInWithCertificate);
        Assert.Equal(["vault-work-2026-12-01.snap"], Directory.GetFiles(folder).Select(Path.GetFileName));
        Assert.Equal("snapshot bytes", File.ReadAllText(Path.Combine(folder, "vault-work-2026-12-01.snap")));
        Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(Path.Combine(folder, "vault-work-2026-12-01.snap")));
        var snapshot = links.All().Single(l => l.Link == LinkNames.Snapshot);
        Assert.Equal((folder, (DateTimeOffset?)new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.Zero)), (snapshot.Peer, snapshot.Deadline));
        Assert.Equal(1, node.Revoked);

        // within the interval nothing is asked, unless the host asks for a look now (its cluster was just set up); on the same day no second
        // snapshot is taken
        await watch.LookAsync(First, Cancel);
        Assert.Equal(1, node.Revoked);
        await watch.LookAsync(First, Cancel, now: true);
        Assert.Equal(2, node.Revoked);
        clock.Advance(HostVaultWatch.Interval);
        await watch.LookAsync(First, Cancel);
        Assert.Single(Directory.GetFiles(folder));
        Assert.Equal(3, node.Revoked);

        // one day more than it keeps: the folder holds the newest copies
        for (var day = 0; day <= HostDailyCopies.Kept; day++)
        {
            clock.Advance(TimeSpan.FromDays(1));
            await watch.LookAsync(First, Cancel);
        }
        Assert.Equal(HostDailyCopies.Kept, Directory.GetFiles(folder).Length);
        Assert.Equal("vault-work-2026-12-03.snap", Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal).First());

        // with no snapshot for two days, Monitoring raises an error a day before the newest becomes three days old
        Assert.Null(links.All().Single(l => l.Link == LinkNames.Snapshot).Evaluate(clock.GetUtcNow()));
        Assert.Equal(Severity.Error, links.All().Single(l => l.Link == LinkNames.Snapshot).Evaluate(clock.GetUtcNow() + TimeSpan.FromDays(2))!.Severity);
    }

    [Fact]
    public async Task A_cluster_the_autopilot_calls_unhealthy_fails_the_raft_link_naming_the_servers_and_a_refused_sign_in_is_refused()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var node = new Node { Healthy = false };
        var links = new LinkBook();
        await new HostVaultWatch(Secrets(), (_, certificate) => node.Client(certificate), new HostVaultSnapshots(null), links).LookNowAsync(First, Cancel);
        var raft = links.All().Single(l => l.Link == LinkNames.Raft);
        Assert.Equal(LinkFailure.Answer, raft.Reason);
        Assert.Contains("can lose 0 more voters", raft.Message);
        Assert.Contains("n3.example.com (voter, last contact 2m0s)", raft.Message);

        var refused = new Node { RefuseSignIn = true };
        var other = new LinkBook();
        await new HostVaultWatch(Secrets(), (_, certificate) => refused.Client(certificate), new HostVaultSnapshots(null), other).LookNowAsync(First, Cancel);
        Assert.Equal(LinkFailure.Refused, other.All().Single(l => l.Link == LinkNames.Raft).Reason);
        Assert.Equal(0, refused.Revoked);
    }

    [Fact]
    public async Task With_no_folder_the_first_node_s_host_says_no_snapshots_are_kept_and_another_node_s_host_says_nothing()
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the host service runs on Linux");
        var node = new Node();
        var links = new LinkBook();
        await new HostVaultWatch(Secrets(), (_, certificate) => node.Client(certificate), new HostVaultSnapshots(null), links).LookNowAsync(First, Cancel);
        var snapshot = links.All().Single(l => l.Link == LinkNames.Snapshot);
        Assert.Contains("no snapshots of the zone 'work''s OpenBao cluster are kept", snapshot.Message);
        Assert.Contains("vault: {backup_directory: /backup/vault}", snapshot.Message);
        Assert.Equal(0, node.Snapshots);

        var others = new LinkBook();
        await new HostVaultWatch(Secrets(), (_, certificate) => node.Client(certificate), new HostVaultSnapshots(null), others).LookNowAsync(First with { First = false }, Cancel);
        Assert.DoesNotContain(others.All(), l => l.Link == LinkNames.Snapshot);
    }

    [Fact]
    public void The_settings_name_the_snapshots_folder_under_vault_and_the_host_s_container_mounts_it()
    {
        static HostSettings Read(string text) => HostSettingsFile.Read(StrictYamlReader.Read(text, "host.yaml", []), "host.yaml");
        const string services = "schema: host/1\nservices:\n  console:\n    image: sha256:0a0e20d12b84b081fb737fddb92d8d205edce9ac2dc62796d2aab30f03804498\n";
        const string image = "vault:\n  image: openbao@sha256:0a0e20d12b84b081fb737fddb92d8d205edce9ac2dc62796d2aab30f03804498\n";
        Assert.Null(Read(services + image).VaultBackupDirectory);
        var settings = Read(services + image + "  backup_directory: /backup/vault/\n");
        Assert.Equal("/backup/vault", settings.VaultBackupDirectory);
        Assert.Contains("absolute folder", Assert.Throws<HostSettingsException>(() => Read(services + image + "  backup_directory: vault\n")).Message);
        if (!OperatingSystem.IsWindows()) Assert.Contains("/backup/vault:/backup/vault", HostContainerSpec.For(settings, "/srv/conf/host.yaml", "dbdatakit", "img").Binds);
    }

    [Fact]
    public async Task The_host_gives_its_links_to_the_console_s_container_with_its_health_and_to_no_other()
    {
        var links = new LinkBook();
        links.Failed(LinkNames.Raft, First.ApiAddress, LinkFailure.Answer, "not healthy");
        var api = new HostApi(_ => new byte[32])
        {
            Statuses = _ => Task.FromResult<IReadOnlyList<ServiceStatus>>([]),
            Links = () => links.Describe(DateTimeOffset.UtcNow, withMessages: true),
        };
        var console = await api.AnswerAsync("console", """{"api":2,"call":"health"}""", Cancel);
        var link = Assert.Single(console["links"]!.AsArray())!;
        Assert.Equal(("raft", First.ApiAddress, "answer", "not healthy"), ((string?)link["link"], (string?)link["peer"], (string?)link["reason"], (string?)link["message"]));
        var runner = await api.AnswerAsync("runner", """{"api":2,"call":"health"}""", Cancel);
        Assert.Null(runner["links"]);
    }

    // a node as OpenBao answers the calls the watch makes
    private sealed class Node : HttpMessageHandler
    {
        public bool Healthy { get; init; } = true;
        public bool RefuseSignIn { get; init; }
        public bool SignedInWithCertificate { get; private set; }
        public int Revoked { get; private set; }
        public int Snapshots { get; private set; }
        private X509Certificate2? presented;

        public HttpClient Client(X509Certificate2 certificate)
        {
            presented = certificate;
            return new HttpClient(this, disposeHandler: false) { BaseAddress = new Uri(First.ApiAddress + "/") };
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var token = request.Headers.TryGetValues("X-Vault-Token", out var values) ? values.Single() : null;
            if (path == $"/v1/auth/{DbDataKit.Trust.TrustZoneVault.CertificateMount}/login")
            {
                if (RefuseSignIn) return Answer(HttpStatusCode.Forbidden, """{"errors":["permission denied"]}""");
                SignedInWithCertificate = presented?.HasPrivateKey == true;
                return Answer(HttpStatusCode.OK, """{"auth":{"client_token":"s.node"}}""");
            }
            if (token != "s.node") return Answer(HttpStatusCode.Forbidden, """{"errors":["permission denied"]}""");
            switch (path)
            {
                case "/v1/sys/storage/raft/autopilot/state":
                    return Answer(HttpStatusCode.OK, new JsonObject
                    {
                        ["data"] = new JsonObject
                        {
                            ["healthy"] = Healthy,
                            ["failure_tolerance"] = Healthy ? 1 : 0,
                            ["servers"] = new JsonObject
                            {
                                ["n1.example.com"] = new JsonObject { ["name"] = "n1.example.com", ["status"] = "leader", ["healthy"] = true, ["last_contact"] = "0s" },
                                ["n3.example.com"] = new JsonObject { ["name"] = "n3.example.com", ["status"] = "voter", ["healthy"] = Healthy, ["last_contact"] = "2m0s" },
                            },
                        },
                    }.ToJsonString());
                case "/v1/sys/storage/raft/snapshot":
                    Snapshots++;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent("snapshot bytes"u8.ToArray()) });
                case "/v1/auth/token/revoke-self":
                    Revoked++;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NoContent));
                default:
                    return Answer(HttpStatusCode.NotFound, """{"errors":[]}""");
            }
        }

        private static Task<HttpResponseMessage> Answer(HttpStatusCode status, string json) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json") });
    }
}
