using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Catalog;
using DbDataKit.Runner;
using DbDataKit.Runner.Api;
using DbDataKit.Scheduling;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataWorkspace.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// The read of a database's shape for a Workspace project, with the real programs: a runner process holding the project's package <c>crm-to-dw</c> with its slot <c>crm</c> bound in <c>dev</c> to a PostgreSQL connection the runner has, a
/// Workspace server and a console in this process. The console asks the Workspace server for the project's package, starts the runner's built-in <c>discover</c> as the signed-in person, and answers the connection as
/// <c>catalog-cache/2</c> recorded as read from the runner and <c>dev</c>; a column added to the table is in the next read, and a viewer reads it as well. The Workspace server is paired with no runner, holds no login and is never called by the read.
/// </summary>
public sealed class CatalogReadFromRunnerTests
{
    private const string Channel = "dev";
    private const string Package = "crm-to-dw";
    private const string PasswordVariable = "DBDATAKIT_TEST_CATALOG_READ_PASSWORD";

    /// <summary>The project's package as the runner holds it: one task with the slot <c>crm</c> (its files are never run by a read).</summary>
    private static string WritePackage(string folder)
    {
        Directory.CreateDirectory(Path.Combine(folder, "files"));
        File.WriteAllText(Path.Combine(folder, "files", "Replicate.dll"), "not run by a read");
        var task = new PackageTask("replicate", new TaskEntry("Replicate"), new Schedule(), [], [], [], ProgressDeclaration.Empty, TaskLimits.None, [], []) { Connections = [new ConnectionSlot("crm", "database")] };
        var manifest = new PackageManifest(Package, null, new PackageLaunch(LaunchKind.Assembly, Assembly: "Replicate.dll"), new BuiltAgainst("10.0", null, "dbdatakit.runner.v1"), [task]);
        File.WriteAllText(Path.Combine(folder, "package.yaml"), PackageManifestWriter.Write(manifest));
        return folder;
    }

