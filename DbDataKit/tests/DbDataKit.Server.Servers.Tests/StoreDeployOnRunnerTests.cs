using System.Diagnostics;
using System.Text.Json.Nodes;
using DbDataKit.DataModel;
using DbDataKit.DataModel.Runner;
using DbDataKit.Lineage;
using DbDataKit.Runner;
using DbDataKit.Runner.Api;
using DbDataKit.Monitoring;
using DbDataKit.Scheduling;
using DbDataKit.State;
using EngineNames = DbDataKit.Dialect.EngineNames;
using RunOutcome = DbDataKit.Monitoring.RunOutcome;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// Plan 33 SC24, first slice, with the real programs: a Store model's tables deployed by a runner. The runtime package <c>dbdatastore-runtime</c> (the dbdatastore build output and the manifest of
/// <c>DbDataStore/scripts/runtime-manifest.sh</c>) and the model's definition package (<see cref="ModelDeployPackage"/>) are installed on a runner process, the slot <c>storage</c> is bound to a connection of the runner whose login
/// is in the runner's environment, and the manual task <c>deploy</c> is run: a dry run changes nothing, a deploy creates the model's tables, a second version of the model adds a column by an expand, and a version that would
/// drop a column is refused and changes nothing. <c>deploy</c> and <c>contract</c> create, alter and drop tables: the runner refuses them from its command line, and runs them when a person approved their statements on the
/// console it joined, which signs them (Design: docs/agent-tools.md#the-runners-tools). SQL Server and PostgreSQL.
/// </summary>
public sealed class StoreDeployOnRunnerTests
{
    private const string Channel = "dev";
    private const string PasswordVariable = "DBDATAKIT_TEST_SC24_PASSWORD";

    public static TheoryData<string> Engines => [EngineNames.SqlServer, EngineNames.Postgres];

    private static string Model(string extra = "") => $$"""
        schemaVersion: 2
        name: sales
        storage: {connection: storedb}
        entities:
          territory:
            key: [code]
            attributes:
              code: {type: VARCHAR(10)}
              name: {type: VARCHAR(100)}{{extra}}
          region:
            key: [code]
            attributes:
              code: {type: VARCHAR(10)}
        """;

    private static string ConnectionFile(string engine, TestStateLogin login) => engine == EngineNames.SqlServer
        ? $"schema: connection/1\nname: storedb\nengine: sqlserver\nconnection_string: 'Server={login.HostAndPort()};Database={login.Database}'\ntls: {{ encrypt: false, trust_server_certificate: true }}\nauth: {{ mode: sql, user: {login.User}, password_secret: 'env:{PasswordVariable}' }}\n"
        : $"schema: connection/1\nname: storedb\nengine: postgres\nconnection_string: 'Host={login.Host};Port={login.Port};Database={login.Database}'\ntls: {{ encrypt: false }}\nauth: {{ mode: sql, user: {login.User}, password_secret: 'env:{PasswordVariable}' }}\n";

