using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Secrets;
using DbDataKit.Server;
using DbDataKit.Authoring.Server;
using DbDataKit.Build.Core;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataWorkspace.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// The replication mappings a Build refresh runs before the models that read their tables, with every program real (Design: DbDataBuild/DESIGN.md#107-mapping-runs-in-a-refresh): one workspace on a Workspace server in
/// this process holds a Sync project (<c>erp-sync</c>: the periodic replication <c>erp</c> with the mapping <c>orders</c>, the continuous replication <c>live</c> with the mapping <c>events</c>, PostgreSQL to PostgreSQL) and a
/// Build project (<c>sales-dw</c>) whose models name those mappings; the console deploys both builds to <c>prod</c> on a real runner that has both runtime packages, and the refresh task of the Build package is run there.
/// The mapping's run ends before the model that reads its table loads; with the replication's own run going, the start waits for it and then runs the mapping; a failing mapping skips the model that reads it, naming the
/// mapping, and the rest loads; the continuous replication's table is read with no run of it.
/// </summary>
public sealed class MappingRunsInRefreshTests : IAsyncLifetime
{
    private const string Channel = "prod";
    private const string SyncProject = "erp-sync";
    private const string BuildProject = "sales-dw";
    private const string SyncFolder = "sync";
    private const string BuildFolder = "dw";
    private const string RefreshTask = "warehouse-default";

