using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DbDataKit.Runner;
using DbDataKit.Scheduling;
using DbDataKit.State;
using DbDataKit.Server.Tests;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// A run on a Runner clears what its linked Gateway serves of the dataset it wrote, with the real programs and no pairing made by hand: a console in this
/// process, and a Gateway and a Runner started from their built output, each joining by a token. The console links the two groups by default; the
/// Gateway serves a semantic model over the table <c>dbo.orders</c> of its data source <c>erp</c>. A task that reports writing that table tells the
/// Gateway at the address the link gave the Runner, with the Runner's suite certificate, and the Gateway clears the cache datasets that read the table.
/// </summary>
public sealed class DataChangedOverLinkTests : IAsyncLifetime
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ddk-e2e-changed-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<RealProcess> started = [];
    private WebApplication? console;

    /// <summary>The table the test package's task <c>reports</c> says it wrote, as the Gateway's data source names it: server <c>wh</c>, database <c>Sales</c>.</summary>
    private const string Orders = "sqlserver://wh/Sales.dbo.orders";

    /// <summary>A semantic model whose one table is <c>dbo.orders</c> of the source the Gateway serves as <c>erp</c>; nothing connects to it, the Gateway's lineage graph only names it.</summary>
    private const string Catalog = """
        version: "0.3"
        name: shop
        timezone: UTC
        sources:
          sqlserver_sales: {kind: sqlserver, dialects: [TSQL, DUCKDB]}
        tables:
          - name: orders
            x_source: sqlserver_sales
            source: dbo.orders
            columns:
              - {name: customer, datatype: String, expression: {dialects: [{dialect: ANSI_SQL, expression: customer}]}}
        dimensions:
          orders:
            attributes:
              customer:
                type: string
                bindings:
                  sqlserver_sales: {table: orders, column: customer}
        measures:
          orders.count:
            type: integer
            source: sqlserver_sales
            agg: count
            of: {table: orders, column: customer}
            semantics: {grain: [orders.customer], rollup: {default: none}, spread: blank, status: governed}
        """;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (console is not null) { await console.StopAsync(); await console.DisposeAsync(); }
        foreach (var program in started) await program.DisposeAsync();
        TestFolders.Delete(root);
    }

    private T Get<T>() where T : notnull => console!.Services.GetRequiredService<T>();

    private static async Task<T> WaitAsync<T>(Func<Task<T?>> probe, string what, params RealProcess[] processes) where T : class
    {
        var until = DateTime.UtcNow.AddSeconds(90);
        while (DateTime.UtcNow < until)
        {
            if (await probe() is { } found) return found;
            await Task.Delay(500);
        }
        throw new TimeoutException($"Waited 90 s for {what}.\n{string.Join("\n", processes.Select(p => p.Output))}");
    }

    [Fact]
    public async Task A_run_on_the_runner_clears_the_linked_gateways_cache_for_the_dataset_it_wrote_with_no_pairing_made_by_hand()
    {
        var (consoleDirectory, gatewayDirectory, runnerDirectory) = (Path.Combine(root, "console"), Path.Combine(root, "gateway"), Path.Combine(root, "runner"));
        Directory.CreateDirectory(Path.Combine(gatewayDirectory, "config"));
        File.WriteAllText(Path.Combine(gatewayDirectory, "config", "server.yaml"), "schemaVersion: 2\ntls: { mode: selfSigned }\n");
        File.WriteAllText(Path.Combine(gatewayDirectory, "shop.yaml"), Catalog);
        Directory.CreateDirectory(runnerDirectory);
        console = TestConsole.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0")), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"),
            configure: TestHome.In(consoleDirectory));
        await console.StartAsync();
        var distribution = Get<ConsoleConfigDistribution>();
        var relay = Get<ConsoleRelay>();

        // a Gateway of group edge serving the model over erp, and a Runner of group main; each joins by its token, and nobody links them
        await Programs.PairAsync(console, Programs.Gateway, "gateway", gatewayDirectory, ServerRole.Admin, group: "edge");
        var (gateway, gatewayUrl, _) = await RealProcess.StartGatewayWithPublicAsync(gatewayDirectory, [
            "--Gateway:DataSources:erp:Provider=sqlserver", "--Gateway:DataSources:erp:ConnectionString=Server=wh;Database=Sales;Integrated Security=true",
            "--Gateway:DataSources:erp:Everyone=true", "--Gateway:Semantic:Models:0:Catalog=shop.yaml", "--Gateway:Semantic:Models:0:Sources:sqlserver_sales=erp"]);
        started.Add(gateway);
        var gatewayServer = await Programs.JoinedAsync(console, gatewayUrl, gateway);
        await Programs.PairAsync(console, Programs.Runner, "runner", runnerDirectory, ServerRole.Admin, group: "main");
        RealProcess.RunnerChannels(runnerDirectory, "prod", "dev");
        var (runner, runnerUrl) = await RealProcess.StartRunnerAsync(Programs.Runner, runnerDirectory);
        started.Add(runner);
        var runnerServer = await Programs.JoinedAsync(console, runnerUrl, runner);

        // the console links the groups once it has taken in the Runner's files, and the Runner's copy then names the Gateway
        await WaitAsync(async () =>
        {
            await distribution.PassAsync(default);
            var (status, body) = await relay.CallAsConsoleAsync(runnerServer, ServerRole.Viewer, HttpMethod.Get, "/api/v1/gateways", null, default);
            return status == 200 && body?["gateways"]?.AsArray() is { Count: 1 } list ? list[0] : null;
        }, "the Runner to list the linked Gateway", runner, gateway);

        // the Gateway's graph holds the table as the task names it, reached by what it serves
        var (graphStatus, graph) = await relay.CallAsConsoleAsync(gatewayServer, ServerRole.Admin, HttpMethod.Get, "/api/v1/lineage", null, default);
        Assert.True(graphStatus == 200, $"{graphStatus} {graph?.ToJsonString()}");
        Assert.Contains(graph!["nodes"]!.AsArray(), n => (string?)n!["id"] == Orders);

        // the test package goes to the Runner's dev channel as an administrator, runs outside the sandbox there, and its task reports runs
        var ana = TestPeople.Create(console.Services, "Ana", ConsoleRole.Admin, "ana@example.com", emailVerified: true);
        var files = new JsonArray();
        foreach (var file in Directory.EnumerateFiles(Programs.TestPackageBuildOutput).Where(f => f.EndsWith(".dll", StringComparison.Ordinal) || f.EndsWith(".json", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            var bytes = await File.ReadAllBytesAsync(file);
            var sha = Convert.ToHexStringLower(SHA256.HashData(bytes));
            using var uploaded = await relay.SendAsAsync(runnerServer, ana.Id, ana.DisplayName, HttpMethod.Put, $"api/v1/artifacts/{sha}", new ByteArrayContent(bytes), default);
            Assert.True(uploaded.IsSuccessStatusCode, $"{file}: {uploaded.StatusCode} {await uploaded.Content.ReadAsStringAsync()}");
            files.Add(new JsonObject { ["path"] = Path.GetFileName(file), ["sha256"] = sha, ["size"] = bytes.LongLength });
        }
        var manifest = PackageManifestWriter.Write(new PackageManifest("sample", null, new PackageLaunch(LaunchKind.Assembly, Assembly: "DbDataKit.Runner.TestPackage.dll"),
            new BuiltAgainst("10.0", null, "dbdatakit.runner.v1"), [new PackageTask("reports", new TaskEntry("T"), new Schedule(), [], [], [], ProgressDeclaration.Empty, TaskLimits.None, [], [])]));
        var (published, publishBody) = await relay.CallAsAsync(runnerServer, ana.Id, ana.DisplayName, HttpMethod.Put, "/api/v1/definitions/integration/sample",
            new JsonObject { ["manifest"] = manifest, ["channel"] = "dev", ["mode"] = "serve", ["artifacts"] = files }, default);
        Assert.True(published is >= 200 and < 300, $"{published} {publishBody?.ToJsonString()}");
        var (allowed, why) = await relay.CallAsAsync(runnerServer, ana.Id, ana.DisplayName, HttpMethod.Put, "/api/v1/run-without-sandbox",
            new JsonObject { ["package"] = "sample", ["channel"] = "dev", ["version"] = 1, ["confirm"] = true }, default);
        Assert.True(allowed == 200, $"{allowed} {why}");
        await WaitAsync(async () =>
        {
            var (queued, body) = await relay.CallAsAsync(runnerServer, ana.Id, ana.DisplayName, HttpMethod.Post, "/api/v1/tasks/sample/dev/reports/run", new JsonObject(), default);
            return queued == 202 ? body : null;
        }, "the Runner to take a run of reports", runner);

        // the Runner told the Gateway, which serves what reads the table, so it cleared it: the Gateway heard the Runner, and nothing was ignored
        var events = await WaitAsync(async () =>
        {
            var (status, body) = await relay.CallAsConsoleAsync(gatewayServer, ServerRole.Viewer, HttpMethod.Get, "/api/v1/cache", null, default);
            return status == 200 && body?["events"] is { } heard && (long?)heard["received"] >= 1 ? heard : null;
        }, "the Gateway to hear that the table changed", runner, gateway);
        Assert.Equal(("runner", Orders, 0L), ((string?)events["last_product"], (string?)events["last_dataset"], (long)events["ignored"]!));
        var (_, links) = await relay.CallAsConsoleAsync(runnerServer, ServerRole.Viewer, HttpMethod.Get, "/api/v1/gateways", null, default);
        var notifications = links!["notifications"]!;
        Assert.True((long)notifications["sent"]! >= 1 && (long)notifications["not_served"]! == 0 && (long)notifications["failed"]! == 0, notifications.ToJsonString());

        // and the Runner holds no pairing of its own: the command that made one is not a command
        var (command, exit) = await RealProcess.StartUntilItEndsAsync(() => RealProcess.Start(Programs.Runner, ["gateway", "add", gatewayUrl.AbsoluteUri, "--code", "AAAAA-AAAAA"]), TimeSpan.FromSeconds(60));
        started.Add(command);
        var said = command.Output;
        Assert.True(exit == 2, $"`gateway add` exited {exit}:\n{said}");
        Assert.Contains("'gateway' is not a command", said);
    }
}
