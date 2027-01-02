using System.Security.Cryptography.X509Certificates;
using DbDataKit.Hosting.Startup;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;

namespace DbDataKit.Host.Tests;

/// <summary>
/// The host of the console's machine joins its own console with nothing typed: it has the console make a machine's token that names no service, joins
/// at the console's listener for peers on the machine's loopback address under the machine's name, keeps its suite certificate and the policy, and
/// learns from that policy the vault node it runs.
/// </summary>
public sealed class ConsoleMachineJoinTests : IDisposable
{
    private const string Image = "quay.io/openbao/openbao@sha256:6e7c059d654591ae0bc342e9d86d7f8e8c63ecc3353d1b7ea9087da302969908";
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;
    private readonly string root = Directory.CreateTempSubdirectory("host-own-join-").FullName;
    private readonly SuiteRoot suiteRoot = SuiteRoot.Create("console-test", Now.AddDays(-1), LocalSuiteIssuer.TestDomain);
    private readonly SuiteAuthority authority;

    public ConsoleMachineJoinTests() => authority = suiteRoot.MakeAuthority(Now.AddDays(-1));

    public void Dispose()
    {
        authority.Dispose();
        suiteRoot.Dispose();
        Directory.Delete(root, recursive: true);
    }

    private HostSettings Settings() =>
        new("fake", root, [new HostedService(SuiteServices.Console, "console@sha256:" + new string('1', 64), [7800, 7802])]) { VaultImage = Image };

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_host_joins_its_own_console_once_and_learns_its_vault_node_from_the_policy_it_was_given()
    {
        var settings = Settings();
        var platform = new Exec($$$"""{"data":{"token":"k7d2mq4x5vbn6r3ta2wq4zj7pa","suite_root":"{{{Thumbprints.Format(authority.Fingerprint)}}}","console":"https://console:7802"}}""");
        var policy = TrustPolicy.Read("""
            schema: trust-policy/1
            zones:
              - name: work
                groups: [runner/eu]
                vault:
                  nodes:
                    - machine: console-1.example.com
            """, "trust-policy.yaml");
        var joins = new List<(Uri Console, string Machine, string Token)>();
        var join = new ConsoleMachineJoin(settings, platform, ConsoleSigningKey.Generate, "console-1.example.com", (console, thumbprint, token, machine, _, request, _) =>
        {
            joins.Add((console, machine, token));
            Assert.Equal(authority.Fingerprint, thumbprint);
            using var certificate = authority.Issue(request, SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Host, null, "h-1"), [machine], Now);
            return Task.FromResult(new HostJoinAnswer("console-test", "console", machine, [], new SuiteIssued(Convert.ToBase64String(certificate.RawData),
                Convert.ToBase64String(authority.Issuing.RawData), Convert.ToBase64String(authority.Root.RawData), PublishedPolicy.Sign(authority, 1, Now, policy, [], null))));
        });

        Assert.True(await join.EnsureAsync("console-container", CancellationToken.None));

        // the console's own command made a token for this machine naming no service, and the host joined under that name on the machine's loopback address
        Assert.Equal(["dbdatakit-console", "setup", "invite", "host", "--machine", "console-1.example.com", "--vault-node", "--url", "https://console:7800", "--minutes", "15", "--format", "json"], platform.Commands.Single());
        Assert.Equal((new Uri("https://127.0.0.1:7802"), "console-1.example.com", "k7d2mq4x5vbn6r3ta2wq4zj7pa"), joins.Single());
        var folder = settings.SuiteTrust();
        Assert.Equal(new Uri("https://127.0.0.1:7802"), folder.Console());
        using (var held = folder.Certificate()) Assert.Equal("spiffe://suite.test/host/h-1", SuiteCertificates.NameOf(held!)!.ToString());

        // a host that holds its certificate asks nothing again
        Assert.True(await join.EnsureAsync("console-container", CancellationToken.None));
        Assert.Single(platform.Commands);

        // the policy the console's setup wrote names the console's machine, under the name the host joined with, as the zone's node
        var (node, why) = new HostVaultPlace(settings, folder).Current();
        Assert.Null(why);
        Assert.Equal(("work", "console-1.example.com", Image), (node!.Zone, node.Node, node.Image));
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task The_host_asks_the_console_for_its_vault_node_s_certificate_once_and_again_for_another_node()
    {
        var settings = Settings();
        var platform = new Exec($$$"""{"data":{"token":"k7d2mq4x5vbn6r3ta2wq4zj7pa","suite_root":"{{{Thumbprints.Format(authority.Fingerprint)}}}","console":"https://console:7802"}}""");
        var policy = TrustPolicy.Read("schema: trust-policy/1\nvault: {nodes: [{machine: console-1.example.com}]}\n", "trust-policy.yaml");
        await new ConsoleMachineJoin(settings, platform, ConsoleSigningKey.Generate, "console-1.example.com", (_, _, _, machine, _, request, _) =>
        {
            using var certificate = authority.Issue(request, SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Host, null, "h-1"), [machine], Now);
            return Task.FromResult(new HostJoinAnswer("console-test", "console", machine, [], new SuiteIssued(Convert.ToBase64String(certificate.RawData),
                Convert.ToBase64String(authority.Issuing.RawData), Convert.ToBase64String(authority.Root.RawData), PublishedPolicy.Sign(authority, 1, Now, policy, [], null))));
        }).EnsureAsync("console-container", CancellationToken.None);
        var folder = settings.SuiteTrust();
        var console = new IssuingConsole(authority);
        var keeper = new SuiteTrustKeeper(folder, folder.Console, _ => console);
        var master = new HostMasterKey(Path.Combine(root, "vault-keys"));
        master.Ensure();
        var secrets = new HostVaultSecrets(Path.Combine(root, "vault-keys"), master);
        var certificate = new HostVaultCertificate(secrets, keeper);
        var (node, _) = new HostVaultPlace(settings, folder).Current();

