using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Secrets;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataWorkspace.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// <b>Validate</b> on the Libraries tab of a Sync draft, with every piece the program it is (Design: docs/authoring-metadata.md#a-librarys-validation-runs-on-a-runner): a Workspace server in this process builds the
/// draft with Sync's own packaging, the console stages the build in <c>dev</c> of a real runner, and the set's task <c>library-validate</c> is started through the console as the person. The runner opens the SQL Server
/// connection <c>dw</c> with the login bound in <c>dev</c>, writes three rows into a scratch table through the driver's staging provider and writer, and drops the table. The Workspace server opens no database.
/// </summary>
public sealed class SyncLibraryValidateOnRunnerTests : IAsyncLifetime
{
    private const string Channel = "dev";
    private const string RuntimePackage = "dbdatasync-runtime";
    private const string Library = "microsoft-data-sqlclient";

    private readonly string root = Path.Combine(Path.GetTempPath(), "ddk-library-validate-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string database = "ddk_libval_" + Guid.NewGuid().ToString("N")[..10];
    private readonly List<IAsyncDisposable> started = [];
    private string sqlServer = null!;
    private bool databaseMade;
    private WebApplication console = null!;
    private WebApplication workspace = null!;
    private HttpClient http = null!;
    private string personId = null!;
    private string runnerId = null!;
    private string workspaceId = null!;
    private RealProcess runner = null!;

    public async ValueTask InitializeAsync()
    {
        sqlServer = Environment.GetEnvironmentVariable("DBDATAKIT_TEST_SQLSERVER")!;
        if (sqlServer is null) Assert.Skip("set DBDATAKIT_TEST_SQLSERVER (testenv/testenv.sh up mssql; eval \"$(testenv/testenv.sh env dbdatakit)\") to validate a library on a real runner");
        await using (var server = new SqlConnection(sqlServer))
        {
            await server.OpenAsync();
            await using var create = server.CreateCommand();
            create.CommandText = $"CREATE DATABASE [{database}];";
            await create.ExecuteNonQueryAsync();
            databaseMade = true;
        }

        var runnerDll = Programs.Runner;
        var runnerDirectory = Path.Combine(root, "runner");
        Directory.CreateDirectory(runnerDirectory);

        // the engine as the runtime package, installed in the channel before the runner starts
        var runtime = Path.Combine(root, "runtime");
        foreach (var file in Directory.EnumerateFiles(Programs.EngineBuildOutput, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(runtime, "files", "bin", Path.GetRelativePath(Programs.EngineBuildOutput, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
        File.WriteAllText(Path.Combine(runtime, "package.yaml"), RuntimeManifest());
        await RealProcess.RunAsync(runnerDll, "package", "install", Path.Combine(runtime, "package.yaml"), Path.Combine(runtime, "files"), "--channel", Channel, "--repo", runnerDirectory);

        // the runner's connection dw is the draft's file; its login reaches the runner as an environment secret
        var connections = Path.Combine(runnerDirectory, "connections");
        Directory.CreateDirectory(connections);
        File.WriteAllText(Path.Combine(connections, "dw.yaml"), ConnectionFile());
        var environment = new Dictionary<string, string> { [EnvSecretProvider.VariableNameFor("dbdatakit:sync:connection:dw")] = new SqlConnectionStringBuilder(sqlServer).Password };

        // the console, with an administrator
        var consoleDirectory = Path.Combine(root, "console");
        console = ConsoleHost.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0")), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"));
        await console.StartAsync();
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(console.Urls.First()), Timeout = TimeSpan.FromMinutes(8) };
        personId = console.Services.GetRequiredService<IUserAccounts>().CreateUser("Ada Admin", null, UserRole.Admin).Id;
        var instances = console.Services.GetRequiredService<ConsoleInstances>();

        // the runner, paired with the console, which the runner trusts to sign what it deploys
        var code = Programs.CodeIn(await RealProcess.RunAsync(runnerDll, "server", "pair", "--repo", runnerDirectory, "--max-role", "admin"));
        var url = new Uri($"https://127.0.0.1:{Programs.FreePort()}");
        runner = RealProcess.Start(runnerDll, ["server", "run", "--repo", runnerDirectory, "--listen", url.AbsoluteUri.TrimEnd('/')], environment: environment);
        started.Add(runner);
        await runner.WaitUntilAsync(new Uri(url, "/health"), TimeSpan.FromSeconds(90));
        runnerId = (await instances.PairAsync(url, code, "Runner")).InstanceId;
        var trusted = await console.Services.GetRequiredService<ConsoleTrust>().EnsureAsync(instances.Registry.Find(runnerId)!);
        Assert.True(trusted.Done, trusted.Problem);

        // the Workspace server, which builds the draft with Sync's own packaging in its process
        var directory = Path.Combine(root, "workspace");
        Directory.CreateDirectory(directory);
        workspace = WorkspaceServer.Build(new WorkspaceSettings(directory, new Uri("https://127.0.0.1:0")), WorkspaceServer.Certificate(directory), _ => { });
        await workspace.StartAsync();
        var pairing = WorkspaceState.Pairing(directory).Codes().Create(ServerRoles.Close(ServerRole.Admin | ServerRole.Author | ServerRole.Approver));
        workspaceId = (await instances.PairAsync(new Uri(workspace.Urls.First()), pairing.Code, "Workspace", default)).InstanceId;
    }

    public async ValueTask DisposeAsync()
    {
        if (workspace is not null) { await workspace.StopAsync(); await workspace.DisposeAsync(); }
        if (console is not null) { await console.StopAsync(); await console.DisposeAsync(); }
        http?.Dispose();
        foreach (var process in started) await process.DisposeAsync();
        if (databaseMade)
        {
            SqlConnection.ClearAllPools();
            await using var server = new SqlConnection(sqlServer);
            await server.OpenAsync();
            await using var drop = server.CreateCommand();
            drop.CommandText = $"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}];";
            await drop.ExecuteNonQueryAsync();
        }
        TestFolders.Delete(root);
    }

    /// <summary>The SQL Server connection <c>dw</c> on the test's own database: a login is a reference, never a value.</summary>
    private string ConnectionFile()
    {
        var login = new SqlConnectionStringBuilder(sqlServer);
        var (host, port) = (login.DataSource.Split(',')[0], login.DataSource.Split(',')[1]);
        return $"""
            schema: connection/2
            name: dw
            engine: sqlserver
            address:
              host: {host}
              port: {port}
              database: {database}
            auth:
              mode: sql
              user: {login.UserID}
              password_secret: secret:dbdatakit:sync:connection:dw
            extensions:
              sync:
                properties:
                  TrustServerCertificate: true
                  Encrypt: false

            """;
    }

    private string Replication() => $"""
        schemaVersion: 2
        name: orders
        scheduling:
          mode: Periodic
          cronExpression: 0 3 * * *
        changeProcessing:
          reader:
            kind: MsSqlChangeTracking
          cache:
            kind: MsSqlStagingTable
          writer:
            kind: MsSqlMerge
        endpoints:
          source:
            connectionName: dw
            database: {database}
          target:
            connectionName: dw
            database: {database}

        """;

    private static string Mapping() => """
        schemaVersion: 1
        name: orders
        sources:
        - schema: dbo
          table: orders_src
        targets:
        - schema: dbo
          table: orders_tgt
        columnMappings:
        - sourceColumn: id
          targetColumn: id
        sourceColumns:
        - name: id
          nativeType: int
          isPrimaryKey: true
          keyOrdinal: 1

        """;

    /// <summary>A runtime in the release line the Workspace's Sync packaging accepts, so a set the Workspace builds runs on it.</summary>
    private static string RuntimeManifest()
    {
        var version = Programs.SyncRuntimeVersion;
        return "schema: package/1\nname: " + RuntimePackage + "\ndescription: \"The dbdatasync engine for the test\"\nruntime: true\nversion: \"" + version + "\"\nplatform: " + (OperatingSystem.IsWindows() ? "win-x64" : "linux-x64") + "\n" +
            "launch: { kind: executable, command: dotnet, args: [\"{runtime}/bin/DbDataSync.TaskRunner.dll\", \"--runner\"] }\nbuilt_against: { dotnet: \"10.0\", kit: \"1\", protocol: dbdatakit.runner.v1 }\n";
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> ConsoleCall(HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={console.Services.GetRequiredService<ISessionStore>().Create(personId).Id}");
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
    }

    private Task<(HttpStatusCode Status, JsonNode? Body)> Workspace(HttpMethod method, string path, JsonNode? body = null) => ConsoleCall(method, $"/relay/{workspaceId}/api/v1{path}", body);

    private async Task<int> ScratchTablesAsync()
    {
        await using var connection = new SqlConnection(new SqlConnectionStringBuilder(sqlServer) { InitialCatalog = database }.ConnectionString);
        await connection.OpenAsync();
        await using var count = connection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM sys.tables WHERE name LIKE 'DbDataSync[_]LibraryValidation[_]%';";
        return (int)(await count.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task Validate_of_a_library_runs_on_the_Runner_in_dev_with_the_bound_login_and_writes_and_drops_a_scratch_table()
    {
        const string project = "libraries-sync";
        var made = await Workspace(HttpMethod.Post, "/projects", new JsonObject { ["id"] = project, ["kind"] = "sync" });
        Assert.True(made.Status == HttpStatusCode.Created, made.Body?.ToJsonString());
        var draft = (string)(await Workspace(HttpMethod.Post, $"/projects/{project}/workspaces", new JsonObject { ["name"] = "draft" })).Body!["id"]!;
        // the set's one connection is dw, and its one replication copies a table within it, periodic at 03:00 so that only the validation runs: every slot of a set is bound where its version is staged
        foreach (var template in new[] { "config/connections/source-db.yaml", "config/connections/target-db.yaml" })
        {
            var deleted = await Workspace(HttpMethod.Delete, $"/projects/{project}/workspaces/{draft}/files/{template}");
            Assert.True(deleted.Status is HttpStatusCode.OK or HttpStatusCode.NoContent, $"{template}: {deleted.Status} {deleted.Body}");
        }
        foreach (var (path, text) in new[] { ("config/replications/orders/task.yaml", Replication()), ("config/replications/orders/table-mappings/orders.yaml", Mapping()) })
        {
            var written = await Workspace(HttpMethod.Put, $"/projects/{project}/workspaces/{draft}/files/{path}", new JsonObject { ["content"] = text });
            Assert.True(written.Status is HttpStatusCode.OK or HttpStatusCode.Created, $"{path}: {written.Status} {written.Body}");
        }
        var put = await Workspace(HttpMethod.Put, $"/projects/{project}/workspaces/{draft}/files/config/connections/dw.yaml", new JsonObject { ["content"] = ConnectionFile() });
        Assert.True(put.Status is HttpStatusCode.OK or HttpStatusCode.Created, put.Body?.ToJsonString());

        // the Libraries tab reads the draft's libraries through the console's relay
        var listed = await Workspace(HttpMethod.Get, $"/projects/{project}/workspaces/{draft}/sync/libraries");
        Assert.True(listed.Status == HttpStatusCode.OK, $"{listed.Status} {listed.Body}");

        var requested = await Workspace(HttpMethod.Post, $"/projects/{project}/workspaces/{draft}/builds");
        Assert.True(requested.Status == HttpStatusCode.Accepted, requested.Body?.ToJsonString());
        var build = (string)requested.Body!["id"]!;
        for (var i = 0; ; i++)
        {
            var read = (await Workspace(HttpMethod.Get, $"/projects/{project}/workspaces/{draft}/builds/{build}")).Body!;
            var built = (string)read["build"]!["status"]!;
            if (built == "succeeded") break;
            Assert.True(built != "failed" && i < 1200, read.ToJsonString());
            await Task.Delay(250);
        }

        // staged, not served, in dev; dw is bound to the runner's connection of that name
        var staged = await ConsoleCall(HttpMethod.Post, "/api/deploys", new JsonObject
        {
            ["workspaceServer"] = workspaceId, ["project"] = project, ["workspace"] = draft, ["build"] = build, ["target"] = runnerId, ["channel"] = Channel, ["serve"] = false,
            ["bind"] = new JsonObject { ["dw"] = "dw" }, ["note"] = $"Validation of the library {Library} on dw",
        });
        Assert.True(staged.Status == HttpStatusCode.OK, $"{staged.Status} {staged.Body}");
        var deploy = (string)staged.Body!["deploy"]!["id"]!;
        Assert.Contains("library-validate", staged.Body["deploy"]!["tasks"]!.AsArray().Select(t => (string?)t));

        var (status, body) = await ConsoleCall(HttpMethod.Post, $"/api/deploys/{deploy}/runs", new JsonObject
        {
            ["task"] = "library-validate", ["answer"] = true, ["inputs"] = new JsonObject { ["library"] = Library, ["connection"] = "dw" },
        });
        var until = DateTime.UtcNow.AddMinutes(4);
        while (status == HttpStatusCode.Accepted && DateTime.UtcNow < until)
        {
            await Task.Delay(500);
            (status, body) = await ConsoleCall(HttpMethod.Get, $"/api/deploys/{deploy}/runs/{(string)body!["run_id"]!}/answer");
        }
        Assert.True(status == HttpStatusCode.OK, $"{status} {body}\n{runner.Output}");
        Assert.Equal("done", (string?)body!["state"]);
        Assert.False((bool)body["production"]!);
        Assert.False(string.IsNullOrEmpty((string?)body["link"]));

        var answer = body["answer"]!;
        Assert.True((bool)answer["ok"]!, answer.ToJsonString());
        Assert.Equal((Library, "dw"), ((string)answer["library"]!, (string)answer["connection"]!));
        Assert.Equal(("MsSqlStagingTable", "MsSqlMerge", 3L), ((string?)answer["stagingProvider"], (string?)answer["writer"], (long)answer["rowsWritten"]!));
        Assert.Equal(0, await ScratchTablesAsync());
    }
}
