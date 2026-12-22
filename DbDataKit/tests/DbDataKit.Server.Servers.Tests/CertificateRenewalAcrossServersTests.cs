using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// The console renews the management certificates of a real Runner and a real Gateway that joined it, and its own, on a clock the test moves (the
/// renewal's clock; the servers keep the real one): inside the window each server is renewed over the link its old certificate authenticates and the
/// link never drops; both certificates are listed until the old one ends, then the old one goes; a switch the server refuses leaves the old one
/// served; a server that is down in the window shows the warning; and after the console's own renewal every server is still reached.
/// </summary>
public sealed class CertificateRenewalAcrossServersTests
{
    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }

    /// <summary>A Wednesday at ten in the morning, <paramref name="days"/> or a few more before <paramref name="end"/>.</summary>
    private static DateTimeOffset WeekdayBefore(DateTimeOffset end, int days)
    {
        var day = end.UtcDateTime.Date.AddDays(-days);
        while (day.DayOfWeek != DayOfWeek.Wednesday) day = day.AddDays(-1);
        return new DateTimeOffset(day.AddHours(10), TimeSpan.Zero);
    }

    private static async Task<(string Fingerprint, DateTimeOffset NotAfter)> PresentedAsync(ConsoleRelay relay, RegisteredInstance server)
    {
        var (status, said) = await relay.CallAsConsoleAsync(server, ServerRole.Admin, HttpMethod.Get, CertificateStatusEndpoint.Path, null, default);
        Assert.True(status == 200, $"{server.Name}: {status} {said?.ToJsonString()}");
        return ((string)said!["fingerprint"]!, (DateTimeOffset)said["not_after"]!);
    }

    [Fact]
    public async Task The_console_renews_a_Runner_a_Gateway_and_itself_without_dropping_a_link()
    {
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
            var own = console.Services.GetRequiredService<DbDataKit.Hosting.Certificates.ManagementCertificate>();

            var runnerDirectory = Path.Combine(root, "runner");
            Directory.CreateDirectory(runnerDirectory);
            await RealProcess.RunAsync(Programs.Runner, [.. await JoinByTokenTests.InviteAsync(cli, consoleDirectory, consoleUrl, JoinByTokenTests.MembersPort(console!), "runner"), "--repo", runnerDirectory]);
            var (runner, runnerUrl) = await RealProcess.StartRunnerAsync(Programs.Runner, runnerDirectory);
            started.Add(runner);
            var runnerId = (await JoinByTokenTests.ListedAsync(registry, i => i.Url.Port == runnerUrl.Port, runner)).InstanceId;

            var gatewayDirectory = Path.Combine(root, "gateway");
            Directory.CreateDirectory(Path.Combine(gatewayDirectory, "config", "gateway"));
            File.WriteAllText(Path.Combine(gatewayDirectory, "config", "server.yaml"), "schemaVersion: 2\ntls: { mode: selfSigned }\n");
            File.WriteAllText(Path.Combine(gatewayDirectory, "config", "gateway", "auth.yaml"), "jwt:\n  signingKey: renewal-e2e-signing-key-0123456789abcdef\n  audience: api://renewal-e2e\n");
            await RealProcess.RunAsync(Programs.Gateway, [.. await JoinByTokenTests.InviteAsync(cli, consoleDirectory, consoleUrl, JoinByTokenTests.MembersPort(console!), "gateway"), "--repo", gatewayDirectory]);
            var (gateway, management) = await RealProcess.StartGatewayAsync(gatewayDirectory, health: "/health");
            started.Add(gateway);
            var gatewayId = (await JoinByTokenTests.ListedAsync(registry, i => i.Url.Port == management.Port, gateway)).InstanceId;
            for (var wait = 0; wait < 120 && File.Exists(Path.Combine(runnerDirectory, JoinRequestFile.FileName)); wait++) await Task.Delay(250);

            var before = new Dictionary<string, (string Fingerprint, DateTimeOffset NotAfter)>();
            foreach (var id in new[] { runnerId, gatewayId }) before[id] = await PresentedAsync(relay, registry.Find(id)!);
            var ownBefore = own.Current!;
            var clock = new Clock(WeekdayBefore(before.Values.Select(b => b.NotAfter).Append(new DateTimeOffset(ownBefore.NotAfter.ToUniversalTime(), TimeSpan.Zero)).Min(), 20));
            var renewal = new ConsoleCertificateRenewal(registry, relay, own, NullLogger<ConsoleCertificateRenewal>.Instance, clock);

            // a switch to a certificate the Gateway has not staged is refused, and it keeps serving the one it has
            var (refused, _) = await relay.CallAsConsoleAsync(registry.Find(gatewayId)!, ServerRole.Admin, HttpMethod.Post, ManagementCertificateEndpoints.SwitchPath, new { fingerprint = new string('0', 64) }, default);
            Assert.Equal(409, refused);
            Assert.Equal(before[gatewayId].Fingerprint, (await PresentedAsync(relay, registry.Find(gatewayId)!)).Fingerprint);

            // one pass inside the window: the console's own certificate, then each server's
            await renewal.RunAsync();
            Assert.True(PairingProof.CertificateFingerprint(ownBefore) != PairingProof.CertificateFingerprint(own.Current!), $"the console did not switch (runner {runnerUrl}, gateway {management}): {renewal.States.GetValueOrDefault(ConsoleCertificateRenewal.Own)}\n{runner.Output}");
            Assert.Null(renewal.States[ConsoleCertificateRenewal.Own].Problem);
            foreach (var id in new[] { runnerId, gatewayId })
            {
                Assert.True(renewal.States[id].Problem is null, $"{id}: {renewal.States[id].Problem}");
                var listed = registry.Find(id)!;
                var now = await PresentedAsync(relay, listed);
                Assert.NotEqual(before[id].Fingerprint, now.Fingerprint);
                Assert.Equal([before[id].Fingerprint, now.Fingerprint], listed.Fingerprints);   // both listed until the old one ends
                Assert.Equal(now.Fingerprint, listed.CertificateFingerprint);
                var status = await instances.StatusAsync(listed);                               // the link never dropped
                Assert.True(status.Reachable && status.Ready == true, $"{id}: {status.Problem}");
                // the server lists the console's renewed certificate as the console it joined
                var (trusted, said) = await relay.CallAsConsoleAsync(listed, ServerRole.Admin, HttpMethod.Put, ManagementCertificateEndpoints.ConsolePath,
                    new { fingerprint = PairingProof.CertificateFingerprint(own.Current!), not_after = own.Current!.NotAfter }, default);
                Assert.True(trusted == 200 && (bool?)said?["listed"] == true, $"{id}: {trusted} {said?.ToJsonString()}");
            }

            // once the Runner's old certificate ended, the console no longer lists it, and still reaches the Runner
            clock.Now = before[runnerId].NotAfter.AddMinutes(1);
            await renewal.RenewAsync(runnerId);
            var pruned = registry.Find(runnerId)!;
            Assert.DoesNotContain(before[runnerId].Fingerprint, pruned.Fingerprints);
            Assert.True((await instances.StatusAsync(pruned)).Reachable);

            // a Gateway that is down while its certificate is in the window is shown with the warning and the reason
            started.Remove(gateway);
            await gateway.DisposeAsync();
            await renewal.RenewAsync(gatewayId);
            var summary = ServerAreaOperations.CertificateOf(registry.Find(gatewayId)!, renewal);
            Assert.NotNull(renewal.States[gatewayId].Problem);
            Assert.Contains("has not been renewed yet", summary.Warning);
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
