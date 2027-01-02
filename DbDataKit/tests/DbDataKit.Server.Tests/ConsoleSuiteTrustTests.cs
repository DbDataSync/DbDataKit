using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using DbDataKit.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The console's suite authority on its own state: a Runner and a Gateway it issued accept each other's certificates, a forgotten instance is refused by
/// its peers and cannot renew, a renewal needs the proof of the current key, and the policy is signed again each hour with the same number. A proxy that
/// joins is published with the policy under the name the console lists it, with its Flight listener, and its join publishes the policy again.
/// </summary>
public sealed class ConsoleSuiteTrustTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-trust-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly FakeTimeProvider clock = new(DateTimeOffset.UtcNow);
    private WebApplication app = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ConsoleSuiteTrust Trust => app.Services.GetRequiredService<ConsoleSuiteTrust>();

    public async ValueTask InitializeAsync()
    {
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { },
            webRoot: Path.Combine(directory, "none"), configure: services => services.AddSingleton<TimeProvider>(clock));
        await Trust.EnsureAsync(Ct);
    }

    public async ValueTask DisposeAsync()
    {
        await app.DisposeAsync();
        TestFolders.Delete(directory);
    }

    private sealed class MemoryKeys : ISuiteKeyStore
    {
        private string? _pem;
        public Task<string?> ReadAsync(CancellationToken ct) => Task.FromResult(_pem);
        public Task WriteAsync(string pem, CancellationToken ct) { _pem = pem; return Task.CompletedTask; }
    }

    // a peer as a join makes it: a key of its own, the certificate the console issues for its request, kept in a trust folder of its own
    private async Task<(SuiteTrustFolder Folder, SuiteCredential Credential)> JoinAsync(string kind, string group, string instance)
    {
        var folder = new SuiteTrustFolder(Path.Combine(directory, "peers", instance), new MemoryKeys(), clock);
        var key = SuiteCredential.NewKey();
        var issued = await TestJoins.IssueByTokenAsync(app.Services.GetRequiredService<ConsoleJoins>(), Trust, key, instance + ".example.com", instance, kind, group,
            DbDataKit.Web.Trust.ServerRole.Admin, Ct);
        await folder.KeepIssuedAsync(key, issued, "from the join", new Uri("https://console.example.com:7802"), Ct);
        return (folder, (await folder.CredentialAsync(Ct))!);
    }

    [Fact]
    public async Task A_joined_proxy_is_published_with_the_policy_and_its_join_publishes_the_policy_again()
    {
        var (runnerFolder, _) = await JoinAsync(SuiteKinds.Runner, "eu", "runner-1");
        var before = await Trust.PublishAsync(null, Ct);
        Assert.Empty(runnerFolder.KeepPolicy(before, "pushed").Proxies);
        // the signer issued the proxy its certificate at its join; the policy lists only a proxy it did
        await JoinAsync(SuiteKinds.Proxy, "windows", "proxy-x32-1");

        var changed = 0;
        Trust.Changed += () => changed++;
        var registry = app.Services.GetRequiredService<DbDataKit.Web.Trust.InstanceRegistry>();
        registry.Add(new DbDataKit.Web.Trust.JoinedServer("proxy-x32-1", "winsrv01-x32", "proxy-x32", new Uri("https://winsrv01.example.com:7885/"), "", [], DbDataKit.Web.Trust.ServerRole.Admin,
            "windows", "token-1", "user-7", clock.GetUtcNow()) { TrustDomain = DbDataKit.Trust.LocalSuiteIssuer.TestDomain, Listeners = new Dictionary<string, string[]> { [JoinedProxy.FlightListenSetting] = ["https://0.0.0.0:7886"] } });
        // a Runner that joins is not a proxy: it is not published by its listing
        registry.Add(new DbDataKit.Web.Trust.JoinedServer("runner-1", "night", "runner", new Uri("https://night.example.com:7840/"), "", [], DbDataKit.Web.Trust.ServerRole.Admin,
            "eu", "token-2", "user-7", clock.GetUtcNow()) { TrustDomain = DbDataKit.Trust.LocalSuiteIssuer.TestDomain });
        Assert.Equal(1, changed);

        var policy = runnerFolder.KeepPolicy(await Trust.PublishAsync(null, Ct), "pushed");
        Assert.True(policy.Sequence > PublishedPolicy.Verify(before, runnerFolder.Root()!, "before", clock.GetUtcNow()).Sequence);
        Assert.Equal([new JoinedProxy("winsrv01-x32", "proxy-x32-1", "windows", new Uri("https://winsrv01.example.com:7886"))], policy.Proxies);
    }

    [Fact]
    public async Task A_Runner_and_a_Gateway_accept_each_other_and_a_forgotten_one_is_refused_by_both_and_cannot_renew()
    {
        var (runnerFolder, runner) = await JoinAsync(SuiteKinds.Runner, "eu", "runner-1");
        var (gatewayFolder, gateway) = await JoinAsync(SuiteKinds.Gateway, "main", "gateway-1");
        // both hold the policy published once both had joined, which lists both certificates
        var policy = await Trust.PublishAsync(null, Ct);
        runnerFolder.KeepPolicy(policy, "pushed");
        gatewayFolder.KeepPolicy(policy, "pushed");
        Assert.True(runnerFolder.Peers()!.CheckCaller(gateway.Certificate).Ok);
        Assert.True(gatewayFolder.Peers()!.CheckCaller(runner.Certificate).Ok);

        // a renewal carries the proof of the current key; without it, or with another peer's key, it is refused
        var request = Convert.ToBase64String(SuiteCredential.Request(SuiteCredential.NewKey()));
        Assert.Contains("carries no proof", (await Assert.ThrowsAsync<SuiteTrustRefusedException>(() => Trust.RenewAsync(gateway.Certificate, request, null, null, Ct))).Message);
        Assert.Contains("not signed with the key",
            (await Assert.ThrowsAsync<SuiteTrustRefusedException>(() => Trust.RenewAsync(gateway.Certificate, request, null, runner.Prove(ProofCalls.Renew, request, clock.GetUtcNow()), Ct))).Message);
        var renewed = await Trust.RenewAsync(gateway.Certificate, request, null, gateway.Prove(ProofCalls.Renew, request, clock.GetUtcNow()), Ct);
        Assert.NotNull(renewed.Certificate);

        // the Gateway is forgotten: its certificates are revoked, the next policy says so, the Runner refuses it, and it cannot renew
        Assert.True(await Trust.RevokeAsync("gateway-1", Ct) >= 1);
        policy = await Trust.PublishAsync(null, Ct);
        runnerFolder.KeepPolicy(policy, "pushed");
        gatewayFolder.KeepPolicy(policy, "pushed");
        Assert.Contains("revoked", runnerFolder.Peers()!.CheckCaller(gateway.Certificate).Problem);
        using var again = X509CertificateLoader.LoadCertificate(Convert.FromBase64String(renewed.Certificate!));
        Assert.False(runnerFolder.Peers()!.CheckCaller(again).Ok);
        var refused = await Assert.ThrowsAsync<SuiteTrustRefusedException>(() => Trust.RenewAsync(gateway.Certificate, request, null, gateway.Prove(ProofCalls.Renew, request, clock.GetUtcNow()), Ct));
        Assert.Contains("was revoked", refused.Message);
        // the Runner, still current, is accepted by the policy the Gateway holds
        Assert.True(gatewayFolder.Peers()!.Check(runner.Certificate).Ok);
    }

    [Fact]
    public async Task A_certificate_that_copies_a_listed_serial_kind_and_group_with_another_key_is_refused_by_the_console()
    {
        var (_, runner) = await JoinAsync(SuiteKinds.Runner, "eu", "runner-1");
        await Trust.PublishAsync(null, Ct);
        Assert.NotNull((await Trust.PolicyAsync(runner.Certificate, null, Ct)).Policy);

        // made with a key outside the signer: the same name and serial, so only its fingerprint tells it from the listed one
        using var key = SuiteCredential.NewKey();
        var request = new CertificateRequest(new X500DistinguishedName("CN=runner runner-1"), key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddUri(new Uri(runner.Name.ToString()));
        request.CertificateExtensions.Add(names.Build());
        using var copied = request.Create(new X500DistinguishedName("CN=copied issuer"), X509SignatureGenerator.CreateForECDsa(key), clock.GetUtcNow().AddMinutes(-5),
            clock.GetUtcNow().AddDays(30), runner.Certificate.GetSerialNumber().Reverse().ToArray());
        Assert.Equal(runner.Certificate.SerialNumber, copied.SerialNumber);
        Assert.Contains("not issued by this suite's signer", (await Assert.ThrowsAsync<SuiteTrustRefusedException>(() => Trust.PolicyAsync(copied, null, Ct))).Message);
    }

    [Fact]
    public async Task A_server_s_fetch_gets_its_group_s_part_and_the_console_keeps_its_last_fetch_after_the_server_stops_reporting()
    {
        var registry = app.Services.GetRequiredService<DbDataKit.Web.Trust.InstanceRegistry>();
        registry.Add(new DbDataKit.Web.Trust.JoinedServer("runner-1", "night", "runner", new Uri("https://night.example.com:7840/"), "", [], DbDataKit.Web.Trust.ServerRole.Admin,
            "eu", "token-2", "user-7", clock.GetUtcNow()) { TrustDomain = DbDataKit.Trust.LocalSuiteIssuer.TestDomain });
        var (runnerFolder, runner) = await JoinAsync(SuiteKinds.Runner, "eu", "runner-1");
        await JoinAsync(SuiteKinds.Gateway, "dmz", "gateway-9");
        File.WriteAllText(Trust.PolicyPath, "schema: trust-policy/1\ngroups:\n  runner/eu:\n    stale_days: 3\nzones:\n  - name: work\n    groups: [runner/eu]\n    secrets: [db/*]\n    vault: {nodes: [{machine: w1}]}\n" +
            "  - name: dmz\n    groups: [gateway/dmz]\n    secrets: [web/*]\n    vault:\n      nodes: [{machine: m1}]\n");

        // the Runner fetches: it gets the part of runner/eu, which names nothing of the zone dmz
        var fetched = (await Trust.PolicyAsync(runner.Certificate, null, Ct)).Policy!;
        var part = runnerFolder.KeepPolicy(fetched, "fetched");
        Assert.Equal("runner/eu", part.For);
        Assert.Equal(["work"], part.Policy.Zones.Select(z => z.Name));
        Assert.DoesNotContain(part.Certificates, c => c.Group == "dmz");
        Assert.Equal(clock.GetUtcNow() + TimeSpan.FromDays(3), part.ExpiresAt);

        // the console records the fetch on its own side, with the part's deadline, in a file that outlives its process
        var links = app.Services.GetRequiredService<DbDataKit.Monitoring.LinkBook>();
        var link = Assert.Single(links.All(), l => l.Link == DbDataKit.Monitoring.LinkNames.Policy && l.Peer == "night (https://night.example.com:7840)");
        Assert.Equal((clock.GetUtcNow(), part.ExpiresAt), (link.LastSuccess, link.Deadline));
        var kept = Assert.Single(DbDataKit.Monitoring.LinkBook.ReadFile(Path.Combine(app.Services.GetRequiredService<ConsoleSettings>().Volume, DbDataKit.Monitoring.LinkBook.FileName)), l => l.Peer == link.Peer);
        Assert.Equal(link.LastSuccess, kept.LastSuccess);

        // the Runner stops reporting: two and a half days on, Monitoring shows its last fetch as an error before its policy runs out
        clock.Advance(TimeSpan.FromDays(2.5));
        var finding = links.All().Single(l => l.Peer == link.Peer).Evaluate(clock.GetUtcNow())!;
        Assert.Equal(DbDataKit.Monitoring.Severity.Error, finding.Severity);
        Assert.Contains("secret reads, source reads and calls from peers stop at", finding.Message);
    }

    [Fact]
    public async Task The_signer_link_is_ok_while_the_management_key_is_renewed_and_an_error_once_a_renewal_was_missed()
    {
        await Trust.IdentityAsync(Ct);
        var links = app.Services.GetRequiredService<DbDataKit.Monitoring.LinkBook>();
        var link = Assert.Single(links.All(), l => l.Link == DbDataKit.Monitoring.LinkNames.Signer);
        // the key lasts an hour, always within a day of its end: the link is no error while the key is renewed after 40 minutes
        Assert.Null(link.Evaluate(clock.GetUtcNow()));
        Assert.Null(link.Evaluate(clock.GetUtcNow() + ManagementKey.RenewAfter - TimeSpan.FromMinutes(1)));
        var missed = link.Evaluate(clock.GetUtcNow() + ManagementKey.RenewAfter + TimeSpan.FromMinutes(1))!;
        Assert.Equal(DbDataKit.Monitoring.Severity.Error, missed.Severity);
    }

    [Fact]
    public async Task An_unchanged_policy_is_signed_again_each_hour_with_the_same_number_and_a_new_issue_time()
    {
        var root = (await Trust.StatusAsync(Ct)).Root;
        using var rootCertificate = X509Certificate2.CreateFromPem(Trust.RootPem);
        var first = PublishedPolicy.Verify(await Trust.PublishAsync(null, Ct), rootCertificate, "first", clock.GetUtcNow());
        clock.Advance(PublishedPolicy.UpdateEvery);
        var second = PublishedPolicy.Verify(await Trust.PublishAsync(null, Ct), rootCertificate, "second", clock.GetUtcNow());

        Assert.Equal(first.Sequence, second.Sequence);
        Assert.Equal(first.Issued + PublishedPolicy.UpdateEvery, second.Issued);
        Assert.Equal(second.Issued + PublishedPolicy.UpdateEvery, second.NextUpdate);
        Assert.Equal(second.Issued + TimeSpan.FromDays(TrustPolicy.DefaultStaleDays), second.ExpiresAt);
        Assert.Equal(root, rootCertificate.GetCertHashString(System.Security.Cryptography.HashAlgorithmName.SHA256).ToLowerInvariant());

        // a change to the policy file raises the number
        File.WriteAllText(Trust.PolicyPath, "schema: trust-policy/1\nstale_days: 3\n");
        var third = PublishedPolicy.Verify(await Trust.PublishAsync(null, Ct), rootCertificate, "third", clock.GetUtcNow());
        Assert.True(third.Sequence > second.Sequence);
        Assert.Equal(third.Issued + TimeSpan.FromDays(3), third.ExpiresAt);
    }

    [Fact]
    public async Task Publishes_asked_for_at_once_on_a_new_console_all_succeed_with_one_number()
    {
        using var rootCertificate = X509Certificate2.CreateFromPem(Trust.RootPem);
        var published = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => Trust.PublishAsync(null, Ct))));
        var sequences = published.Select(p => PublishedPolicy.Verify(p, rootCertificate, "at once", clock.GetUtcNow()).Sequence).Distinct();
        Assert.Single(sequences);
    }
}
