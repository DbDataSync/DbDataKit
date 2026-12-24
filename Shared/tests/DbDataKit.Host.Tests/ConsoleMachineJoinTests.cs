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
    private readonly SuiteRoot suiteRoot = SuiteRoot.Create("console-test", Now.AddDays(-1));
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

    [Fact]
    public async Task The_host_joins_its_own_console_once_and_learns_its_vault_node_from_the_policy_it_was_given()
    {
        var settings = Settings();
        var platform = new Exec($$$"""{"data":{"token":"k7d2mq4x5vbn6r3ta2wq4zj7pa","suite_root":"{{{Thumbprints.Format(authority.Fingerprint)}}}","console":"https://console:7802"}}""");
        var policy = TrustPolicy.Read("""
            schema: trust-policy/1
            zones:
              - name: work
                groups: [runner/eu]
            """, "trust-policy.yaml");
        var joins = new List<(Uri Console, string Machine, string Token)>();
        var join = new ConsoleMachineJoin(settings, platform, ConsoleSigningKey.Generate, "console-1.example.com", (console, thumbprint, token, machine, _, request, _) =>
        {
            joins.Add((console, machine, token));
            Assert.Equal(authority.Fingerprint, thumbprint);
            using var certificate = authority.Issue(request, SuiteName.Of(SuiteKinds.Host, null, "h-1"), [machine], [], Now);
            return Task.FromResult(new HostJoinAnswer("console-test", "console", machine, [], new SuiteIssued(Convert.ToBase64String(certificate.RawData),
                Convert.ToBase64String(authority.Issuing.RawData), Convert.ToBase64String(authority.Root.RawData), PublishedPolicy.Sign(authority, 1, Now, policy, [], null))));
        });

        Assert.True(await join.EnsureAsync("console-container", CancellationToken.None));

        // the console's own command made a machine's token naming no service, and the host joined on the machine's loopback address
        Assert.Equal(["dbdatakit-console", "setup", "invite", "host", "--url", "https://console:7800", "--minutes", "15", "--format", "json"], platform.Commands.Single());
        Assert.Equal((new Uri("https://127.0.0.1:7802"), "console-1.example.com", "k7d2mq4x5vbn6r3ta2wq4zj7pa"), joins.Single());
        var folder = settings.SuiteTrust();
        Assert.Equal(new Uri("https://127.0.0.1:7802"), folder.Console());
        using (var held = folder.Certificate()) Assert.Equal("dbdatakit:host::h-1", SuiteCertificates.NameOf(held!)!.ToString());

        // a host that holds its certificate asks nothing again
        Assert.True(await join.EnsureAsync("console-container", CancellationToken.None));
        Assert.Single(platform.Commands);

        // the zone names no node, so its one node is on the console's machine, under the name the host joined with
        var (node, why) = new HostVaultPlace(settings, folder).Current();
        Assert.Null(why);
        Assert.Equal(("work", "console-1.example.com", Image), (node!.Zone, node.Node, node.Image));
    }

    [Fact]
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
