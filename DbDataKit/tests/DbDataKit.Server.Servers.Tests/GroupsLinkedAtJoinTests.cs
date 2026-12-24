using System.Text.Json.Nodes;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// A new install's Gateway and Runner are linked with no setting, with the real programs: a console in this process, and a Gateway and a Runner started
/// from their built output, each joining by a token. While only the Gateway has joined, the console lists its group as one with no partner, which
/// Monitoring warns of. Once the Runner has joined, the console writes the link into both groups' configuration folders and the policy, and each server holds its side
/// in its local copy: the Runner lists the Gateway it tells of changed data, and the Gateway's copy names the Runner group. The console then reads the
/// Runner's runs and quality checks as itself, with nobody signed in.
/// </summary>
public sealed class GroupsLinkedAtJoinTests : IAsyncLifetime
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ddk-e2e-linked-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<RealProcess> started = [];
    private WebApplication? console;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (console is not null) { await console.StopAsync(); await console.DisposeAsync(); }
        foreach (var program in started) await program.DisposeAsync();
        TestFolders.Delete(root);
    }

    private T Get<T>() where T : notnull => console!.Services.GetRequiredService<T>();

    private static async Task<T> WaitAsync<T>(Func<Task<T?>> probe, string what, RealProcess? process = null) where T : class
    {
        var until = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < until)
        {
            if (await probe() is { } found) return found;
            await Task.Delay(500);
        }
        throw new TimeoutException($"Waited 90 s for {what}.{(process is null ? "" : "\n" + process.Output)}");
    }

    [Fact]
    public async Task A_new_installs_gateway_and_runner_are_linked_with_no_setting_and_the_console_reads_the_runners_runs_as_itself()
    {
        var (consoleDirectory, gatewayDirectory, runnerDirectory) = (Path.Combine(root, "console"), Path.Combine(root, "gateway"), Path.Combine(root, "runner"));
        Directory.CreateDirectory(Path.Combine(gatewayDirectory, "config"));
        File.WriteAllText(Path.Combine(gatewayDirectory, "config", "server.yaml"), "schemaVersion: 2\ntls: { mode: selfSigned }\n");
        Directory.CreateDirectory(runnerDirectory);
        console = TestConsole.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0")), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"));
        await console.StartAsync();
        var distribution = Get<ConsoleConfigDistribution>();
        var links = Get<ConsoleGroupLinks>();

        // the Gateway joins first: its group has no partner, which the console lists for Monitoring
        await Programs.PairAsync(console, Programs.Gateway, "gateway", gatewayDirectory, ServerRole.Admin, group: "edge");
        var (gateway, gatewayUrl) = await RealProcess.StartGatewayAsync(gatewayDirectory);
        started.Add(gateway);
        var gatewayServer = await Programs.JoinedAsync(console, gatewayUrl, gateway);
        Assert.Equal("edge", gatewayServer.Group);
        await distribution.PassAsync(default);
        var lonely = Assert.Single(links.Read().Unlinked);
        Assert.Equal(gatewayServer.InstanceId, lonely.Server.InstanceId);
        Assert.Contains("Gateway group edge is linked with no Runner group", lonely.Warning, StringComparison.Ordinal);

        // the Runner joins: once the console has taken in its files, the two groups are linked, with nobody asking
        await Programs.PairAsync(console, Programs.Runner, "runner", runnerDirectory, ServerRole.Admin, group: "main");
        var (runner, runnerUrl) = await RealProcess.StartRunnerAsync(Programs.Runner, runnerDirectory);
        started.Add(runner);
        var runnerServer = await Programs.JoinedAsync(console, runnerUrl, runner);
        // a pass that finds the Runner still starting takes nothing from it; the link is made at the pass that first takes its files
        var linked = await WaitAsync(async () =>
        {
            await distribution.PassAsync(default);
            var (made, unlinked) = links.Read();
            return unlinked.Count == 0 ? made : null;
        }, "the console to link the groups", runner);
        var link = Assert.Single(linked);
        Assert.Equal(("main", "edge"), (link.RunnerGroup, link.GatewayGroup));
        Assert.True(link.Allowed);
        Assert.Null(link.Problem);

        // each server holds its side in its local copy: the Runner lists the Gateway it tells of changed data, and the Gateway's copy names the Runner group
        var relay = Get<ConsoleRelay>();
        await distribution.PassAsync(default);
        var told = await WaitAsync(async () =>
        {
            var (status, body) = await relay.CallAsConsoleAsync(runnerServer, ServerRole.Admin, HttpMethod.Get, "/api/v1/gateways", null, default);
            return status == 200 && body?["gateways"]?.AsArray() is { Count: 1 } list ? list[0] : null;
        }, "the Runner to list the linked Gateway", runner);
        Assert.Equal("edge", (string)told!["group"]!);
        Assert.Equal(gatewayUrl.GetLeftPart(UriPartial.Authority), new Uri((string)told["url"]!).GetLeftPart(UriPartial.Authority));
        var onGateway = Path.Combine(gatewayDirectory, "config", "gateway", "link.yaml");
        var held = await WaitAsync(() => Task.FromResult(File.Exists(onGateway) ? File.ReadAllText(onGateway) : null), "the Gateway's copy to hold its link", gateway);
        Assert.Contains($"runner/main {runnerUrl.GetLeftPart(UriPartial.Authority)}", held, StringComparison.Ordinal);

        // the console reads the Runner's runs and quality checks as itself: nobody is signed in to this test's console
        var (runs, runsBody) = await relay.ReadAsConsoleAsync(runnerServer, "/api/v1/runs?limit=5", default);
        Assert.True(runs == 200, $"{runs} {runsBody}");
        Assert.NotNull(runsBody!["runs"]!.AsArray());
        var overview = await Get<ConsoleQuality>().OverviewAsync(default, asConsole: true);
        var answered = Assert.Single(overview["servers"]!.AsArray(), s => (string?)s!["server_id"] == runnerServer.InstanceId)!;
        Assert.Null((string?)answered["error"]);
        // the same identity is refused anything else before the Runner is asked
        Assert.Equal(403, (await relay.ReadAsConsoleAsync(runnerServer, "/api/v1/status", default)).Status);
    }
}
