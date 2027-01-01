using System.Diagnostics;
using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Build.Core;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataWorkspace.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// The seeds of a Build project's operations package, run from the console, with the real programs (Design: docs/publishing.md#a-build-projects-operations-package): a Workspace server in this process builds a project with a table model, a mapped
/// model and its seed; the console deploys the build to a real runner whose engine is the runtime package <c>dbdatabuild-runtime</c>, and the person starts the operations package's task <c>seeds</c> with
/// <c>POST /api/deploys/{id}/runs</c>: a dry run reports the statements and creates nothing, and the run of the approved statements creates the seed's table and fills it. SQL Server and PostgreSQL.
/// </summary>
public sealed class BuildSeedsThroughConsoleTests
{
    private const string Channel = "dev";
    private const string LoginVariable = "DBDATAKIT_TEST_SEEDS_LOGIN";
    private const string Project = "shop";

    public static TheoryData<string> Engines => [EngineNames.SqlServer, EngineNames.Postgres];

    private static string ProjectFile(string engine) => engine == EngineNames.Postgres
        ? "defaults: {connections: [postgres]}\ntracking: { connection: postgres }\nstring_semantics:\n  case: sensitive\n  trailing_space: significant\n  collations:\n    default: { duckdb: NFC, postgres: C }\n"
        : "defaults: {connections: [sqlserver]}\ntracking: { connection: sqlserver }\n";

    /// <summary>The tests' engines have self-signed certificates; a task is a process of its own, so the project says so in its connection file.</summary>
    private static Dictionary<string, string> ProjectFiles(string engine) => new()
    {
        ["dbdatabuild.yml"] = ProjectFile(engine),
        [$"connections/{engine}.yaml"] = $"schema: connection/1\nname: {engine}\nengine: {engine}\ntls:\n  encrypt: false\n  trust_server_certificate: true\n",
        ["models/ref/country.yml"] = "name: ref.country\nkind: mapped\ngrain: [code]\ncolumns:\n  - {name: code, type: VARCHAR(2), nullable: false}\n  - {name: name, type: VARCHAR(40)}\n",
        ["seeds/ref/country.yaml"] = "columns: [code, name]\nrows:\n  - [DE, Germany]\n  - [FR, France]\n  - [US, United States]\n",
        // a package for a runner holds one task per refresh plan, so the project has a table model that compiles to one
        ["models/marts/countries.yml"] = "name: marts.countries\nkind: full\ngrain: [code]\ncolumns:\n  - {name: code, type: VARCHAR(2), nullable: false}\n  - {name: name, type: VARCHAR(40)}\n",
        ["models/marts/countries.sql"] = "SELECT code, name FROM ref.country\n",
    };

    private static string RunnerConnection(string engine) =>
        $"schema: connection/1\nname: wh\nengine: {engine}\ntls:\n  encrypt: false\n  trust_server_certificate: true\n" +
        $"read_login: {{ connection_string_secret: 'env:{LoginVariable}' }}\nwrite_login: {{ connection_string_secret: 'env:{LoginVariable}' }}\n";

    private static async Task<string> RuntimeManifestAsync()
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

    private static void Copy(string from, string to)
    {
        foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }

    private static async Task<long> ScalarAsync(TestStateDatabase database, string sql)
    {
        await using var c = database.OpenConnection();
        await using var command = c.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    private static async Task<List<string>> CountriesAsync(TestStateDatabase database)
    {
        await using var c = database.OpenConnection();
        await using var command = c.CreateCommand();
        command.CommandText = "SELECT code, name FROM ref.country ORDER BY code";
        var found = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync()) found.Add($"{reader.GetString(0)}|{reader.GetString(1)}");
        return found;
    }