    private readonly string root = Path.Combine(Path.GetTempPath(), "ddk-mapping-runs-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string sourceDatabase = "mr_src_" + Guid.NewGuid().ToString("N")[..10];
    private readonly string warehouseDatabase = "mr_dw_" + Guid.NewGuid().ToString("N")[..10];
    private readonly List<string> databases = [];
    private readonly List<string> steps = [];
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private string postgres = null!;
    private WebApplication? console;
    private WebApplication? workspace;
    private RealProcess? runner;
    private HttpClient? http;
    private string personId = null!;
    private string runnerId = null!;
    private string workspaceId = null!;

    private static string SyncPackage => PackageArtifacts.NameOf(SyncProject);

    private static string BuildPackage => PackageArtifacts.NameOf(BuildProject);

    private void Step(string what) => steps.Add($"{clock.Elapsed.TotalSeconds:0.0} s: {what}");

    public async ValueTask InitializeAsync()
    {
        if (Environment.GetEnvironmentVariable("DBDATAKIT_TEST_POSTGRES") is not { Length: > 0 } engine)
        {
            Assert.Skip("set DBDATAKIT_TEST_POSTGRES (testenv/testenv.sh up postgres; eval \"$(testenv/testenv.sh env dbdatakit)\") to run a refresh with its replication mappings on a real runner");
            return;
        }
        if (OperatingSystem.IsWindows()) Assert.Skip("the runtime manifest of Build is made by a bash script");
        postgres = engine;
        await CreateDatabasesAsync();
        Step("databases");

        // the runner, with both engines as runtime packages active in the channel before it starts
        var runnerDirectory = Path.Combine(root, "runner");
        Directory.CreateDirectory(runnerDirectory);
        await InstallRuntimeAsync(runnerDirectory, "sync-runtime", Programs.EngineBuildOutput, SyncRuntimeManifest());
        await InstallRuntimeAsync(runnerDirectory, "build-runtime", Programs.BuildRuntimeOutput, await BuildRuntimeManifestAsync());
        Step("runtime packages installed");

        // the connections the runner knows, each login a user and a password whose value is in the runner's environment: `tgt` is the Sync project's target, and the Build project's warehouse slot is bound to it too,
        // so the runner writes Build's login from the same user and password
        var login = new NpgsqlConnectionStringBuilder(postgres);
        var connections = Path.Combine(runnerDirectory, "connections");
        Directory.CreateDirectory(connections);
        File.WriteAllText(Path.Combine(connections, "src.yaml"), Connection("src", sourceDatabase));
        File.WriteAllText(Path.Combine(connections, "tgt.yaml"), Connection("tgt", warehouseDatabase));
        var environment = new Dictionary<string, string>
        {
            [EnvSecretProvider.VariableNameFor("dbdatakit:sync:connection:src")] = login.Password!,
            [EnvSecretProvider.VariableNameFor("dbdatakit:sync:connection:tgt")] = login.Password!,
        };

        var consoleDirectory = Path.Combine(root, "console");
        console = TestConsole.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0")), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"));
        await console.StartAsync();
        // a CI machine is slow to start an engine's process: the deploy waits for the preflight longer than a person's two minutes
        console.Services.GetRequiredService<ConsoleDeploys>().PreflightWait = TimeSpan.FromMinutes(5);
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(console.Urls.First()), Timeout = TimeSpan.FromMinutes(8) };
        personId = console.Services.GetRequiredService<IUserAccounts>().CreateUser("Ada Admin", null).Id;

        await Programs.PairAsync(console, Programs.Runner, "runner", runnerDirectory, ServerRole.Admin);
        Uri runnerUrl;
        (runner, runnerUrl) = await RealProcess.StartRunnerAsync(Programs.Runner, runnerDirectory, environment: environment);
        runnerId = (await Programs.JoinedAsync(console, runnerUrl, runner, "Runner")).InstanceId;
        Step("runner is up");

        var workspaceDirectory = Path.Combine(root, "workspace");
        Directory.CreateDirectory(workspaceDirectory);
        workspace = TestConsole.Build(new WorkspaceSettings(workspaceDirectory, new Uri("https://127.0.0.1:0")), WorkspaceServer.Certificate(workspaceDirectory), _ => { });
        await workspace.StartAsync();
        workspaceId = (await TestJoins.WorkspaceAsync(console, workspace, workspaceDirectory, ServerRole.Admin | ServerRole.Author | ServerRole.Approver, "Workspace")).InstanceId;
        Step("workspace is up");
    }

    public async ValueTask DisposeAsync()
    {
        http?.Dispose();
        if (console is not null) { await console.StopAsync(); await console.DisposeAsync(); }
        if (workspace is not null) { await workspace.StopAsync(); await workspace.DisposeAsync(); }
        if (runner is not null) await runner.DisposeAsync();
        try
        {
            NpgsqlConnection.ClearAllPools();
            await using var server = new NpgsqlConnection(postgres);
            await server.OpenAsync();
            foreach (var database in databases) await ExecAsync(server, $"DROP DATABASE IF EXISTS {database} WITH (FORCE)");
        }
        catch (Exception ex) when (ex is NpgsqlException or InvalidOperationException) { /* a scratch database left behind is untidy; its name carries a GUID */ }

        try
        {
            // the runner's cache holds read-only directories (0555): make them writable to delete them
            if (!OperatingSystem.IsWindows() && Directory.Exists(root))
                foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories))
                    File.SetUnixFileMode(directory, (UnixFileMode)0b111_111_101);
            TestFolders.Delete(root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // ---- the databases: the source tables of both replications, and the warehouse the replications write and the models are built in

    private string ConnectionString(string database) => new NpgsqlConnectionStringBuilder(postgres) { Database = database }.ConnectionString;

    private static async Task ExecAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 300;
        await command.ExecuteNonQueryAsync();
    }

    private async Task ExecAsync(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(ConnectionString(database));
        await connection.OpenAsync();
        await ExecAsync(connection, sql);
    }

    private async Task<long> CountAsync(string database, string table)
    {
        await using var connection = new NpgsqlConnection(ConnectionString(database));
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table}";
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private async Task CreateDatabasesAsync()
    {
        await using (var server = new NpgsqlConnection(postgres))
        {
            await server.OpenAsync();
            foreach (var database in new[] { sourceDatabase, warehouseDatabase })
            {
                await ExecAsync(server, $"CREATE DATABASE {database}");
                databases.Add(database);
            }
        }

        await ExecAsync(sourceDatabase, "CREATE TABLE public.orders_src (id integer PRIMARY KEY, name varchar(50) NOT NULL); CREATE TABLE public.events_src (id integer PRIMARY KEY, name varchar(50) NOT NULL);");
        // the replications' targets, and the tables of the models that read them (the project tracks nothing and checks nothing before a refresh, so the tables are made here rather than by a deploy)
        await ExecAsync(warehouseDatabase, """
            CREATE SCHEMA staging; CREATE SCHEMA marts;
            CREATE TABLE staging.orders (id integer PRIMARY KEY, name varchar(50) NOT NULL);
            CREATE TABLE staging.events (id integer PRIMARY KEY, name varchar(50) NOT NULL);
            CREATE TABLE marts.totals (id integer NOT NULL, name varchar(50) COLLATE "C" NOT NULL);
            CREATE TABLE marts.events (id integer NOT NULL, name varchar(50) COLLATE "C" NOT NULL);
            """);
    }

    private Task InsertAsync(string table, int from, int count) =>
        ExecAsync(sourceDatabase, $"INSERT INTO public.{table}_src (id, name) SELECT g, 'row-' || g FROM generate_series({from}, {from + count - 1}) AS g");

    // ---- the programs

    private string Connection(string name, string database)
    {
        var login = new NpgsqlConnectionStringBuilder(postgres);
        return $"""
            schema: connection/2
            name: {name}
            engine: postgres
            address:
              host: {login.Host}
              port: {login.Port}
              database: {database}
            auth:
              mode: sql
              user: {login.Username}
              password_secret: secret:dbdatakit:sync:connection:{name}
            extensions:
              sync:
                properties:
                  SslMode: Disable

            """;
    }

    private static string SyncRuntimeManifest() =>
        "schema: package/1\nname: dbdatasync-runtime\ndescription: \"The dbdatasync engine for the test\"\nruntime: true\nversion: \"" + Programs.SyncRuntimeVersion + "\"\nplatform: linux-x64\n" +
        "launch: { kind: executable, command: dotnet, args: [\"{runtime}/bin/dbdatasync-runtime.dll\"] }\nbuilt_against: { dotnet: \"10.0\", jobs: \"1\", protocol: dbdatakit.runner.v1 }\n";

    private static async Task<string> BuildRuntimeManifestAsync()
    {
        var info = new ProcessStartInfo("bash") { RedirectStandardOutput = true, RedirectStandardError = true };
        info.ArgumentList.Add(Path.Combine(Programs.RepositoryRoot, "DbDataBuild", "scripts", "runtime-manifest.sh"));
        info.ArgumentList.Add("linux-x64");
        info.ArgumentList.Add(ProductInfo.Version);
        info.ArgumentList.Add("--framework-dependent");
        using var process = Process.Start(info)!;
        var text = await process.StandardOutput.ReadToEndAsync();
        var errors = await process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, errors);
        return text;
    }

    private async Task InstallRuntimeAsync(string runnerDirectory, string folder, string output, string manifest)
    {
        var runtime = Path.Combine(root, folder);
        foreach (var file in Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(runtime, "files", "bin", Path.GetRelativePath(output, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
        File.WriteAllText(Path.Combine(runtime, "package.yaml"), manifest);
        await RealProcess.RunAsync(Programs.Runner, "package", "install", Path.Combine(runtime, "package.yaml"), Path.Combine(runtime, "files"), "--channel", Channel, "--repo", runnerDirectory);
    }

    // ---- calls, as the signed-in administrator

    private async Task<(HttpStatusCode Status, JsonNode? Body)> Call(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={console!.Services.GetRequiredService<ISessionStore>().Create(personId).Id}");
        if (body is JsonNode node) request.Content = new StringContent(node.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
        else if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http!.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length > 0 && text[0] is '{' or '[' ? JsonNode.Parse(text) : null);
    }

    private Task<(HttpStatusCode Status, JsonNode? Body)> Workspace(HttpMethod method, string path, object? body = null) => Call(method, $"/relay/{workspaceId}/api/v1{path}", body);

    private Task<(HttpStatusCode Status, JsonNode? Body)> Runner(HttpMethod method, string path, object? body = null) => Call(method, $"/relay/{runnerId}/api/v1{path}", body);

    private async Task<JsonNode> Ok(Task<(HttpStatusCode Status, JsonNode? Body)> call, string what, params HttpStatusCode[] expected)
    {
        expected = expected.Length == 0 ? [HttpStatusCode.OK] : expected;
        var (status, body) = await call;
        Assert.True(expected.Contains(status), $"{what}: {status} {body}\n{string.Join('\n', steps)}\n{Tail(runner?.Output ?? "")}");
        return body ?? new JsonObject();
    }

    private static string Tail(string text) => text.Length <= 6000 ? text : "..." + text[^6000..];

    private static string Text(JsonNode? node, string name) => (string?)node?[name] ?? "";

    /// <summary>The runner's runs of a task, newest first.</summary>
    private async Task<List<JsonNode>> RunsAsync(string package, string task) =>
        [.. (await Ok(Runner(HttpMethod.Get, $"/runs?package={package}&channel={Channel}&task={task}&limit=100"), $"the runs of {package}/{task}"))["runs"]!.AsArray().Select(r => r!)];

    /// <summary>The lines of a run's log; none while the run is queued (the runner knows a run once it starts).</summary>
    private async Task<string> LogAsync(string id)
    {
        var (status, answer) = await Runner(HttpMethod.Get, $"/runs/{id}/logs?limit=1000");
        if (status == HttpStatusCode.NotFound) return "";
        Assert.True(status == HttpStatusCode.OK, $"the log of the run {id}: {status} {answer}");
        var body = answer!;
        return string.Join('\n', body["lines"]?.AsArray().Select(l => Text(l, "message")) ?? []);
    }

    private async Task WaitAsync(Func<Task<bool>> condition, string what, int seconds = 180)
    {
        for (var until = DateTime.UtcNow.AddSeconds(seconds); DateTime.UtcNow < until; await Task.Delay(500))
            if (await condition()) return;
        var runs = await Runner(HttpMethod.Get, $"/runs?channel={Channel}&limit=30");
        Assert.Fail($"Waited {seconds} s for {what}.\n{string.Join('\n', steps)}\n--- the runner's runs:\n{runs.Body}\n--- runner:\n{Tail(runner?.Output ?? "")}");
    }

    /// <summary>Run now of a task, as the Runner's screen asks it; returns the runner's answer, which names the run.</summary>
    private Task<JsonNode> StartAsync(string package, string task, object? inputs = null) =>
        Ok(Runner(HttpMethod.Post, $"/tasks/{package}/{Channel}/{task}/run", new { inputs = inputs ?? new Dictionary<string, string>() }), $"run {package}/{task}", HttpStatusCode.Accepted);

    /// <summary>The run, once it has ended.</summary>
    private async Task<JsonNode> EndedAsync(string package, string task, string runId)
    {
        JsonNode? run = null;
        await WaitAsync(async () => (run = (await RunsAsync(package, task)).FirstOrDefault(r => Text(r, "id") == runId)) is { } found && Text(found, "outcome") is not ("queued" or "running"), $"the run {runId} of {package}/{task} to end");
        return run!;
    }

    private static string RunIdOf(JsonNode started) => (string?)started["run_id"] ?? throw new InvalidOperationException("no run id in " + started.ToJsonString());

    // ---- the projects

    private async Task Put(string draft, string path, string text) =>
        await Ok(Workspace(HttpMethod.Put, $"/workspaces/{SyncProject}/drafts/{draft}/files/{SyncFolder}/{path}", new JsonObject { ["content"] = text }), $"write {path}", HttpStatusCode.OK, HttpStatusCode.Created);

    private static string Replication(string name, string scheduling) => $"""
        schemaVersion: 2
        name: {name}
        scheduling:
        {scheduling}changeProcessing:
          reader:
            kind: BatchReload
          cache:
            kind: StagingTable
          writer:
            kind: DeleteInsert
        endpoints:
          source:
            connectionName: src
          target:
            connectionName: tgt

        """;

    private static string Mapping(string table) => $"""
        schemaVersion: 1
        name: {table}
        sources:
        - schema: public
          table: {table}_src
        targets:
        - schema: staging
          table: {table}
        columnMappings:
        - sourceColumn: id
          targetColumn: id
        - sourceColumn: name
          targetColumn: name
        sourceColumns:
        - name: id
          nativeType: integer
          isPrimaryKey: true
          keyOrdinal: 1
        - name: name
          nativeType: varchar(50)
        targetColumns:
        - name: id
          nativeType: integer
          isPrimaryKey: true
          keyOrdinal: 1
        - name: name
          nativeType: varchar(50)

        """;

    private const string MartColumns = "columns:\n  - {name: id, type: INTEGER, nullable: false}\n  - {name: name, type: VARCHAR(50), nullable: false}\n";

    /// <summary>The files of both projects: the Sync project in <see cref="SyncFolder"/>, the Build project in <see cref="BuildFolder"/>.</summary>
    private async Task WriteProjectsAsync(string draft)
    {
        foreach (var template in new[] { "config/connections/source-db.yaml", "config/connections/target-db.yaml", "config/replications/orders/task.yaml", "config/replications/orders/table-mappings/orders.yaml",
            "config/scripts/upper-name.yaml", "config/scripts/upper-name.csx" })
            await Workspace(HttpMethod.Delete, $"/workspaces/{SyncProject}/drafts/{draft}/files/{SyncFolder}/{template}");
        await Put(draft, "config/connections/src.yaml", Connection("src", sourceDatabase));
        await Put(draft, "config/connections/tgt.yaml", Connection("tgt", warehouseDatabase));
        // erp runs when it is asked to (its schedule is never due while the test runs); live keeps its table current on its own
        await Put(draft, "config/replications/erp/task.yaml", Replication("erp", "  mode: Periodic\n  cronExpression: 0 3 * * *\n"));
        await Put(draft, "config/replications/erp/table-mappings/orders.yaml", Mapping("orders"));
        await Put(draft, "config/replications/live/task.yaml", Replication("live", "  mode: Continuous\n  frequencySeconds: 2\n  idleTimeoutSeconds: 5\n"));
        await Put(draft, "config/replications/live/table-mappings/events.yaml", Mapping("events"));

        var build = $"/workspaces/{SyncProject}/drafts/{draft}/projects/{BuildProject}/files";
        foreach (var path in (await Ok(Workspace(HttpMethod.Get, build), "the Build project's files"))["files"]!.AsArray().Select(f => (string)f!["path"]!).ToList())
            await Workspace(HttpMethod.Delete, $"{build}/{path}");
        var files = new Dictionary<string, string>
        {
            ["dbdatabuild.yml"] = "defaults: {connections: [warehouse]}\ntracking: none\nrefresh:\n  check: none\nstring_semantics:\n  case: sensitive\n  trailing_space: significant\n  collations:\n    default: { duckdb: NFC, postgres: C }\n",
            ["connections/warehouse.yaml"] = "schema: connection/1\nname: warehouse\nengine: postgres\ntls:\n  encrypt: false\n  trust_server_certificate: true\n",
            ["models/staging/orders.yml"] = "replication: erp-sync/erp/orders\nconnections: [warehouse]\n",
            ["models/staging/events.yml"] = "replication: erp-sync/live/events\nconnections: [warehouse]\n",
            ["models/marts/totals.yml"] = "name: marts.totals\nkind: full\ngrain: [id]\n" + MartColumns,
            ["models/marts/totals.sql"] = "SELECT id, name FROM staging.orders\n",
            ["models/marts/events.yml"] = "name: marts.events\nkind: full\ngrain: [id]\n" + MartColumns,
            ["models/marts/events.sql"] = "SELECT id, name FROM staging.events\n",
        };
        foreach (var (path, text) in files)
            await Ok(Workspace(HttpMethod.Put, $"{build}/{path}", new JsonObject { ["content"] = text }), $"write {path}", HttpStatusCode.OK, HttpStatusCode.Created);
        var compiled = await Ok(Workspace(HttpMethod.Post, $"/workspaces/{SyncProject}/drafts/{draft}/projects/{BuildProject}/compile", new JsonObject()), "compile");
        Assert.True((bool?)compiled["ok"] == true, compiled.ToJsonString());
        foreach (var file in compiled["files"]!.AsArray().Where(f => f!["content"] is not null))
            await Ok(Workspace(HttpMethod.Put, $"{build}/{(string)file!["path"]!}", new JsonObject { ["content"] = (string)file["content"]! }), "write a compiled file", HttpStatusCode.OK, HttpStatusCode.Created);
    }

    private async Task<string> BuildAsync(string draft, string project)
    {
        var path = $"/workspaces/{SyncProject}/drafts/{draft}/projects/{project}/builds";
        var build = (string)(await Ok(Workspace(HttpMethod.Post, path), $"build {project}", HttpStatusCode.Accepted))["id"]!;
        JsonNode? read = null;
        await WaitAsync(async () => (read = (await Workspace(HttpMethod.Get, $"{path}/{build}")).Body) is { } body && (string?)body["build"]?["status"] is "succeeded" or "failed", $"the build of {project}");
        Assert.True((string?)read!["build"]!["status"] == "succeeded", read.ToJsonString());
        return build;
    }

    private async Task<JsonNode> DeployAsync(string draft, string project, string build, JsonObject bind)
    {
        var deployed = await Call(HttpMethod.Post, "/api/deploys", new JsonObject
        {
            ["workspaceServer"] = workspaceId, ["workspace"] = SyncProject, ["project"] = project, ["draft"] = draft, ["build"] = build, ["target"] = runnerId, ["channel"] = Channel, ["serve"] = true, ["bind"] = bind,
        });
        Assert.True(deployed.Status == HttpStatusCode.OK, $"deploy {project}: {deployed.Status} {deployed.Body}\n{string.Join('\n', steps)}\n{Tail(runner?.Output ?? "")}");
        Assert.Equal("activated", (string?)deployed.Body!["deployed"]!["preflight"]!["activation"]);
        return deployed.Body!["deployed"]!["preflight"]!;
    }

    /// <summary>Every finding's message in a deploy's preflight report, with its severity.</summary>
    private static List<(string Severity, string Message)> Findings(JsonNode? node)
    {
        var found = new List<(string, string)>();
        if (node is JsonObject o)
        {
            if (o["message"] is JsonValue m && o["severity"] is JsonValue s && m.TryGetValue<string>(out var message) && s.TryGetValue<string>(out var severity)) found.Add((severity, message));
            foreach (var (_, child) in o) found.AddRange(Findings(child));
        }
        else if (node is JsonArray a) foreach (var child in a) found.AddRange(Findings(child));
        return found;
    }

    [Fact]
    public async Task A_refresh_on_a_runner_runs_the_periodic_mapping_its_models_read_first_waits_for_the_replications_own_run_skips_on_failure_and_starts_nothing_for_a_continuous_one()
    {
        // ---- the workspace: the Sync project and the Build project beside it, both built and served in prod, the Sync package first
        await Ok(Workspace(HttpMethod.Post, "/workspaces", new JsonObject { ["id"] = SyncProject, ["kind"] = "sync", ["path"] = SyncFolder }), "make the workspace", HttpStatusCode.Created);
        await Ok(Workspace(HttpMethod.Post, $"/workspaces/{SyncProject}/projects", new JsonObject { ["id"] = BuildProject, ["kind"] = "build", ["path"] = BuildFolder }), "add the Build project", HttpStatusCode.Created);
        var draft = (string)(await Ok(Workspace(HttpMethod.Post, $"/workspaces/{SyncProject}/drafts", new JsonObject { ["name"] = "draft" }), "make a draft", HttpStatusCode.OK, HttpStatusCode.Created))["id"]!;
        await WriteProjectsAsync(draft);
        await DeployAsync(draft, SyncProject, await BuildAsync(draft, SyncProject), new JsonObject { ["src"] = "src", ["tgt"] = "tgt" });
        // the warehouse slot is bound to the Sync target's own connection, whose login is a user and a password: the preflight finds both slots bound to it
        var preflight = Findings(await DeployAsync(draft, BuildProject, await BuildAsync(draft, BuildProject), new JsonObject { ["warehouse"] = "tgt" }));
        Assert.DoesNotContain(preflight, f => f.Message.Contains("Bind both slots to the same connection", StringComparison.Ordinal));
        Assert.Contains(preflight, f => f.Message.Contains("are both bound to `tgt`", StringComparison.Ordinal));
        Step("both packages served");

        // ---- 1. the mapping's run ends before the model that reads its table loads: the replication's table is empty when the refresh starts, so the rows the model has came through the run the refresh started
        await InsertAsync("orders", 1, 100);
        await InsertAsync("events", 1, 40);
        await WaitAsync(async () => await CountAsync(warehouseDatabase, "staging.events") == 40, "the continuous replication live to copy the events");
        Assert.Equal(0, await CountAsync(warehouseDatabase, "staging.orders"));
        // the activation of the Sync package ran each replication once, before the rows were there; the replication is not due again while the test runs
        var before = (await RunsAsync(SyncPackage, "erp")).Select(r => Text(r, "id")).ToHashSet();

        var first = RunIdOf(await StartAsync(BuildPackage, RefreshTask));
        var refreshed = await EndedAsync(BuildPackage, RefreshTask, first);
        Assert.True(Text(refreshed, "outcome") == "succeeded", $"{refreshed.ToJsonString()}\n{await LogAsync(first)}");
        Assert.Equal(100, await CountAsync(warehouseDatabase, "staging.orders"));
        Assert.Equal(100, await CountAsync(warehouseDatabase, "marts.totals"));
        var mapping = Assert.Single(await RunsAsync(SyncPackage, "erp"), r => !before.Contains(Text(r, "id")));
        Assert.Equal((first, "succeeded"), (Text(mapping, "parent_run"), Text(mapping, "outcome")));
        Assert.True(DateTimeOffset.Parse(Text(mapping, "finished")) <= DateTimeOffset.Parse(Text(refreshed, "finished")), $"{mapping.ToJsonString()} {refreshed.ToJsonString()}");

        // ---- 4. the model that reads the continuous replication's table loaded what has arrived, and the refresh started no run of live
        Assert.Equal(40, await CountAsync(warehouseDatabase, "marts.events"));
        Assert.DoesNotContain(await RunsAsync(SyncPackage, "live"), r => Text(r, "parent_run") == first);
        Step("refresh 1: mapping run first, continuous replication read as it is");

        // ---- 2. the replication's own run is going (its write waits on a lock the test holds): the refresh's start waits for its end, then runs the mapping
        await InsertAsync("orders", 101, 50);
        string own, second;
        await using (var held = new NpgsqlConnection(ConnectionString(warehouseDatabase)))
        {
            await held.OpenAsync();
            await using var transaction = await held.BeginTransactionAsync();
            await ExecAsync(held, "LOCK TABLE staging.orders IN EXCLUSIVE MODE");
            own = RunIdOf(await StartAsync(SyncPackage, "erp", new Dictionary<string, string> { ["run_all"] = "true" }));
            await WaitAsync(async () => Text((await RunsAsync(SyncPackage, "erp")).FirstOrDefault(r => Text(r, "id") == own), "outcome") == "running", "the replication's own run to be going");
            second = RunIdOf(await StartAsync(BuildPackage, RefreshTask));
            await WaitAsync(async () => (await LogAsync(second)).Contains("mapping erp-sync/erp/orders: starting", StringComparison.Ordinal), "the refresh to start the mapping's run");
            // a sleep on purpose: what is checked is that nothing happens, that the runner does not start the mapping's run beside the going one in this time
            await Task.Delay(TimeSpan.FromSeconds(3));
            Assert.Equal("running", Text((await RunsAsync(SyncPackage, "erp")).First(r => Text(r, "id") == own), "outcome"));
            Assert.DoesNotContain(await RunsAsync(SyncPackage, "erp"), r => Text(r, "parent_run") == second && Text(r, "outcome") != "queued");
            await transaction.CommitAsync();
        }

        var afterOwn = await EndedAsync(BuildPackage, RefreshTask, second);
        Assert.True(Text(afterOwn, "outcome") == "succeeded", $"{afterOwn.ToJsonString()}\n{await LogAsync(second)}");
        var runs = await RunsAsync(SyncPackage, "erp");
        var ownRun = runs.Single(r => Text(r, "id") == own);
        var waited = runs.Single(r => Text(r, "parent_run") == second);
        Assert.Equal("succeeded", Text(ownRun, "outcome"));
        Assert.Equal("succeeded", Text(waited, "outcome"));
        Assert.True(DateTimeOffset.Parse(Text(waited, "started")) >= DateTimeOffset.Parse(Text(ownRun, "finished")), $"the mapping's run started before the replication's own run ended: {waited.ToJsonString()} {ownRun.ToJsonString()}");
        Assert.Equal(150, await CountAsync(warehouseDatabase, "marts.totals"));
        Step("refresh 2: waited for the replication's own run");

        // ---- 3. a mapping whose run fails: the model that reads its table is skipped, naming the mapping, and the model that reads the continuous replication's table loads
        await ExecAsync(sourceDatabase, "ALTER TABLE public.orders_src RENAME TO orders_gone");
        await InsertAsync("events", 41, 10);
        await WaitAsync(async () => await CountAsync(warehouseDatabase, "staging.events") == 50, "the continuous replication live to copy the new events");
        var third = RunIdOf(await StartAsync(BuildPackage, RefreshTask));
        var failed = await EndedAsync(BuildPackage, RefreshTask, third);
        var log = await LogAsync(third);
        // the mapping's run did not succeed (the source table is gone), so the refresh completed with failures: its failed item is the mapping, and the model that reads the table was skipped naming it
        var mappingRun = (await RunsAsync(SyncPackage, "erp")).Single(r => Text(r, "parent_run") == third);
        Assert.NotEqual("succeeded", Text(mappingRun, "outcome"));
        Assert.True((Text(failed, "outcome"), Text(failed, "failed_item")) == ("completed_with_failures", "mapping erp-sync/erp/orders"), $"{failed.ToJsonString()}\n{log}");
        Assert.Contains($"The run of the mapping `erp-sync/erp/orders` failed: run {Text(mappingRun, "id")} of erp-sync/prod/erp ended {Text(mappingRun, "outcome")}", log, StringComparison.Ordinal);
        Assert.Contains("skipped: upstream failed: the run of the mapping `erp-sync/erp/orders`, whose table it reads, failed)  load marts.totals.default", log, StringComparison.Ordinal);
        // the runner's units say the same: the mapping failed, the load that reads its table was skipped with the reason, and the other load completed
        var units = (await Ok(Runner(HttpMethod.Get, $"/runs/{third}/units"), "the units of the third refresh"))["units"]!.AsArray().ToDictionary(u => Text(u, "key"), u => u!);
        Assert.Equal("failed", Text(units["mapping erp-sync/erp/orders"], "state"));
        Assert.True(Text(units["marts.totals.default"], "state") == "skipped", units["marts.totals.default"].ToJsonString());
        Assert.StartsWith("upstream failed: the run of the mapping `erp-sync/erp/orders`", Text(units["marts.totals.default"], "error"), StringComparison.Ordinal);
        Assert.Equal("completed", Text(units["marts.events.default"], "state"));
        Assert.Equal(150, await CountAsync(warehouseDatabase, "marts.totals"));
        Assert.Equal(50, await CountAsync(warehouseDatabase, "marts.events"));
        Step("refresh 3: a failed mapping skipped its reader");
    }
}
