using System.Text.Json.Nodes;
using DbDataKit.Config.Git;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// The central configuration and the servers' local copies, with the real programs: a Gateway and a Runner started from their built output, a console in
/// this process. The console takes each server's own files into its repository at the first pass and sends them back, so each holds a central commit; a
/// change committed in the console reaches both; a change made on the Gateway through its API is taken into the repository in the person's name; a
/// Runner that was down when a change was committed is shown behind and catches up when it is back; and with the console stopped, both start again from
/// their copies. A file with a secret's value written in it, and a file changed on both sides, hold the server back loudly until a person acts.
/// </summary>
public sealed class ConfigCopiesOnServersTests : IAsyncLifetime
{
    private const string Crm = "schema: connection/1\nname: crm\nengine: duckdb\nconnection_string: 'Data Source=:memory:'\n";

    private readonly string root = Path.Combine(Path.GetTempPath(), "ddk-e2e-config-copies-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<RealProcess> started = [];
    private WebApplication? console;
    private string consoleDirectory = null!, gatewayDirectory = null!, runnerDirectory = null!;
    private Uri gatewayUrl = null!, runnerUrl = null!;
    private string gatewayId = null!, runnerId = null!;
    private RealProcess gateway = null!, runner = null!;

    public async ValueTask InitializeAsync()
    {
        (consoleDirectory, gatewayDirectory, runnerDirectory) = (Path.Combine(root, "console"), Path.Combine(root, "gateway"), Path.Combine(root, "runner"));
        // a Gateway with its settings and a data source made by hand; a Runner with a connection file made by hand
        Directory.CreateDirectory(Path.Combine(gatewayDirectory, "config", "connections"));
        File.WriteAllText(Path.Combine(gatewayDirectory, "config", "server.yaml"), "schemaVersion: 2\ntls: { mode: selfSigned }\n");
        File.WriteAllText(Path.Combine(gatewayDirectory, "config", "connections", "erp.yaml"), "schema: connection/1\nname: erp\nengine: duckdb\nconnection_string: 'Data Source=:memory:'\n");
        Directory.CreateDirectory(Path.Combine(runnerDirectory, "connections"));
        File.WriteAllText(Path.Combine(runnerDirectory, "connections", "legacy.yaml"), "schema: connection/1\nname: legacy\nengine: postgres\nconnection_string: 'Host=legacy.example;Database=legacy'\n");
        var gatewayCode = Programs.CodeIn(await RealProcess.RunAsync(Programs.Gateway, "server", "pair", "--repo", gatewayDirectory, "--max-role", "admin"));
        var runnerCode = Programs.CodeIn(await RealProcess.RunAsync(Programs.Runner, "server", "pair", "--repo", runnerDirectory, "--max-role", "admin"));
        var startingGateway = RealProcess.StartGatewayAsync(gatewayDirectory);
        var startingRunner = RealProcess.StartRunnerAsync(Programs.Runner, runnerDirectory);
        try { await Task.WhenAll(startingGateway, startingRunner); }
        finally
        {
            if (startingGateway.IsCompletedSuccessfully) started.Add(startingGateway.Result.Process);
            if (startingRunner.IsCompletedSuccessfully) started.Add(startingRunner.Result.Process);
        }
        (gateway, gatewayUrl) = startingGateway.Result;
        (runner, runnerUrl) = startingRunner.Result;

        console = await StartConsoleAsync();
        var instances = console.Services.GetRequiredService<ConsoleInstances>();
        gatewayId = (await instances.PairAsync(gatewayUrl, gatewayCode, "Edge gateway")).InstanceId;
        runnerId = (await instances.PairAsync(runnerUrl, runnerCode, "Runners EU")).InstanceId;
    }

    public async ValueTask DisposeAsync()
    {
        if (console is not null) { await console.StopAsync(); await console.DisposeAsync(); }
        foreach (var program in started) await program.DisposeAsync();
        TestFolders.Delete(root);
    }

    private async Task<WebApplication> StartConsoleAsync()
    {
        var app = TestConsole.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0")), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"));
        await app.StartAsync();
        return app;
    }

    private T Get<T>() where T : notnull => console!.Services.GetRequiredService<T>();

    private RegisteredInstance Instance(string id) => Get<ConsoleInstances>().Registry.Find(id)!;

    private ServerConfigCopy StatusOf(string id) => Get<ConsoleConfigDistribution>().Statuses().Single(s => s.Server == id);

    private async Task<JsonObject> CopyOn(string id)
    {
        var (status, body) = await Get<ConsoleRelay>().CallAsConsoleAsync(Instance(id), ServerRole.Admin, HttpMethod.Get, ConfigCopyApi.Route, null, default);
        Assert.True(status == 200, $"{status} {body}");
        return (JsonObject)body!;
    }

    private string Central(string id, string path) => Path.Combine(consoleDirectory, "servers", id, path.Replace('/', Path.DirectorySeparatorChar));

    private string CommitCentral(string message, params (string Id, string Path, string Text)[] files)
    {
        foreach (var (id, path, text) in files)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Central(id, path))!);
            File.WriteAllText(Central(id, path), text);
        }
        return Get<ConsoleConfigRepository>().Commit([.. files.Select(f => Central(f.Id, f.Path))], message, new ConfigActor("ada", "Ada Admin"))!;
    }

    private static async Task<RealProcess> RestartAsync(RealProcess old, Func<RealProcess> start, Uri health)
    {
        await old.KillAsync(TimeSpan.FromSeconds(30));
        var again = start();
        await again.WaitUntilAsync(health, TimeSpan.FromSeconds(90));
        return again;
    }

    private RealProcess StartGatewayOnItsPort() => RealProcess.Start(Programs.Gateway, ["server", "run", $"--Gateway:DataDirectory={gatewayDirectory}",
        $"--Gateway:FlightSql:Listen=https://127.0.0.1:{Programs.FreePort()}", $"--Gateway:Public:Listen=https://127.0.0.1:{Programs.FreePort()}", "--Gateway:Management:Enabled=true",
        $"--Gateway:Management:Listen={gatewayUrl.AbsoluteUri.TrimEnd('/')}", "--Gateway:Management:LocalChannel=false"]);

    private RealProcess StartRunnerOnItsPort() => RealProcess.Start(Programs.Runner, ["server", "run", "--repo", runnerDirectory, "--listen", runnerUrl.AbsoluteUri.TrimEnd('/')]);

    [Fact]
    public async Task A_change_committed_in_the_console_reaches_a_Runner_and_a_Gateway_and_each_starts_from_its_copy_while_the_console_is_down()
    {
        var distribution = Get<ConsoleConfigDistribution>();

        // the first pass takes each server's own files into the central repository, in the server's name, and sends them back as that commit
        await distribution.PassAsync(default);
        Assert.True(File.Exists(Central(gatewayId, "server.yaml")));
        Assert.True(File.Exists(Central(gatewayId, "connections/erp.yaml")));
        Assert.True(File.Exists(Central(runnerId, "connections/legacy.yaml")));
        var taken = Get<ConsoleConfigRepository>().History(ConsoleConfigDistribution.FolderOf(gatewayId), 5);
        Assert.Contains(taken, c => c.Message.Contains("its configuration as the console first took it in", StringComparison.Ordinal) && c.AuthorName == "Edge gateway");
        foreach (var id in new[] { gatewayId, runnerId })
        {
            var status = StatusOf(id);
            Assert.False(status.Behind, $"{id}: {status}");
            Assert.Equal(status.Expected, (string?)(await CopyOn(id))["held"]!["commit"]);
        }

        // a change committed in the console reaches both, and each reports the new commit
        var added = CommitCentral("Add the crm connection", (runnerId, "connections/crm.yaml", Crm), (gatewayId, "connections/crm.yaml", Crm));
        await distribution.PassAsync(default);
        Assert.Equal(Crm, File.ReadAllText(Path.Combine(runnerDirectory, "connections", "crm.yaml")));
        Assert.Equal(Crm, File.ReadAllText(Path.Combine(gatewayDirectory, "config", "connections", "crm.yaml")));
        Assert.Equal(added, (string?)(await CopyOn(runnerId))["held"]!["commit"]);
        Assert.Equal(added, (string?)(await CopyOn(gatewayId))["held"]!["commit"]);
        Assert.False(StatusOf(runnerId).Behind);
        Assert.False(StatusOf(gatewayId).Behind);
        var (listed, sources) = await Get<ConsoleRelay>().CallAsConsoleAsync(Instance(gatewayId), ServerRole.Admin, HttpMethod.Get, "/api/v1/data-sources", null, default);
        Assert.True(listed == 200, $"{listed} {sources}");
        Assert.Contains(sources!["data_sources"]!.AsArray(), d => (string?)d!["name"] == "crm");   // the Gateway serves it: it reloaded its copy

        // a change made on the Gateway through its API is taken into the repository in the person's name, and the Gateway holds that commit
        var ada = Get<DbDataKit.State.IUserAccounts>().CreateUser("Ada Admin", null, DbDataKit.State.UserRole.Admin);
        var local = Crm.Replace("name: crm", "name: local", StringComparison.Ordinal);
        var (wrote, wroteBody) = await Get<ConsoleRelay>().CallAsAsync(Instance(gatewayId), ada.Id, "Ada Admin", DbDataKit.State.UserRole.Admin, HttpMethod.Put, "/api/v1/data-sources/local",
            new { text = local, expected_version = (string?)null }, default);
        Assert.True(wrote == 200, $"{wrote} {wroteBody}");
        await distribution.PassAsync(default);
        Assert.Equal(local, File.ReadAllText(Central(gatewayId, "connections/local.yaml")));
        var change = Get<ConsoleConfigRepository>().History(ConsoleConfigDistribution.FolderOf(gatewayId) + "connections/local.yaml", 1).Single();
        Assert.Equal("Edge gateway: Add data source local", change.Message);
        Assert.Contains("Ada", change.AuthorName, StringComparison.Ordinal);
        Assert.Equal(change.Sha, (string?)(await CopyOn(gatewayId))["held"]!["commit"]);
        Assert.False(StatusOf(gatewayId).Behind);

        // the Runner is down when a change is committed: it is shown behind, and catches up when it is back
        await runner.KillAsync(TimeSpan.FromSeconds(30));
        var changed = CommitCentral("Point crm at the warehouse", (runnerId, "connections/crm.yaml", Crm.Replace(":memory:", "/data/warehouse.duckdb", StringComparison.Ordinal)));
        await distribution.PassAsync(default);
        var missed = StatusOf(runnerId);
        Assert.True(missed.Behind, missed.ToString());
        Assert.False(missed.Reachable);
        Assert.Equal(added, missed.Held);
        Assert.Equal(changed, missed.Expected);
        runner = StartRunnerOnItsPort();
        started.Add(runner);
        await runner.WaitUntilAsync(new Uri(runnerUrl, "/health"), TimeSpan.FromSeconds(90));
        await distribution.PassAsync(default);
        Assert.False(StatusOf(runnerId).Behind, StatusOf(runnerId).ToString());
        Assert.Contains("/data/warehouse.duckdb", File.ReadAllText(Path.Combine(runnerDirectory, "connections", "crm.yaml")));
        Assert.Equal(changed, (string?)(await CopyOn(runnerId))["held"]!["commit"]);

        // a connection file written by hand on the Runner with a password in it: the console takes nothing from the Runner and says which file, and
        // takes it once the password is a reference
        var handMade = Path.Combine(runnerDirectory, "connections", "billing.yaml");
        File.WriteAllText(handMade, "schema: connection/1\nname: billing\nengine: postgres\nconnection_string: 'Host=billing.example'\nauth: { mode: sql, user: billing, password: hunter2-literal }\n");
        await distribution.PassAsync(default);
        var refused = StatusOf(runnerId);
        Assert.Contains("connections/billing.yaml at line 5 (password)", refused.Problem, StringComparison.Ordinal);
        Assert.Equal(ConfigBlock.SecretKind, refused.Block!.Kind);
        Assert.Equal(["connections/billing.yaml"], refused.Block.Files);
        Assert.DoesNotContain("hunter2", refused.Problem, StringComparison.Ordinal);
        Assert.Equal(refused.Problem, (string?)(await CopyOn(runnerId))["problem"]);   // the Runner's own read says it too
        Assert.False(File.Exists(Central(runnerId, "connections/billing.yaml")));
        Assert.True(File.Exists(handMade));   // the console sent nothing over it
        File.WriteAllText(handMade, "schema: connection/1\nname: billing\nengine: postgres\nconnection_string: 'Host=billing.example'\nauth: { mode: sql, user: billing, password_secret: env:BILLING_PASSWORD }\n");
        await distribution.PassAsync(default);
        Assert.Null(StatusOf(runnerId).Problem);
        Assert.Null(StatusOf(runnerId).Block);
        Assert.Null((string?)(await CopyOn(runnerId))["problem"]);
        Assert.Contains("env:BILLING_PASSWORD", File.ReadAllText(Central(runnerId, "connections/billing.yaml")));
        Assert.False(StatusOf(runnerId).Behind, StatusOf(runnerId).ToString());

        // the same file changed on the Runner's machine and in the console: nothing is taken or sent, the conflict names the file and both commits on
        // the console and in the Runner's own read, and a person ends it by keeping one side
        var onRunner = Path.Combine(runnerDirectory, "connections", "crm.yaml");
        var heldBefore = StatusOf(runnerId).Held!;
        async Task<string> Conflict(string onMachine, string inConsole)
        {
            File.WriteAllText(onRunner, onMachine);
            var central = CommitCentral("Change crm in the console", (runnerId, "connections/crm.yaml", inConsole));
            await distribution.PassAsync(default);
            var conflict = StatusOf(runnerId);
            Assert.Equal(ConfigBlock.ConflictKind, conflict.Block?.Kind);
            Assert.Equal(["connections/crm.yaml"], conflict.Block!.Files);
            Assert.Contains($"both changed connections/crm.yaml since commit {conflict.Held![..7]}", conflict.Problem, StringComparison.Ordinal);
            Assert.Contains(central[..7], conflict.Problem, StringComparison.Ordinal);
            Assert.Equal(conflict.Problem, (string?)(await CopyOn(runnerId))["problem"]);
            Assert.Equal(onMachine, File.ReadAllText(onRunner));                                  // nothing sent
            Assert.Equal(inConsole, File.ReadAllText(Central(runnerId, "connections/crm.yaml"))); // nothing taken
            await distribution.PassAsync(default);                                                // and it stays so
            Assert.Equal(onMachine, File.ReadAllText(onRunner));
            return central;
        }
        var consoleSide = Crm.Replace(":memory:", "/data/console.duckdb", StringComparison.Ordinal);
        var kept = await Conflict(Crm.Replace(":memory:", "/data/runner.duckdb", StringComparison.Ordinal), consoleSide);
        Assert.NotEqual(heldBefore, kept);
        var resolved = await distribution.ResolveAsync(Instance(runnerId), KeepSide.Console, default);
        Assert.Null(resolved.Block);
        Assert.Equal(consoleSide, File.ReadAllText(onRunner));
        Assert.Equal(kept, (string?)(await CopyOn(runnerId))["held"]!["commit"]);
        Assert.Null((string?)(await CopyOn(runnerId))["problem"]);

        var runnerSide = Crm.Replace(":memory:", "/data/runner-kept.duckdb", StringComparison.Ordinal);
        await Conflict(runnerSide, Crm.Replace(":memory:", "/data/console-lost.duckdb", StringComparison.Ordinal));
        resolved = await distribution.ResolveAsync(Instance(runnerId), KeepSide.Server, default);
        Assert.Null(resolved.Block);
        Assert.Equal(runnerSide, File.ReadAllText(Central(runnerId, "connections/crm.yaml")));
        Assert.Equal(runnerSide, File.ReadAllText(onRunner));
        Assert.False(StatusOf(runnerId).Behind, StatusOf(runnerId).ToString());

        // the console is stopped: both start again from their copies, which still hold the console's commits and nothing changed by hand
        var expected = (Gateway: StatusOf(gatewayId).Expected, Runner: StatusOf(runnerId).Expected);
        await console!.StopAsync();
        await console.DisposeAsync();
        console = null;
        gateway = await RestartAsync(gateway, StartGatewayOnItsPort, new Uri(gatewayUrl, "/health/live"));
        started.Add(gateway);
        runner = await RestartAsync(runner, StartRunnerOnItsPort, new Uri(runnerUrl, "/health"));
        started.Add(runner);
        var gatewayCopy = new LocalConfigCopy(Path.Combine(gatewayDirectory, "config"), [""]).Status();
        Assert.Equal(expected.Gateway, gatewayCopy.Held!.Commit);
        Assert.Empty(gatewayCopy.Unrecorded);
        Assert.Equal(expected.Runner, DbDataKit.Runner.Api.RunnerConfigCopyApi.Open(runnerDirectory).Status().Held!.Commit);

        // the console back: nothing is behind, and the Gateway serves what its copy holds
        console = await StartConsoleAsync();
        await Get<ConsoleConfigDistribution>().PassAsync(default);
        Assert.False(StatusOf(gatewayId).Behind, StatusOf(gatewayId).ToString());
        Assert.False(StatusOf(runnerId).Behind, StatusOf(runnerId).ToString());
        var (again, served) = await Get<ConsoleRelay>().CallAsConsoleAsync(Instance(gatewayId), ServerRole.Admin, HttpMethod.Get, "/api/v1/data-sources", null, default);
        Assert.True(again == 200, $"{again} {served}");
        Assert.Equal(["crm", "erp", "local"], served!["data_sources"]!.AsArray().Select(d => (string)d!["name"]!).Order(StringComparer.Ordinal).ToList());
    }
}