    [Theory, MemberData(nameof(Engines))]
    public async Task The_seeds_of_a_deployed_build_are_started_from_the_console_and_fill_the_seed_s_table(string engine)
    {
        if (OperatingSystem.IsWindows()) Assert.Skip("the runtime manifest is made by a bash script");
        var root = Path.Combine(Path.GetTempPath(), "ddk-e2e-seeds-" + Guid.NewGuid().ToString("N")[..8]);
        using var database = TestStateDatabase.Create(engine);
        var started = new List<IAsyncDisposable>();
        WebApplication? console = null;
        WebApplication? workspace = null;
        HttpClient? http = null;
        try
        {
            // the runner: the connection `wh` with its login in its environment, and the Build runtime package (the program as built, with the manifest the script writes)
            var runner = Programs.Runner;
            var runnerDirectory = Path.Combine(root, "runner");
            Directory.CreateDirectory(Path.Combine(runnerDirectory, "connections"));
            File.WriteAllText(Path.Combine(runnerDirectory, "connections", "wh.yaml"), RunnerConnection(engine));
            var runtime = Path.Combine(root, "runtime");
            Copy(Programs.BuildRuntimeOutput, Path.Combine(runtime, "files", "bin"));
            File.WriteAllText(Path.Combine(runtime, "package.yaml"), await RuntimeManifestAsync());
            await RealProcess.RunAsync(runner, "package", "install", Path.Combine(runtime, "package.yaml"), Path.Combine(runtime, "files"), "--channel", Channel, "--repo", runnerDirectory);

            var consoleDirectory = Path.Combine(root, "console");
            console = TestConsole.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0")), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"));
            await console.StartAsync();
            await Programs.PairAsync(console, runner, "runner", runnerDirectory, ServerRole.Admin);
            var (process, url) = await RealProcess.StartRunnerAsync(runner, runnerDirectory, environment: new Dictionary<string, string> { [LoginVariable] = database.RealConnection });
            started.Add(process);
            var runnerId = (await Programs.JoinedAsync(console, url, process, "Runner")).InstanceId;

            var workspaceDirectory = Path.Combine(root, "workspace");
            Directory.CreateDirectory(workspaceDirectory);
            workspace = TestConsole.Build(new WorkspaceSettings(workspaceDirectory, new Uri("https://127.0.0.1:0")), WorkspaceServer.Certificate(workspaceDirectory), _ => { });
            await workspace.StartAsync();
            var workspaceId = (await TestJoins.WorkspaceAsync(console, workspace, workspaceDirectory, ServerRole.Admin | ServerRole.Author | ServerRole.Approver, "Workspace")).InstanceId;

