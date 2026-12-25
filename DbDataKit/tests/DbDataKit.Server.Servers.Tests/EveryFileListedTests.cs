using System.Net;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using DbDataKit.Recovery;
using DbDataKit.Runner;
using DbDataKit.Scheduling;
using DbDataKit.Server.Tests;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataWorkspace.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// Every file and folder a service writes is in the suite's list of kept files (<see cref="RecoveryFiles"/>), with how it is backed up. The console
/// and a Workspace run in this process, a Gateway and a Runner from their built output, each on a folder of its own. The Gateway and the Runner join
/// by a token, the console sends each its copy of the configuration, a package is published to the Runner and its task runs, and a project with a
/// workspace is made on the Workspace. Then each service's folder and the shared logs folder are walked, and any path the list does not name fails the test with its name, so new
/// code that writes a new file has to say how it is backed up.
/// Design: docs/backup-and-recovery.md#every-file-and-folder-and-its-backup
/// </summary>
public sealed class EveryFileListedTests : IAsyncLifetime
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ddk-e2e-files-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<RealProcess> started = [];
    private WebApplication? console;
    private WebApplication? workspace;

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        if (console is not null) { await console.StopAsync(); await console.DisposeAsync(); }
        if (workspace is not null) { await workspace.StopAsync(); await workspace.DisposeAsync(); }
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
    public async Task Every_path_the_services_write_while_they_join_copy_publish_and_run_is_in_the_list_with_its_backup_kind()
    {
        var (consoleDirectory, gatewayDirectory, runnerDirectory, workspaceDirectory) =
            (Path.Combine(root, "console"), Path.Combine(root, "gateway"), Path.Combine(root, "runner"), Path.Combine(root, "workspace"));
        Directory.CreateDirectory(Path.Combine(gatewayDirectory, "config"));
        File.WriteAllText(Path.Combine(gatewayDirectory, "config", "server.yaml"), "schemaVersion: 2\ntls: { mode: selfSigned }\n");
        Directory.CreateDirectory(runnerDirectory);
        Directory.CreateDirectory(workspaceDirectory);
        console = TestConsole.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0")), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"),
            configure: TestHome.In(consoleDirectory));
        await console.StartAsync();
        var relay = Get<ConsoleRelay>();

        // a Gateway and a Runner join by their tokens
        await Programs.PairAsync(console, Programs.Gateway, "gateway", gatewayDirectory, ServerRole.Admin, group: "edge");
        var (gateway, gatewayUrl) = await RealProcess.StartGatewayAsync(gatewayDirectory);
        started.Add(gateway);
        await Programs.JoinedAsync(console, gatewayUrl, gateway);
        await Programs.PairAsync(console, Programs.Runner, "runner", runnerDirectory, ServerRole.Admin, group: "main");
        RealProcess.RunnerChannels(runnerDirectory, "prod", "dev");
        var (runner, runnerUrl) = await RealProcess.StartRunnerAsync(Programs.Runner, runnerDirectory);
        started.Add(runner);
        var runnerServer = await Programs.JoinedAsync(console, runnerUrl, runner);

        // a Workspace in this process, joined
        workspace = TestConsole.Build(new WorkspaceSettings(workspaceDirectory, new Uri("https://127.0.0.1:0")), WorkspaceServer.Certificate(workspaceDirectory), _ => { });
        await workspace.StartAsync();
        var workspaceServer = await TestJoins.WorkspaceAsync(console, workspace, workspaceDirectory, ServerRole.Admin | ServerRole.Author, "Workspace");

        // the console takes each server's files in and sends each its copy, and the Runner then lists the Gateway its group is linked to
        var distribution = Get<ConsoleConfigDistribution>();
        await WaitAsync(async () =>
        {
            await distribution.PassAsync(default);
            var (status, body) = await relay.CallAsConsoleAsync(runnerServer, ServerRole.Viewer, HttpMethod.Get, "/api/v1/gateways", null, default);
            return status == 200 && body?["gateways"]?.AsArray() is { Count: 1 } list ? list[0] : null;
        }, "the Runner to list the linked Gateway", runner, gateway);

        // a package published to the Runner's dev channel, allowed to run without the sandbox, and a run of its task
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
            new BuiltAgainst("10.0", null, "dbdatakit.runner.v1"), [new PackageTask("ok", new TaskEntry("T"), new Schedule(), [], [], [], ProgressDeclaration.Empty, TaskLimits.None, [], [])]));
        var (published, publishBody) = await relay.CallAsAsync(runnerServer, ana.Id, ana.DisplayName, HttpMethod.Put, "/api/v1/definitions/integration/sample",
            new JsonObject { ["manifest"] = manifest, ["channel"] = "dev", ["mode"] = "serve", ["artifacts"] = files }, default);
        Assert.True(published is >= 200 and < 300, $"{published} {publishBody?.ToJsonString()}");
        var (allowed, why) = await relay.CallAsAsync(runnerServer, ana.Id, ana.DisplayName, HttpMethod.Put, "/api/v1/run-without-sandbox",
            new JsonObject { ["package"] = "sample", ["channel"] = "dev", ["version"] = 1, ["confirm"] = true }, default);
        Assert.True(allowed == 200, $"{allowed} {why}");
        await WaitAsync(async () =>
        {
            var (queued, body) = await relay.CallAsAsync(runnerServer, ana.Id, ana.DisplayName, HttpMethod.Post, "/api/v1/tasks/sample/dev/ok/run", new JsonObject(), default);
            return queued == 202 ? body : null;
        }, "the Runner to take a run of ok", runner);
        await WaitAsync(async () =>
        {
            var (status, body) = await relay.CallAsAsync(runnerServer, ana.Id, ana.DisplayName, HttpMethod.Get, "/api/v1/runs?package=sample", null, default);
            return status == 200 && body?["runs"]?.AsArray().FirstOrDefault(r => (string?)r?["outcome"] is not (null or "running" or "queued")) is { } done ? done : null;
        }, "the run of ok to end", runner);

        // a project and a workspace of it on the Workspace
        var (made, project) = await relay.CallAsAsync(workspaceServer, ana.Id, ana.DisplayName, HttpMethod.Post, "/api/v1/projects", new JsonObject { ["id"] = "orders", ["kind"] = "sync" }, default);
        Assert.True(made == 201, $"{made} {project?.ToJsonString()}");
        var (opened, work) = await relay.CallAsAsync(workspaceServer, ana.Id, ana.DisplayName, HttpMethod.Post, "/api/v1/projects/orders/workspaces", new JsonObject { ["name"] = "first" }, default);
        Assert.True(opened == 201, $"{opened} {work?.ToJsonString()}");

        // each service, run as a process here, keeps its data folder and its volume in one folder
        var unlisted = new List<string>();
        foreach (var (service, folder) in new[] { ("console", consoleDirectory), ("gateway", gatewayDirectory), ("runner", runnerDirectory), ("workspace", workspaceDirectory) })
            unlisted.AddRange(RecoveryFiles.Unlisted(service, folder, RecoveryPlace.DataFolder, RecoveryPlace.Volume).Select(p => $"{service}: {p}"));
        // the machine's shared logs folder, beside the services' folders here as in an install
        var logs = DbDataKit.Hosting.Startup.SuiteServices.LogsRootFor(DbDataKit.Hosting.Startup.SuiteServices.Gateway, gatewayDirectory);
        Assert.True(Directory.Exists(logs), $"the shared logs folder {logs} was not made");
        unlisted.AddRange(RecoveryFiles.Unlisted(RecoveryFiles.Logs, logs, RecoveryPlace.LogsFolder).Select(p => $"logs: {p}"));
        Assert.True(unlisted.Count == 0, "These paths are in no entry of RecoveryFiles.All, which says how each is backed up; add each to the list:\n" + string.Join("\n", unlisted));
    }
}