    [Fact]
    public async Task A_read_in_dev_answers_the_connection_recorded_as_read_from_dev_for_the_person_and_a_column_added_is_in_the_next_read()
    {
        var root = Path.Combine(Path.GetTempPath(), "ddk-e2e-catalog-" + Guid.NewGuid().ToString("N")[..8]);
        // the test database holds the tables the reads find, in PostgreSQL's SQL
        using var database = TestStateDatabase.Create(TestEngines.Postgres);
        RealProcess? runnerProcess = null;
        WebApplication? workspace = null, console = null;
        try
        {
            database.Execute("CREATE SCHEMA crm; CREATE TABLE crm.accounts (id int PRIMARY KEY, name text NOT NULL); INSERT INTO crm.accounts VALUES (1, 'row-value-5521');");

            // the runner: a PostgreSQL connection of its own, the project's package, its slot bound in dev
            var runner = Programs.Runner;
            var runnerDirectory = Path.Combine(root, "runner");
            Directory.CreateDirectory(Path.Combine(runnerDirectory, "connections"));
            var pg = database.Login;
            File.WriteAllText(Path.Combine(runnerDirectory, "connections", "crm_dev.yaml"),
                $"schema: connection/1\nname: crm_dev\nengine: postgres\nconnection_string: 'Host={pg.Host};Port={pg.Port};Database={pg.Database}'\ntls: {{ encrypt: false }}\nauth: {{ mode: sql, user: {pg.User}, password_secret: 'env:{PasswordVariable}' }}\n");
            var state = TestFolderStates.For(runnerDirectory).Open(RunnerNames.EngineModules, new StateScope(Group: "main", Service: RunnerNames.ServiceId));
            RunnerConfigCopyApi.UseBindings(state, RunnerConfigCopyApi.Open(runnerDirectory));   // the runner's bindings.yaml, which the command line reads
            new RunnerPublishing(state).Bind(Package, Channel, new Dictionary<string, string> { ["crm"] = "crm_dev" }, null, RunnerActor.Local());
            var package = WritePackage(Path.Combine(root, "package"));
            await RealProcess.RunAsync(runner, "package", "install", Path.Combine(package, "package.yaml"), Path.Combine(package, "files"), "--channel", Channel, "--repo", runnerDirectory);

            // the Workspace server, paired with the console only
            var workspaceDirectory = Path.Combine(root, "workspace");
            Directory.CreateDirectory(workspaceDirectory);
            workspace = TestConsole.Build(new WorkspaceSettings(workspaceDirectory, new Uri("https://127.0.0.1:0")), WorkspaceServer.Certificate(workspaceDirectory), _ => { });
            await workspace.StartAsync();

            var consoleDirectory = Path.Combine(root, "console");
            console = TestConsole.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0")), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"));
            await console.StartAsync();
            var instances = console.Services.GetRequiredService<ConsoleInstances>();
            var workspaceId = (await TestJoins.WorkspaceAsync(console, workspace, workspaceDirectory, ServerRole.Admin | ServerRole.Author | ServerRole.Approver, "Workspace")).InstanceId;
            await Programs.PairAsync(console, runner, "runner", runnerDirectory, ServerRole.Admin);
            (runnerProcess, var runnerUrl) = await RealProcess.StartRunnerAsync(runner, runnerDirectory, environment: new Dictionary<string, string> { [PasswordVariable] = pg.Password });
            var runnerId = (await Programs.JoinedAsync(console, runnerUrl, runnerProcess, "Runners")).InstanceId;
            using var http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(console.Urls.First()) };
            var accounts = console.Services.GetRequiredService<IUserAccounts>();
            var ada = accounts.CreateUser("Ada Author", null).Id;
            var vic = TestPeople.Create(console.Services, "Vic Viewer", ConsoleRole.Viewer).Id;
            async Task<(HttpStatusCode Status, JsonObject Body)> As(string person, HttpMethod method, string path, object? body = null)
            {
                using var request = new HttpRequestMessage(method, path);
                request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={TestPeople.Session(console.Services, person)}");
                if (body is not null) request.Content = JsonContent.Create(body);
                using var response = await http.SendAsync(request);
                return (response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync())!.AsObject());
            }

            var (made, madeBody) = await As(ada, HttpMethod.Post, $"/relay/{workspaceId}/api/v1/workspaces", new { id = Package, kind = "sync" });
            Assert.True(made == HttpStatusCode.Created, $"{made} {madeBody}");
            var routes = $"/api/workspace-catalog/{workspaceId}/{Package}/{Package}";

            // the channel picker: dev binds the slot, prod does not
            var (listed, channels) = await As(ada, HttpMethod.Get, $"{routes}/channels?runner={runnerId}&connection=crm");
            Assert.True(listed == HttpStatusCode.OK, $"{listed} {channels}\n{runnerProcess.Output}");
            Assert.Equal("dev", (string?)channels["default"]);

            // a read as a person, followed to its end when the first start of the task process takes longer than the console waits
            async Task<CacheConnection> ReadAsync(string person)
            {
                var (status, body) = await As(person, HttpMethod.Post, $"{routes}/read", new { runner = runnerId, channel = Channel, connection = "crm" });
                var until = DateTime.UtcNow.AddSeconds(120);
                while (status == HttpStatusCode.Accepted && DateTime.UtcNow < until)
                {
                    await Task.Delay(500);
                    (status, body) = await As(person, HttpMethod.Get, $"{routes}/read/{(string)body["run_id"]!}?runner={runnerId}&channel={Channel}&connection=crm");
                }
                Assert.True(status == HttpStatusCode.OK, $"{status} {body}\n{runnerProcess.Output}");
                Assert.DoesNotContain("row-value-5521", body.ToJsonString());
                var load = CatalogCache.Load((string)body["cache"]!);
                Assert.True(load.Ok, string.Join("\n", load.Diagnostics.Select(d => d.Message)));
                return load.Cache!.Connections["crm"];
            }

            var first = await ReadAsync(ada);
            Assert.Equal(("Runners", "runner", "dev"), (first.Read!.Server, first.Read.Product, first.Read.Channel));
            var table = Assert.Single(first.Tables, t => t.Schema == "crm" && t.Name == "accounts");
            Assert.Equal(["id", "name"], table.Columns.Select(c => c.Name).ToArray());

            // the run is recorded as Ada's, beside the console that asked
            var audit = new AuditLog(state, RunnerNames.ServiceId).Read(new AuditQuery(Verb: RunnerControl.RunVerb, Limit: 10));
            Assert.Contains(audit, e => (e.Entry.TargetId ?? "").Contains("dbdatakit-metadata") && (e.Entry.Detail ?? "").Contains("Ada Author"));

            // a column added to the table is in the next read: the difference a screen shows
            database.Execute("ALTER TABLE crm.accounts ADD COLUMN segment text");
            var second = await ReadAsync(ada);
            var added = Assert.Single(second.Tables, t => t.Name == "accounts").Columns.Select(c => c.Name).Except(table.Columns.Select(c => c.Name)).ToList();
            Assert.Equal(["segment"], added);

            // a viewer of the runner reads the shape too: the built-in package is the suite's own code and the read changes nothing
            var viewers = await ReadAsync(vic);
            Assert.Equal(("Runners", "runner", "dev"), (viewers.Read!.Server, viewers.Read.Product, viewers.Read.Channel));
            Assert.Equal(["id", "name", "segment"], Assert.Single(viewers.Tables, t => t.Name == "accounts").Columns.Select(c => c.Name).ToArray());
            Assert.Contains(new AuditLog(state, RunnerNames.ServiceId).Read(new AuditQuery(Verb: RunnerControl.RunVerb, Limit: 10)),
                e => (e.Entry.TargetId ?? "").Contains("dbdatakit-metadata") && (e.Entry.Detail ?? "").Contains("Vic Viewer"));

            // the Workspace server has no runner or gateway it could call: the reads went from the console to the runner
            Assert.Equal(HttpStatusCode.Forbidden, (await As(ada, HttpMethod.Get, $"/relay/{workspaceId}/api/v1/publish-targets")).Status);
        }
        finally
        {
            if (console is not null) { await console.StopAsync(); await console.DisposeAsync(); }
            if (workspace is not null) { await workspace.StopAsync(); await workspace.DisposeAsync(); }
            if (runnerProcess is not null) await runnerProcess.DisposeAsync();
            TestFolders.Delete(root);
        }
    }
}
