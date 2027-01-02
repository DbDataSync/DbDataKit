using DbDataKit.Monitoring;
using DbDataKit.Trust;

namespace DbDataKit.Host.Tests;

/// <summary>
/// The host's care of a vault node's audit log that needs no node: the warning before its volume fills, the settings it keeps while the console does
/// not answer, the settings a host refuses, and the entries read from a line of the log. The log itself is covered on a real node
/// (<see cref="VaultServiceSignInDockerTests"/>).
/// </summary>
public sealed class HostVaultAuditTests : IDisposable
{
    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private static HostVaultNodeSettings Node => new("image", "main", "v1.test", "v1.test", []);

    private readonly string root = Directory.CreateTempSubdirectory("host-vault-audit-").FullName;

    public void Dispose() => Directory.Delete(root, recursive: true);

    [Theory]
    [InlineData("/dev/vda 100000000 50000000 50000000 50% /openbao/file", false)]
    [InlineData("/dev/vda 100000000 95000000 5000000 95% /openbao/file", true)]
    [InlineData("/dev/vda 100000000 1000 1500000 1% /openbao/file", true)]
    public async Task A_volume_that_is_filling_up_fails_the_link_as_an_error_before_it_is_full(string df, bool filling)
    {
        var links = new LinkBook();
        await using var audit = new HostVaultAudit(new Volume(df), Path.Combine(root, "vault-audit.json"), links: links);
        await audit.LookNowAsync(Node, "c1", Cancel);
        var link = links.All().Single(l => l.Link == LinkNames.VaultAudit);
        if (!filling)
        {
            Assert.Null(link.FailingSince);
            Assert.Null(link.Deadline);
            return;
        }
        var finding = link.Evaluate(DateTimeOffset.UtcNow.AddSeconds(1));
        Assert.Equal(Severity.Error, finding!.Severity);
        Assert.Contains("once it is full the node answers no request", finding.Message);
    }

    [Fact]
    public async Task The_settings_the_console_gave_are_kept_while_it_does_not_answer_and_across_a_start()
    {
        var file = Path.Combine(root, "vault-audit.json");
        var answer = new VaultAuditSettings(90);
        await using (var audit = new HostVaultAudit(new Volume(Healthy), file, _ => Task.FromResult(answer)))
        {
            Assert.Equal(30, audit.Settings.Days);
            await audit.LookNowAsync(Node, "c1", Cancel);
            Assert.Equal(90, audit.Settings.Days);
        }
        await using var again = new HostVaultAudit(new Volume(Healthy), file, _ => throw new SuiteTrustException("the console does not answer", refused: false));
        await again.LookNowAsync(Node, "c1", Cancel);
        Assert.Equal(90, again.Settings.Days);
    }

    [Theory]
    [InlineData(6, null, null, "'days' is from 7 to 3650")]
    [InlineData(30, "udp://logs:514", null, "'syslog' is tcp://host:port or tls://host:port")]
    [InlineData(30, "tcp://logs", null, "'syslog' is tcp://host:port or tls://host:port")]
    [InlineData(30, "tcp://logs:514", "x", "'syslog_ca' is used by a tls:// server only")]
    [InlineData(30, "tls://logs:6514", "not a certificate", "'syslog_ca' holds no certificate")]
    [InlineData(30, null, "x", "'syslog_ca' is given with no 'syslog' server")]
    public void Settings_that_cannot_be_used_say_why(int days, string? syslog, string? ca, string why) =>
        Assert.Contains(why, new VaultAuditSettings(days, syslog, ca).Problem());

    [Fact]
    public void Settings_in_use_have_no_problem()
    {
        Assert.Null(VaultAuditSettings.Default.Problem());
        Assert.Null(new VaultAuditSettings(7, "tls://logs.example.com:6514").Problem());
        Assert.Null(new VaultAuditSettings(3650, "tcp://10.0.0.1:514").Problem());
    }

    [Theory]
    [InlineData("runner rn1", "dbdatakit-read-runner-eu", "spiffe://suite.test/runner/eu/rn1")]
    // a rule for every group of a kind does not say the caller's group, so the entry names it by its common name
    [InlineData("runner rn1", "dbdatakit-read-runner", "runner rn1")]
    [InlineData("vault v1.test", "dbdatakit-nodes", "spiffe://suite.test/vault/main/v1.test")]
    [InlineData("reconciler v1.test", "dbdatakit-reconciler", "spiffe://suite.test/reconciler/main/v1.test")]
    public void A_line_of_the_log_names_the_certificate_by_its_suite_name(string common, string role, string name)
    {
        var line = $$$"""{"time":"2026-12-29T05:00:00.5Z","type":"response","auth":{"metadata":{"common_name":"{{{common}}}","cert_name":"{{{role}}}","serial_number":"7"}},"request":{"operation":"read","path":"secret/data/a","remote_address":"10.0.0.2"}}""";
        var entry = HostVaultAudit.Parse(line, "main", DbDataKit.Trust.LocalSuiteIssuer.TestDomain)!;
        Assert.Equal((name, "7", "read", "secret/data/a", true), (entry.Name, entry.Serial, entry.Operation, entry.Path, entry.Allowed));
    }

    [Fact]
    public void A_refused_request_is_not_allowed_and_a_line_cut_short_is_no_entry()
    {
        var line = """{"time":"t","type":"response","auth":{"policy_results":{"allowed":false}},"request":{"operation":"read","path":"secret/data/a"},"error":"1 error occurred:\n\t* permission denied\n\n"}""";
        var entry = HostVaultAudit.Parse(line, "main")!;
        Assert.False(entry.Allowed);
        Assert.Contains("permission denied", entry.Error);
        Assert.Equal("", entry.Name);
        Assert.Null(HostVaultAudit.Parse(line[..40], "main"));
    }

    private const string Healthy = "/dev/vda 100000000 1000 99000000 1% /openbao/file";

    // a node's container that answers the size of its volume and holds no log
    private sealed class Volume(string df) : IServiceContainers
    {
        public string Name => "fake";

        public Task<(int ExitCode, string Stdout, string Stderr)> ExecAsync(string id, IReadOnlyList<string> command, CancellationToken cancel) =>
            Task.FromResult((0, command[2].StartsWith("df ", StringComparison.Ordinal) ? df + "\n" : "", ""));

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