            var ada = TestPeople.Create(console.Services, "Ada", ConsoleRole.Admin, "ada@example.com", emailVerified: true);
            var session = console.Services.GetRequiredService<ISessionStore>().Create(ada.Id).Id;
            http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(console.Urls.First()), Timeout = TimeSpan.FromMinutes(5) };

            async Task<(HttpStatusCode Status, JsonNode? Body)> Call(HttpMethod method, string path, JsonNode? body = null)
            {
                using var request = new HttpRequestMessage(method, path);
                request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
                if (body is not null) request.Content = new StringContent(body.ToJsonString(), System.Text.Encoding.UTF8, "application/json");
                using var response = await http.SendAsync(request);
                var text = await response.Content.ReadAsStringAsync();
                return (response.StatusCode, text.Length > 0 && text[0] is '{' or '[' ? JsonNode.Parse(text) : null);
            }

            Task<(HttpStatusCode Status, JsonNode? Body)> Workspace(HttpMethod method, string path, JsonNode? body = null) => Call(method, $"/relay/{workspaceId}/api/v1{path}", body);

            // the project, its files in a draft, compiled and built on the Workspace server
            var made = await Workspace(HttpMethod.Post, "/workspaces", new JsonObject { ["id"] = Project, ["kind"] = "build" });
            Assert.True(made.Status == HttpStatusCode.Created, made.Body?.ToJsonString());
            var draft = (string)(await Workspace(HttpMethod.Post, $"/workspaces/{Project}/drafts", new JsonObject { ["name"] = "draft" })).Body!["id"]!;
            var files = $"/workspaces/{Project}/drafts/{draft}/projects/{Project}";
            foreach (var path in (await Workspace(HttpMethod.Get, files + "/files")).Body!["files"]!.AsArray().Select(f => (string)f!["path"]!).ToList())
                await Workspace(HttpMethod.Delete, $"{files}/files/{path}");

            async Task Put(string path, string content)
            {
                var put = await Workspace(HttpMethod.Put, $"{files}/files/{path}", new JsonObject { ["content"] = content });
                Assert.True(put.Status is HttpStatusCode.OK or HttpStatusCode.Created, $"{path}: {put.Status} {put.Body}");
            }

            foreach (var (path, content) in ProjectFiles(engine)) await Put(path, content);
            var compiled = await Workspace(HttpMethod.Post, files + "/compile", new JsonObject());
            Assert.True(compiled.Status == HttpStatusCode.OK && (bool)compiled.Body!["ok"]!, compiled.Body?.ToJsonString());
            foreach (var file in compiled.Body!["files"]!.AsArray().Where(f => f!["content"] is not null))
                await Put((string)file!["path"]!, (string)file["content"]!);

            var requested = await Workspace(HttpMethod.Post, files + "/builds");
            Assert.True(requested.Status == HttpStatusCode.Accepted, requested.Body?.ToJsonString());
            var build = (string)requested.Body!["id"]!;
            var status = "queued";
            JsonNode? built = null;
            for (var until = DateTime.UtcNow.AddMinutes(3); status is "queued" or "running" && DateTime.UtcNow < until; await Task.Delay(250))
            {
                built = (await Workspace(HttpMethod.Get, $"{files}/builds/{build}")).Body!;
                status = (string)built["build"]!["status"]!;
            }
            Assert.True(status == "succeeded", built?.ToJsonString());

            // the console deploys the build, and with it the operations package
            var deployed = await Call(HttpMethod.Post, "/api/deploys", new JsonObject
            {
                ["workspaceServer"] = workspaceId, ["workspace"] = Project, ["project"] = Project, ["draft"] = draft, ["build"] = build, ["target"] = runnerId, ["channel"] = Channel, ["serve"] = true,
                ["bind"] = new JsonObject { [engine] = "wh" },
            });
            Assert.True(deployed.Status == HttpStatusCode.OK, $"{deployed.Status} {deployed.Body}\n{process.Output}");
            Assert.Equal($"{Project}-ops", (string?)deployed.Body!["deployed"]!["operations"]!["package"]);

            var operations = (string)deployed.Body["deployed"]!["operations"]!["deploy"]!["id"]!;

            async Task<JsonNode> RunSeedsAsync(bool dryRun, string? statements)
            {
                var body = new JsonObject { ["task"] = "seeds", ["inputs"] = new JsonObject { ["connection"] = engine }, ["dryRun"] = dryRun };
                if (statements is not null) body["statements"] = statements;
                var run = await Call(HttpMethod.Post, $"/api/deploys/{operations}/runs", body);
                Assert.True(run.Status is HttpStatusCode.OK or HttpStatusCode.Accepted, $"{run.Status} {run.Body}\n{process.Output}");
                var runId = (string)run.Body!["run"]!["run_id"]!;
                JsonNode? read = null;
                var last = "";
                for (var until = DateTime.UtcNow.AddMinutes(4); DateTime.UtcNow < until; await Task.Delay(500))
                {
                    var answer = await Call(HttpMethod.Get, $"/api/deploys/{operations}/runs/{runId}?step=operation-result");
                    last = $"{answer.Status} {answer.Body?.ToJsonString()} run={run.Body.ToJsonString()}";
                    if (answer.Status != HttpStatusCode.OK) continue;   // 404 while the run is queued and not started
                    read = answer.Body!["run"]!;
                    if (read["finished"] is not null) break;
                }
                Assert.True(read?["finished"] is not null && (string?)read["outcome"] == "succeeded", $"{read?.ToJsonString()}\nlast answer: {last}\n{process.Output}");
                return read!;
            }

            static string StatementTextOf(JsonNode run) => (string)run["steps"]!.AsArray().Select(s => s!["result"]).Last(r => r is not null)!["statementText"]!;

            const string Tables = "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = 'ref' AND table_name = 'country'";

            // a dry run reports the statements the person reads and approves, and creates nothing
            var statements = StatementTextOf(await RunSeedsAsync(dryRun: true, null));
            Assert.Contains("country", statements, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(0, await ScalarAsync(database, Tables));

            // the run of the approved statements creates the table from its mapped model and loads the seed's rows
            await RunSeedsAsync(dryRun: false, statements);
            Assert.Equal(1, await ScalarAsync(database, Tables));
            Assert.Equal(["DE|Germany", "FR|France", "US|United States"], await CountriesAsync(database));
        }
        finally
        {
            http?.Dispose();
            if (console is not null) { await console.StopAsync(); await console.DisposeAsync(); }
            if (workspace is not null) { await workspace.StopAsync(); await workspace.DisposeAsync(); }
            foreach (var program in started) await program.DisposeAsync();
            TestFolders.Delete(root);
        }
    }
}
