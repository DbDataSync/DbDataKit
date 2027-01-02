using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using DbDataKit.Trust;

namespace DbDataKit.Host.Tests;

/// <summary>
/// A zone's seal key reaches each host of its cluster sealed for that host alone: the signer makes it for the first node's host, and a host that keeps
/// it gives it to the others through the console, checking each request itself, so the console carries only sealed keys.
/// </summary>
public sealed class HostVaultSealKeyTests : IDisposable
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private const string Policy = "schema: trust-policy/1\nzones:\n  - name: work\n    groups: [runner/eu]\n    secrets: [db/*]\n    vault:\n      nodes: [{machine: m1.example.com}, {machine: m2.example.com, voter: false}]\n";
    private readonly string root = Directory.CreateTempSubdirectory("host-seal-").FullName;
    private readonly SuiteRoot suiteRoot = SuiteRoot.Create("seal-test", Now.AddDays(-1), LocalSuiteIssuer.TestDomain);
    private readonly SuiteAuthority authority;
    private readonly SealConsole console = new();

    public HostVaultSealKeyTests() => authority = suiteRoot.MakeAuthority(Now.AddDays(-1));

    public void Dispose()
    {
        authority.Dispose();
        suiteRoot.Dispose();
        Directory.Delete(root, recursive: true);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_first_node_s_host_gets_the_key_from_the_signer_and_gives_it_to_a_host_that_asks_and_to_no_host_outside_the_zone()
    {
        var hosts = new[] { ("h-1", "m1.example.com"), ("h-2", "m2.example.com"), ("h-9", "m9.example.com") }.Select(h => Certificate(h.Item1, h.Item2)).ToArray();
        var issued = hosts.Select(h => new IssuedCertificate(h.Certificate.SerialNumber, SuiteKinds.Host, null, DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(h.Certificate))).ToList();
        var first = await HostAsync(hosts[0], issued);
        var second = await HostAsync(hosts[1], issued);
        var outside = await HostAsync(hosts[2], issued);
        var node = new HostVaultNodeSettings("image", "work", "m1.example.com", "m1.example.com", ["m2.example.com"]);

        Assert.True(await first.Seal.EnsureAsync(node, CancellationToken.None));
        Assert.Equal(console.Made, first.Secrets.SealKey("work"));
        Assert.False(await first.Seal.EnsureAsync(node, CancellationToken.None));

        // the second node's request waits until a host of the cluster answers it
        var secondNode = node with { Node = "m2.example.com", Address = "m2.example.com", Peers = ["m1.example.com"] };
        Assert.False(await second.Seal.EnsureAsync(secondNode, CancellationToken.None));
        Assert.Null(second.Secrets.SealZone());
        // a host outside the zone asks too (a console that queued it), and a request whose key the console swapped is not signed by its host
        await outside.Seal.EnsureAsync(secondNode with { Node = "m9.example.com" }, CancellationToken.None);
        console.Swapped = true;
        await second.Seal.EnsureAsync(secondNode, CancellationToken.None);
        Assert.Equal(0, await first.Seal.GiveAsync(node, CancellationToken.None));
        console.Swapped = false;

        Assert.False(await second.Seal.EnsureAsync(secondNode, CancellationToken.None));
        Assert.Equal(1, await first.Seal.GiveAsync(node, CancellationToken.None));
        Assert.True(await second.Seal.EnsureAsync(secondNode, CancellationToken.None));
        Assert.Equal(console.Made, second.Secrets.SealKey("work"));
        Assert.Null(outside.Secrets.SealZone());
        // the console carried only sealed keys
        Assert.DoesNotContain(Convert.ToBase64String(console.Made), console.Carried);
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_host_that_joined_under_another_machine_s_name_gets_no_seal_key()
    {
        // the signer writes the machine its join token named into a host's certificate: a host whose token was made for m9 and that states m2, a
        // node of the zone, holds a certificate for m9 (or one that names m2 beside m9, which no signer issues), and asks for m2's key
        var keeper = Certificate("h-1", "m1.example.com");
        var claimed = Certificate("h-9", "m9.example.com");
        var both = Certificate("h-8", "m2.example.com", "m9.example.com");
        var issued = new[] { keeper, claimed, both }.Select(h => new IssuedCertificate(h.Certificate.SerialNumber, SuiteKinds.Host, null, DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(h.Certificate))).ToList();
        var first = await HostAsync(keeper, issued);
        var node = new HostVaultNodeSettings("image", "work", "m1.example.com", "m1.example.com", ["m2.example.com"]);
        Assert.True(await first.Seal.EnsureAsync(node, CancellationToken.None));
        var asM2 = node with { Node = "m2.example.com", Address = "m2.example.com", Peers = ["m1.example.com"] };

        var attacker = await HostAsync(claimed, issued);
        Assert.False(await attacker.Seal.EnsureAsync(asM2, CancellationToken.None));
        var named = await HostAsync(both, issued);
        Assert.False(await named.Seal.EnsureAsync(asM2, CancellationToken.None));

        // the host that keeps the key answers neither request, and neither host gets the key
        Assert.Equal(0, await first.Seal.GiveAsync(node, CancellationToken.None));
        Assert.False(await attacker.Seal.EnsureAsync(asM2, CancellationToken.None));
        Assert.False(await named.Seal.EnsureAsync(asM2, CancellationToken.None));
        Assert.Null(attacker.Secrets.SealZone());
        Assert.Null(named.Secrets.SealZone());
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_host_answers_no_seal_key_request_signed_longer_ago_than_a_request_waits()
    {
        var hosts = new[] { ("h-1", "m1.example.com"), ("h-2", "m2.example.com") }.Select(h => Certificate(h.Item1, h.Item2)).ToArray();
        var issued = hosts.Select(h => new IssuedCertificate(h.Certificate.SerialNumber, SuiteKinds.Host, null, DbDataKit.Hosting.Certificates.CertificateFingerprint.Of(h.Certificate))).ToList();
        // the host that keeps the key looks at the waiting request later than a request waits: the console kept it, or carried it again
        var later = new Microsoft.Extensions.Time.Testing.FakeTimeProvider(Now + VaultSealRequest.Waits + SuiteClock.Tolerance + TimeSpan.FromMinutes(1));
        var first = await HostAsync(hosts[0], issued, later);
        var second = await HostAsync(hosts[1], issued);
        var node = new HostVaultNodeSettings("image", "work", "m1.example.com", "m1.example.com", ["m2.example.com"]);
        Assert.True(await first.Seal.EnsureAsync(node, CancellationToken.None));
        var secondNode = node with { Node = "m2.example.com", Address = "m2.example.com", Peers = ["m1.example.com"] };
        Assert.False(await second.Seal.EnsureAsync(secondNode, CancellationToken.None));

        Assert.Equal(0, await first.Seal.GiveAsync(node, CancellationToken.None));
        Assert.False(await second.Seal.EnsureAsync(secondNode, CancellationToken.None));
        Assert.Null(second.Secrets.SealZone());
    }

    private (X509Certificate2 Certificate, ECDsa Key, string Id) Certificate(string id, params string[] machines)
    {
        var key = SuiteCredential.NewKey();
        return (authority.Issue(SuiteCredential.Request(key), SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Host, null, id), machines, [], Now), key, id);
    }

    private async Task<(HostVaultSealKey Seal, HostVaultSecrets Secrets)> HostAsync((X509Certificate2 Certificate, ECDsa Key, string Id) host, List<IssuedCertificate> issued,
        TimeProvider? clock = null)
    {
        var folder = new SuiteTrustFolder(Path.Combine(root, host.Id, "trust"), new FileSuiteKeys(Path.Combine(root, host.Id, "key.pem")));
        await folder.KeepAsync(host.Key, host.Certificate, authority.Issuing, authority.Root);
        folder.KeepPolicy(PublishedPolicy.Sign(authority, 1, Now, TrustPolicy.Read(Policy, "trust-policy.yaml"), [], null, issued), "the test");
        var keeper = new SuiteTrustKeeper(folder, () => new Uri("https://console:7802"), _ => console.For(host.Certificate));
        var master = new HostMasterKey(Path.Combine(root, host.Id, "keys"));
        master.Ensure();
        var secrets = new HostVaultSecrets(Path.Combine(root, host.Id, "keys"), master);
        return (new HostVaultSealKey(secrets, keeper, folder, clock), secrets);
    }

    // the console's three seal calls, with the signer making the key for m1's host; each caller is the host whose certificate its handler presents
    private sealed class SealConsole
    {
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
        private readonly Dictionary<string, (string Id, string Certificate, string Request, PeerProof Proof, WrappedSealKey? Wrapped)> waiting = [];

        public byte[] Made { get; } = RandomNumberGenerator.GetBytes(VaultSealKey.Length);

        public bool Swapped { get; set; }

        public List<string> Carried { get; } = [];

        public HttpMessageHandler For(X509Certificate2 caller) => new Caller(this, caller);

        private object Answer(string path, X509Certificate2 caller, TrustCall call)
        {
            var who = Convert.ToBase64String(caller.RawData);
            if (path == TrustPaths.Seal)
            {
                var request = VaultSealRequest.Read(call.Request);
                if (SuiteCertificates.AddressesOf(caller).First() == "m1.example.com")
                {
                    using var recipient = VaultSealKey.ReadRequest(request.Key);
                    return new SealAnswer(VaultSealKey.Wrap(Made, "work", recipient), false);
                }
                if (waiting.TryGetValue(who, out var held) && held.Wrapped is { } wrapped) return new SealAnswer(wrapped, false);
                var text = call.Request!;
                if (Swapped)
                {
                    using var mine = VaultSealKey.NewRequestKey();
                    text = (request with { Key = Convert.ToBase64String(mine.ExportSubjectPublicKeyInfo()) }).Text();
                }
                waiting[who] = (Guid.NewGuid().ToString("N"), who, text, call.Proof!, null);
                return new SealAnswer(null, true);
            }
            if (path == TrustPaths.SealWaiting)
                return new SealWaiting([.. waiting.Where(w => w.Key != who && w.Value.Wrapped is null).Select(w => new SealAsked(w.Value.Id, w.Value.Certificate, w.Value.Request, w.Value.Proof))]);
            var given = JsonSerializer.Deserialize<SealGiven>(call.Request!, Json)!;
            var entry = waiting.Single(w => w.Value.Id == given.Id);
            waiting[entry.Key] = entry.Value with { Wrapped = given.Wrapped };
            return new SealWaiting([]);
        }

        private sealed class Caller(SealConsole console, X509Certificate2 caller) : HttpMessageHandler
        {
            protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                var body = await request.Content!.ReadAsStringAsync(cancellationToken);
                console.Carried.Add(body);
                var call = JsonSerializer.Deserialize<TrustCall>(body, Json)!;
                var answer = console.Answer(request.RequestUri!.AbsolutePath, caller, call);
                console.Carried.Add(JsonSerializer.Serialize(answer, answer.GetType(), Json));
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(answer, answer.GetType()) };
            }
        }
    }
}
