using DbDataKit.Delivery;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// What a real runner is given for its own alerts: a console in this process turns <c>failed-run</c> on with a channel, and the runner process receives the folder <c>alerting/</c> and, through the
/// connection hand-over the console runs as itself, a copy of the channel's connection. The Alerts status then says what the runner still lacks.
/// </summary>
public sealed class ServerAlertsOnRunnerTests
{
    [Fact]
    public async Task A_rule_that_is_on_reaches_a_runner_with_a_copy_of_its_channels_connection()
    {
        var root = Path.Combine(Path.GetTempPath(), "ddk-e2e-alerts-" + Guid.NewGuid().ToString("N")[..8]);
        RealProcess? runnerProcess = null;
        WebApplication? console = null;
        try
        {
            var runnerDirectory = Path.Combine(root, "runner");
            Directory.CreateDirectory(runnerDirectory);
            var consoleDirectory = Path.Combine(root, "console");
            console = TestConsole.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0")), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"));
            await console.StartAsync();
            await Programs.PairAsync(console, Programs.Runner, "runner", runnerDirectory, ServerRole.Admin);
            (runnerProcess, var runnerUrl) = await RealProcess.StartRunnerAsync(Programs.Runner, runnerDirectory);
            var joined = await Programs.JoinedAsync(console, runnerUrl, runnerProcess, "runners-eu");

            var connections = console.Services.GetRequiredService<ConsoleConnections>();
            Directory.CreateDirectory(connections.Folder);
            var definition = "schema: connection/2\nkind: http\nname: ops-hook\nendpoint: \"https://hooks.example.com/in\"\nwebhook: { format: signed }\nsign_in: { method: signed_webhook, key_secret: \"vault:team/hooks#signing\", name: X-Signature }\n";
            File.WriteAllText(connections.FileOf("ops-hook"), definition);
            File.WriteAllText(console.Services.GetRequiredService<ConsoleBindings>().File, "bindings: 1\ndelivery:\n  ops: ops-hook\n");
            Assert.True(console.Services.GetRequiredService<ConsoleDelivery>().AlertRules.Set(new AlertRule(AlertKinds.FailedRun, true, "ops", [], 60, null), 0));

            var distribution = console.Services.GetRequiredService<ConsoleConfigDistribution>();
            var instance = console.Services.GetRequiredService<ConsoleInstances>().Registry.Find(joined.InstanceId)!;
            var alerts = console.Services.GetRequiredService<ConsoleServerAlerts>();
            alerts.KeepCopies();
            await distribution.SyncAsync(instance, default);

            Assert.True(File.Exists(Path.Combine(runnerDirectory, "alerting", "alerts.yml")), runnerProcess.Output);
            var state = Assert.Single(await alerts.StatusAsync(distribution.Statuses(), default));
            var problem = Assert.Single(state.Problems);
            Assert.Contains("cannot read `vault:team/hooks#signing`", problem);
        }
        finally
        {
            if (console is not null) { await console.StopAsync(); await console.DisposeAsync(); }
            if (runnerProcess is not null) await runnerProcess.DisposeAsync();
            TestFolders.Delete(root);
        }
    }
}
