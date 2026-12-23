using DbDataKit.Secrets.Store;
using DbDataKit.State;
using DbDataKit.Trust;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// A real Runner that joined a console renews its suite certificate on the console's listener for peers, with its current certificate and a proof
/// signed with its key, and the running Runner serves the new certificate from its next handshake: the console's calls to it never drop, the console
/// lists both certificates it issued, and the new one ends later than the old.
/// </summary>
public sealed class CertificateRenewalAcrossServersTests
{
    /// <summary>
    /// The real time, except the first time it is asked, when it is <paramref name="first"/>: the renewal pass asks once whether the certificate is due,
    /// then signs its proof with the time the console checks against its own.
    /// </summary>
    private sealed class DueOnce(DateTimeOffset first) : TimeProvider
    {
        private bool asked;
        public override DateTimeOffset GetUtcNow()
        {
            if (asked) return System.GetUtcNow();
            asked = true;
            return first;
        }
    }

    private static async Task<(string Thumbprint, DateTimeOffset NotAfter)> ServedAsync(ConsoleRelay relay, RegisteredInstance server)
    {
        var (status, said) = await relay.CallAsConsoleAsync(server, ServerRole.Viewer, HttpMethod.Get, SuiteTrustEndpoints.CertificatePath, null, default);
        Assert.True(status == 200, $"{server.Name}: {status} {said?.ToJsonString()}");
        Assert.Equal("suite", (string?)said!["mode"]);
        return ((string)said["thumbprint"]!, (DateTimeOffset)said["not_after"]!);
    }

    [Fact]
    public async Task A_Runner_renews_its_suite_certificate_from_the_console_and_the_console_still_reaches_it()
    {
        // the Runner's key is read from its store here without DPAPI, which a Runner on Windows protects its key ring with
        if (OperatingSystem.IsWindows()) Assert.Skip("reads the runner's key ring as Linux keeps it");
        var engine = EngineNames.Postgres;
        var root = Path.Combine(Path.GetTempPath(), "ddk-e2e-renewal-" + Guid.NewGuid().ToString("N")[..8]);
        var (connection, drop) = await ConsoleJoinsRunnerGroupTests.ProvisionAsync(engine);
        var environment = new Dictionary<string, string> { ["DBDATAKIT_STATE_SERVER_ENGINE"] = engine, ["DBDATAKIT_STATE_SERVER_CONNECTION"] = connection };
        var started = new List<RealProcess>();
        WebApplication? console = null;
        try
        {
            var consoleDirectory = Path.Combine(root, "console");
            console = TestConsole.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0"), State: new StateSettings(engine, connection)), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"));
            await console.StartAsync();
            var consoleUrl = new Uri(new Uri(console.Urls.First()).GetLeftPart(UriPartial.Authority).Replace("localhost", "127.0.0.1", StringComparison.Ordinal));
            var cli = ConsoleCli.Router(name => environment.GetValueOrDefault(name) ?? Environment.GetEnvironmentVariable(name));
            var registry = console.Services.GetRequiredService<InstanceRegistry>();
            var relay = console.Services.GetRequiredService<ConsoleRelay>();
            var instances = console.Services.GetRequiredService<ConsoleInstances>();
            var suite = console.Services.GetRequiredService<ConsoleSuiteTrust>();

            var runnerDirectory = Path.Combine(root, "runner");
            Directory.CreateDirectory(runnerDirectory);
            await RealProcess.RunAsync(Programs.Runner, [.. await JoinByTokenTests.InviteAsync(cli, consoleDirectory, consoleUrl, JoinByTokenTests.PeersPort(console!), "runner"), "--repo", runnerDirectory]);
            var (runner, runnerUrl) = await RealProcess.StartRunnerAsync(Programs.Runner, runnerDirectory);
            started.Add(runner);
            var listed = await JoinByTokenTests.ListedAsync(registry, i => i.Url.Port == runnerUrl.Port, runner);
            for (var wait = 0; wait < 120 && File.Exists(Path.Combine(runnerDirectory, JoinRequestFile.FileName)); wait++) await Task.Delay(250);
            var before = await ServedAsync(relay, listed);

            // the Runner's renewal pass, run here on its folder: a week before the end, so the certificate is due
            var store = new Lazy<EncryptedFileSecretStore>(() => new EncryptedFileSecretStore(SecretKeys.StoreDirectory(runnerDirectory), SecretKeys.Open(runnerDirectory, new SecretKeyOptions(), null, null)));
            var folder = new SuiteTrustFolder(SuiteTrustFolder.In(runnerDirectory), new LazySuiteKeys(() => new SecretStoreSuiteKeys(store.Value, store.Value)));
            var peers = new Uri(JoinByTokenTests.PeersUrl(consoleUrl, JoinByTokenTests.PeersPort(console!)));
            var keeper = new SuiteTrustKeeper(folder, () => peers, clock: new DueOnce(before.NotAfter.AddDays(-7)));
            await keeper.RunOnceAsync(default);
            Assert.True(keeper.Problem is null, keeper.Problem);

            // the running Runner serves the new certificate from its next handshake, and the console's calls take it
            var after = await ServedAsync(relay, listed);
            Assert.NotEqual(before.Thumbprint, after.Thumbprint);
            Assert.True(after.NotAfter >= before.NotAfter, $"{before.NotAfter:u} then {after.NotAfter:u}");
            var status = await instances.StatusAsync(listed);
            Assert.True(status.Reachable && status.Ready == true, status.Problem + "\n" + runner.Output);
            var issued = suite.CertificatesOf(listed.InstanceId);
            Assert.True(issued.Count(c => c.Name == listed.Peer && !c.Revoked) >= 2, string.Join(", ", issued));
        }
        finally
        {
            if (console is not null) { await console.StopAsync(); await console.DisposeAsync(); }
            foreach (var process in started) await process.DisposeAsync();
            await drop();
            TestFolders.Delete(root);
        }
    }
}