    /// <summary>The columns of the schema <c>sales</c>, as <c>table.column</c>.</summary>
    private static async Task<List<string>> ColumnsAsync(TestStateDatabase database)
    {
        await using var c = database.OpenConnection();
        await using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT table_name, column_name FROM information_schema.columns WHERE table_schema = 'sales' ORDER BY table_name, column_name";
        var found = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync()) found.Add($"{reader.GetString(0)}.{reader.GetString(1)}");
        return found;
    }

    private static async Task<string> ManifestOfRuntimeAsync()
    {
        var info = new ProcessStartInfo("bash") { RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add(Path.Combine(Programs.RepositoryRoot, "DbDataStore", "scripts", "runtime-manifest.sh"));
        info.ArgumentList.Add(OperatingSystem.IsWindows() ? "win-x64" : "linux-x64");
        info.ArgumentList.Add("1.0.0");
        using var process = Process.Start(info)!;
        var text = await process.StandardOutput.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, await process.StandardError.ReadToEndAsync());
        return text;
    }

    private static void Copy(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task A_models_tables_are_deployed_by_a_runner_task_dry_run_first_then_created_then_expanded_and_a_removal_is_the_contract_task_of_the_approved_plan(string engine)
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the runtime manifest is made by a bash script");
        var root = Path.Combine(Path.GetTempPath(), "ddk-e2e-sc24-" + Guid.NewGuid().ToString("N")[..8]);
        using var database = TestStateDatabase.Create(engine);
        RealProcess? server = null;
        Microsoft.AspNetCore.Builder.WebApplication? console = null;
        HttpClient? http = null;
        try
        {
            var runner = Programs.Runner;
            var runnerDirectory = Path.Combine(root, "runner");
            Directory.CreateDirectory(Path.Combine(runnerDirectory, "connections"));
            File.WriteAllText(Path.Combine(runnerDirectory, "connections", "storedb.yaml"), ConnectionFile(engine, database.Login));

            // the runtime: the dbdatastore-runtime build output under bin/, the manifest the script writes
            var runtime = Path.Combine(root, "runtime");
            Copy(Programs.StoreBuildOutput, Path.Combine(runtime, "files", "bin"));
            File.WriteAllText(Path.Combine(runtime, "package.yaml"), await ManifestOfRuntimeAsync());
            await RealProcess.RunAsync(runner, "package", "install", Path.Combine(runtime, "package.yaml"), Path.Combine(runtime, "files"), "--channel", Channel, "--repo", runnerDirectory);

            // the model's package, and its storage slot bound to the runner's connection
            async Task InstallAsync(string modelText, string folder)
            {
                var problems = new List<string>();
                var built = ModelDeployPackage.Build(modelText, problems);
                Assert.True(built is not null, string.Join("\n", problems));
                var directory = Path.Combine(root, folder);
                ModelDeployPackage.Write(built!, directory);
                await RealProcess.RunAsync(runner, "package", "install", Path.Combine(directory, "package.yaml"), Path.Combine(directory, "files"), "--channel", Channel, "--repo", runnerDirectory);
            }

            // the binding first: a version whose write slot has no binding in the channel is not served
            var package = ModelPackage.NameOf("sales");
            var state = TestFolderStates.For(runnerDirectory).Open(RunnerNames.EngineModules, new StateScope(Group: "main", Service: RunnerNames.ServiceId));
            RunnerConfigCopyApi.UseBindings(state, RunnerConfigCopyApi.Open(runnerDirectory));   // the runner's bindings.yaml, which the command line reads
            new RunnerPublishing(state).Bind(package, Channel, new Dictionary<string, string> { [ModelDeploySlots.StorageSlot] = "storedb" }, null, RunnerActor.Local());
            await InstallAsync(Model(), "v1");

            // the console the runner joins: a person approves the statements of a run there
            var consoleDirectory = Path.Combine(root, "console");
            Directory.CreateDirectory(consoleDirectory);
            console = TestConsole.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0")), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"),
                configure: DbDataKit.Server.Tests.TestHome.In(consoleDirectory));
            await console.StartAsync();
            await Programs.PairAsync(console, runner, "runner", runnerDirectory, DbDataKit.Web.Trust.ServerRole.Admin);

            var password = database.Login.Password;
            (server, var url) = await RealProcess.StartRunnerAsync(runner, runnerDirectory, environment: new Dictionary<string, string> { [PasswordVariable] = password });
            var joined = await Programs.JoinedAsync(console, url, server);
            var ana = TestPeople.Create(console.Services, "Ana", ConsoleRole.Admin, "ana@example.com", emailVerified: true);
            var session = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<ISessionStore>(console.Services).Create(ana.Id).Id;
            http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(console.Urls.First()) };
            // the console's graph has the entity tables and their columns, named by the connection the channel binds to the slot storage
            using (var request = new HttpRequestMessage(HttpMethod.Get, "/api/lineage?refresh=true"))
            {
                request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
                using var response = await http.SendAsync(request);
                var body = await response.Content.ReadAsStringAsync();
                Assert.True(response.IsSuccessStatusCode, body);
                var lineage = LineageJson.Read(JsonNode.Parse(body));
                var bound = DbDataKit.Connections.ConnectionDefinitionLoader.LoadDatabaseConnection(ConnectionFile(engine, database.Login), "storedb.yaml").Definition!;
                foreach (var (entity, attributes) in new[] { ("territory", new[] { "code", "name" }), ("region", ["code"]) })
                {
                    var table = LineageIdentity.Dataset(bound, "sales", entity);
                    Assert.True(lineage.Node(table.ToString()) is not null, body);
                    foreach (var attribute in attributes) Assert.True(lineage.Node(LineageIdentity.Column(bound, table, attribute)) is not null, body);
                }
            }

            var runs = new RunStore(state, RunnerNames.EngineService);
            var job = $"{package}/{Channel}/{ModelDeployPackage.DeployTask}";

            var contractJob = $"{package}/{Channel}/{ModelDeployPackage.ContractTask}";
            // the deploy's statements, as its newest dry run reported them: what the person reads and approves
            string DeployStatements() => (string)JsonNode.Parse(new StepStore(state, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(state, new DbDataKit.Runner.TaskRef(package, Channel, ModelDeployPackage.DeployTask))).Recent("deploy-report", 1, null, null).Single().ResultJson!)!["statementText"]!;
            // a dry run, then the deploy of the statements it reported, approved on the console
            async Task<RunOutcome> DeployAsync()
            {
                Assert.True(await RunAsync(job, ["--dry-run"]) == RunOutcome.Succeeded, Logs());
                return await ApprovedAsync(job, ModelDeployPackage.DeployTask, DeployStatements());
            }
            Task<RunOutcome> RunAsync(string which, params string[] inputs) => WaitForRunAsync(which, () => RealProcess.RunAsync(runner, ["tasks", "run", which, .. inputs, "--repo", runnerDirectory]));
            // the console's route of a run whose statements the person approved: the console signs them and the runner checks them
            Task<RunOutcome> ApprovedAsync(string which, string task, string statements, Dictionary<string, string>? inputs = null) => WaitForRunAsync(which, async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/runner-runs/{Uri.EscapeDataString(joined.InstanceId)}/{package}/{Channel}/{task}");
                request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
                request.Content = System.Net.Http.Json.JsonContent.Create(new { approved = true, statements, inputs = inputs ?? [] });
                using var response = await http.SendAsync(request);
                Assert.True(response.StatusCode == System.Net.HttpStatusCode.Accepted, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
                return "";
            });
            async Task<RunOutcome> WaitForRunAsync(string which, Func<Task<string>> start)
            {
                var before = runs.Read(DbDataKit.Runner.TaskDeployments.RunsOf(state, DbDataKit.Runner.TaskRef.Parse(which), RunnerNames.EngineService)).Count;
                await start();
                var until = DateTime.UtcNow.AddSeconds(120);
                while (DateTime.UtcNow < until)
                {
                    var all = runs.Read(DbDataKit.Runner.TaskDeployments.RunsOf(state, DbDataKit.Runner.TaskRef.Parse(which), RunnerNames.EngineService));
                    if (all.Count > before && all[0].Run.Outcome is not RunOutcome.Running and var done) return done;
                    await Task.Delay(500);
                }
                Assert.Fail($"The {which} run did not end within 120 s.\n{server.Output}\n{Logs(which)}");
                return RunOutcome.Failed;
            }

            string Logs(string? which = null) => string.Join("\n", runs.Read(DbDataKit.Runner.TaskDeployments.RunsOf(state, DbDataKit.Runner.TaskRef.Parse(which ?? job), RunnerNames.EngineService)).Take(1).SelectMany(r => runs.Logs(r.Id, limit: 80)).Select(l => $"[{l.Level}] {l.Message}"));
            // the newest report of the contract task, as the Runner's steps route serves it
            JsonNode ContractReport() => JsonNode.Parse(new StepStore(state, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(state, new DbDataKit.Runner.TaskRef(package, Channel, ModelDeployPackage.ContractTask))).Recent("contract-report", 1, null, null).Single().ResultJson!)!;

            // the runner's command line does not start a task that creates tables: it starts only from the console, after a person approved its statements
            var (exit, refused) = await RealProcess.RunToEndAsync(runner, "tasks", "run", job, "--repo", runnerDirectory);
            Assert.True(exit != 0, refused);
            Assert.Contains("only from the console after a person approves its statements", refused, StringComparison.Ordinal);

            // a dry run says what it would do and changes nothing
            Assert.True(await RunAsync(job, "--dry-run") == RunOutcome.Succeeded, Logs());
            Assert.Empty(await ColumnsAsync(database));
            Assert.Contains("CREATE TABLE", DeployStatements(), StringComparison.OrdinalIgnoreCase);

            // statements the person did not read: the console signs them, the task finds they are not what it would run, and changes nothing
            Assert.True(await ApprovedAsync(job, ModelDeployPackage.DeployTask, "CREATE TABLE sales.other (id int)") == RunOutcome.Failed);
            Assert.Contains("not the ones the person approved", Logs(), StringComparison.Ordinal);
            Assert.Empty(await ColumnsAsync(database));

            // the deploy creates the model's tables
            Assert.True(await DeployAsync() == RunOutcome.Succeeded, Logs());
            var created = await ColumnsAsync(database);
            Assert.Contains("territory.code", created);
            Assert.Contains("territory.name", created);
            Assert.Contains("region.code", created);

            // a second version with a new attribute: the deploy expands, adding the column
            await InstallAsync(Model("\n      manager: {type: VARCHAR(50)}"), "v2");
            Assert.True(await DeployAsync() == RunOutcome.Succeeded, Logs());
            Assert.Contains("territory.manager", await ColumnsAsync(database));

            // a version without `name` is not removed by a deploy: it is noted and left (a contract step is planned on its own); the table keeps the column
            await InstallAsync(Model().Replace("\n      name: {type: VARCHAR(100)}", ""), "v3");
            Assert.True(await DeployAsync() == RunOutcome.Succeeded, Logs());
            Assert.Contains("territory.name", await ColumnsAsync(database));

            // the preflight, read only: the deploy's dry run says nothing is missing and nothing stands in its way; the contract's plan is told, to be approved on its own
            var preflightJob = $"{package}/{Channel}/{DbDataKit.Runner.Preflight.TaskName}";
            Assert.True(await RunAsync(preflightJob) == RunOutcome.Succeeded, Logs(preflightJob));
            var parts = new StepStore(state, DbDataKit.Runner.TaskDeployments.ProgressKeyOf(state, new DbDataKit.Runner.TaskRef(package, Channel, DbDataKit.Runner.Preflight.TaskName))).Recent(DbDataKit.Runner.Preflight.StepName, 10, null, null).Select(st => JsonNode.Parse(st.ResultJson!)!).ToList();
            Assert.Equal(["contract sales", "deploy sales"], parts.Select(p => (string?)p["part"]).Order(StringComparer.Ordinal));
            var findings = DbDataKit.Runner.Preflight.Findings(parts);
            Assert.DoesNotContain(findings, f => f.Severity == DbDataKit.Runner.Preflight.Error);
            Assert.Contains(findings, f => f.Message.StartsWith("The contract plan ", StringComparison.Ordinal) && f.Message.Contains("2 step(s)", StringComparison.Ordinal));
            Assert.Contains("territory.name", await ColumnsAsync(database));

            // the contract task: its dry run reads the plan (the column to drop, as the lineage graph names it, and the plan's hash), changing nothing
            Assert.True(await RunAsync(contractJob, "--dry-run") == RunOutcome.Succeeded, Logs(contractJob));
            var plan = ContractReport();
            Assert.True((bool)plan["dryRun"]!);
            Assert.False((bool)plan["applied"]!);
            var hash = (string)plan["hash"]!;
            // v3 has neither `name` nor v2's `manager`: both are dropped, each named as the lineage graph names a column
            var dropped = plan["dropped"]!.AsArray().Select(d => ((string)d!["columnId"]!).ToLowerInvariant()).Order(StringComparer.Ordinal).ToList();
            Assert.Collection(dropped, d => Assert.EndsWith(".territory#manager", d), d => Assert.EndsWith(".territory#name", d));
            Assert.Contains("territory.name", await ColumnsAsync(database));
            var statements = (string)plan["statementText"]!;
            // the runner's command line does not run the plan, even with its hash
            Assert.Contains("only from the console after a person approves its statements",
                (await RealProcess.RunToEndAsync(runner, "tasks", "run", contractJob, "approve=" + hash, "--repo", runnerDirectory)).Output, StringComparison.Ordinal);
            // an approval of another plan fails the run and changes nothing
            Assert.True(await ApprovedAsync(contractJob, ModelDeployPackage.ContractTask, statements, new() { ["approve"] = new string('0', 64) }) == RunOutcome.Failed);
            Assert.Contains("territory.name", await ColumnsAsync(database));
            // the approved plan runs: the column is dropped
            Assert.True(await ApprovedAsync(contractJob, ModelDeployPackage.ContractTask, statements, new() { ["approve"] = hash }) == RunOutcome.Succeeded, Logs(contractJob));
            Assert.True((bool)ContractReport()["applied"]!);
            var contracted = await ColumnsAsync(database);
            Assert.DoesNotContain("territory.name", contracted);
            Assert.DoesNotContain("territory.manager", contracted);
            Assert.Contains("territory.code", contracted);

            // the login is in no log line of the runs or the runner
            Assert.DoesNotContain(password, server.Output);
            Assert.DoesNotContain(password, Logs());
            Assert.DoesNotContain(password, Logs(contractJob));
        }
        finally
        {
            http?.Dispose();
            if (console is not null) { await console.StopAsync(); await console.DisposeAsync(); }
            if (server is not null) await server.DisposeAsync();
            TestFolders.Delete(root);
        }
    }
}