        Assert.True(await certificate.EnsureAsync(node!, CancellationToken.None));
        Assert.Equal([TrustPaths.Vault], console.Paths);
        using (var held = secrets.Certificate())
            Assert.Equal("spiffe://suite.test/vault/main/console-1.example.com", SuiteCertificates.NameOf(held!)!.ToString());
        Assert.Null((await secrets.ForAsync(node!, CancellationToken.None)).Secrets);

        // a current certificate of the node is kept; another node (another zone) is asked for again
        Assert.False(await certificate.EnsureAsync(node!, CancellationToken.None));
        Assert.Single(console.Paths);
        Assert.True(await certificate.EnsureAsync(node! with { Zone = "work" }, CancellationToken.None));
        Assert.Equal(2, console.Paths.Count);

        // a refusal is logged and asked again only after the keeper's interval
        console.Refuse = true;
        Assert.False(await certificate.EnsureAsync(node!, CancellationToken.None));
        Assert.False(await certificate.EnsureAsync(node!, CancellationToken.None));
        Assert.Equal(3, console.Paths.Count);
    }

    // the console's listener for peers, issuing a vault node's certificate for the request it is given
    private sealed class IssuingConsole(SuiteAuthority authority) : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        public bool Refuse { get; set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Paths.Add(request.RequestUri!.AbsolutePath);
            if (Refuse) return new HttpResponseMessage(System.Net.HttpStatusCode.Forbidden) { Content = System.Net.Http.Json.JsonContent.Create(new { error = "the trust policy places no zone's OpenBao node on the machine" }) };
            var call = await System.Net.Http.Json.HttpContentJsonExtensions.ReadFromJsonAsync<TrustCall>(request.Content!, cancellationToken);
            var zone = Paths.Count == 1 ? "main" : "work";
            using var issued = authority.Issue(Convert.FromBase64String(call!.Request!), SuiteName.Of(LocalSuiteIssuer.TestDomain, SuiteKinds.Vault, zone, "console-1.example.com"), ["console-1.example.com"], Now);
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = System.Net.Http.Json.JsonContent.Create(new TrustAnswer(Convert.ToBase64String(issued.RawData), Convert.ToBase64String(authority.Issuing.RawData),
                    Convert.ToBase64String(authority.Root.RawData), null)),
            };
        }
    }

    [Fact(Timeout = HostTestTimeouts.Ordinary)]
    public async Task A_console_that_makes_no_token_is_named_and_nothing_is_kept()
    {
        var settings = Settings();
        var join = new ConsoleMachineJoin(settings, new Exec("""{"errors":["the console's state cannot be opened"]}""", exit: 1), ConsoleSigningKey.Generate, "console-1.example.com",
            (_, _, _, _, _, _, _) => throw new InvalidOperationException("no join is made"));

        var refused = await Assert.ThrowsAsync<ServiceJoinException>(() => join.EnsureAsync("console-container", CancellationToken.None));
        Assert.Contains("`setup invite host` gave no machine's token", refused.Message, StringComparison.Ordinal);
        Assert.Null(settings.SuiteTrust().Certificate());
        Assert.Contains("no trust policy yet", new HostVaultPlace(settings, settings.SuiteTrust()).Current().Why, StringComparison.Ordinal);
    }

    private sealed class Exec(string stdout, int exit = 0) : IServiceContainers
    {
        public List<IReadOnlyList<string>> Commands { get; } = [];

        public string Name => "fake";

        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, CancellationToken cancel)
        {
            Commands.Add(command);
            return Task.FromResult((exit, stdout, ""));
        }

        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, ReadOnlyMemory<byte> input, CancellationToken cancel) => throw new NotSupportedException();
        public Task<ServiceImage?> ImageAsync(string image, CancellationToken cancel) => throw new NotSupportedException();
        public Task PullAsync(string image, CancellationToken cancel) => throw new NotSupportedException();
        public Task<IReadOnlyList<ServiceContainer>> ListAsync(string host, CancellationToken cancel) => throw new NotSupportedException();
        public Task<ServiceContainer?> FindAsync(string name, CancellationToken cancel) => throw new NotSupportedException();
        public Task<string> CreateAsync(ServiceContainerSpec spec, CancellationToken cancel) => throw new NotSupportedException();
        public Task<string> CreateAsync(StateContainerSpec spec, CancellationToken cancel) => throw new NotSupportedException();
        public Task StartAsync(string id, CancellationToken cancel) => throw new NotSupportedException();
        public Task StopAsync(string id, int seconds, CancellationToken cancel) => throw new NotSupportedException();
        public Task RemoveAsync(string id, CancellationToken cancel) => throw new NotSupportedException();
    }
}
