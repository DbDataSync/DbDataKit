using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Hosting.Certificates;
using DbDataKit.Outbound;
using DbDataKit.Jobs;
using DbDataKit.Serving.Notify;
using DbDataKit.State;
using DbDataKit.Testing.State;
using DbDataKit.Web.Trust;
using DbDataRunner.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataRunner.Tests;

/// <summary>
/// The Runner group's outbound list, kept in the group's state, on a real server: a run's data change reaches a Gateway whose address is listed, and the same Gateway at an address that is not listed is
/// refused before anything connects and audited; the list is read and changed on the management API and with `outbound set`; the runner's connections are checked against it when it starts and when it
/// changes, a list that cuts one off needs a confirmation, a copy on an unlisted host is refused, and a connection whose secret names another address than the one stored with it is refused naming both.
/// </summary>
public sealed class RunnerOutboundTests : IAsyncDisposable
{
    private readonly string gatewayDirectory = Directory.CreateTempSubdirectory("dbdr-ob-gw-").FullName;
    private readonly List<string> received = [];
    private WebApplication? gateway;

    public async ValueTask DisposeAsync()
    {
        if (gateway is not null) await gateway.DisposeAsync();
        try { Directory.Delete(gatewayDirectory, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp */ }
    }

    // the group's list, in runner.yaml of the runner's copy of the console's configuration
    private static GroupOutboundList ListOf(RunnerHarness h) => new(DbDataKit.Runner.Api.RunnerGroupConfig.Open(DbDataKit.Runner.Api.RunnerConfigCopyApi.Open(h.Settings.Volume)));

    private static readonly DbDataKit.Config.Git.GitAuthor Tester = new("A test", "test@runner.console.invalid");

    /// <summary>
    /// A Gateway's cache route over HTTPS on this machine, admitted by the runner's console as the Gateway group <c>edge</c>: it serves its suite
    /// certificate, so the runner's call takes it, and takes a data change and says it served it.
    /// </summary>
    private async Task<int> StartGatewayAsync(RunnerHarness h)
    {
        var folder = new DbDataKit.Trust.SuiteTrustFolder(DbDataKit.Trust.SuiteTrustFolder.In(gatewayDirectory), new DbDataKit.Trust.FileSuiteKeys(Path.Combine(gatewayDirectory, "key.pem")));
        await h.SuiteConsole.AdmitAsync(folder, DbDataKit.Trust.SuiteKinds.Gateway, "edge", "gateway-1");
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(IPAddress.Loopback, 0, l => l.UseSuiteHttps(new SuiteListener(folder, () => null))));
        gateway = builder.Build();
        gateway.UseManagementApiVersion();
        gateway.MapPost("/api/v1/cache/changed", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body);
            var body = await reader.ReadToEndAsync();
            lock (received) received.Add(body);
            return Results.Json(new { served = true });
        });
        await gateway.StartAsync();
        return new Uri(gateway.Urls.First()).Port;
    }

    private List<string> Snapshot() { lock (received) return [.. received]; }

    private static void WriteConnection(RunnerHarness h, string name, string host, int port)
    {
        var folder = Path.Combine(h.Directory, "connections");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, name + ".yaml"), $"schema: connection/2\nname: {name}\nengine: postgres\naddress: {{ host: {host}, port: {port}, database: d }}\n");
    }

    [Fact]
    public async Task An_instance_at_an_unlisted_address_is_refused_and_audited_and_the_notice_goes_to_a_listed_instance()
    {
        await using var h = new RunnerHarness();
        var port = await StartGatewayAsync(h);
        ListOf(h).Save([$"https://127.0.0.1:{port}"], Tester);
        // the group's link names two instances of the Gateway group edge: the first at an address the list leaves out, the second at one it lists. The gate
        // refuses the first before it connects, and the notice goes on to the second instance
        DbDataKit.Runner.Api.RunnerGroupConfig.Open(DbDataKit.Runner.Api.RunnerConfigCopyApi.Open(h.Settings.Volume))
            .SetList(DbDataKit.Runner.Api.RunnerGroupConfig.GatewaysKey, [$"gateway/edge https://localhost:{port}", $"gateway/edge https://127.0.0.1:{port}"], "link the Gateway group edge", Tester);
        h.Install(SamplePackage.Task("reports"));
        await h.StartAsync();

        var (queued, _) = await h.PostAsync("/api/v1/tasks/sample/dev/reports/run");
        Assert.Equal(HttpStatusCode.Accepted, queued);

        await h.WaitAsync(() => Task.FromResult(Snapshot().Count > 0 ? Snapshot() : null), "the listed Gateway to be told");
        var refused = await h.WaitAsync(() => Task.FromResult(h.Audit.Read(new AuditQuery(Verb: StateOutboundAudit.Verb, Limit: 20)).FirstOrDefault()), "the refusal to be audited");
        Assert.Equal(($"localhost:{port}", AuditEvent.Refused, "system", "dbdatakit-runner"), (refused.Entry.TargetId, refused.Entry.Outcome, refused.Entry.ActorKind, refused.Entry.ActorId));
        Assert.Equal(RunnerOutbound.GatewayNotifyOperation, (string)JsonNode.Parse(refused.Entry.Detail!)!["operation"]!);
        Assert.Single(Snapshot());   // only the listed address was reached
        Assert.Contains(h.Log, l => l.Contains($"may not connect to localhost:{port}", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_groups_list_is_read_by_a_viewer_and_changed_by_an_administrator_who_confirms_a_list_that_cuts_off_a_connection()
    {
        await using var h = new RunnerHarness();
        ListOf(h).Save(["https://api.nuget.org", "tcp://sql01.internal:5432"], Tester);
        WriteConnection(h, "erp", "sql01.internal", 5432);
        await h.StartAsync();
        var gate = h.Services.GetRequiredService<OutboundGate>();

        var (status, body) = await h.GetAsync("/api/v1/outbound", ServerRole.Viewer);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True((bool)body!["restricted"]!);
        Assert.Equal(["https://api.nuget.org", "tcp://sql01.internal:5432"], body["entries"]!.AsArray().Select(e => (string)e!));
        Assert.Empty(body["connections"]!.AsArray());

        Assert.Equal(HttpStatusCode.Forbidden, (await h.CallAsync(HttpMethod.Put, "/api/v1/outbound", ServerRole.Operator, new { entries = new[] { "ssh://github.com" } })).Status);
        var (wrong, why) = await h.CallAsync(HttpMethod.Put, "/api/v1/outbound", ServerRole.Admin, new { entries = new[] { "https://api.nuget.org/v3/index.json" } });
        Assert.Equal(HttpStatusCode.BadRequest, wrong);
        Assert.Contains("https://api.nuget.org/v3/index.json", (string)why!["error"]!);

        // a list without the database's address: the check names the connection it cuts off, and a save without the confirmation is refused with nothing stored
        var (checkedStatus, check) = await h.CallAsync(HttpMethod.Post, "/api/v1/outbound/check", ServerRole.Admin, new { entries = new[] { "ssh://github.com" } });
        Assert.Equal(HttpStatusCode.OK, checkedStatus);
        Assert.Equal("erp", (string)check!["cut_off"]![0]!["connection"]!);
        var (unconfirmed, asked) = await h.CallAsync(HttpMethod.Put, "/api/v1/outbound", ServerRole.Admin, new { entries = new[] { "ssh://github.com" } });
        Assert.Equal(HttpStatusCode.Conflict, unconfirmed);
        Assert.Contains("erp", (string)asked!["error"]!);
        Assert.Equal(["https://api.nuget.org", "tcp://sql01.internal:5432"], ListOf(h).Load().Entries);

        var (changed, after) = await h.CallAsync(HttpMethod.Put, "/api/v1/outbound", ServerRole.Admin, new { entries = new[] { "ssh://github.com" }, confirm = true });
        Assert.Equal(HttpStatusCode.OK, changed);
        Assert.Equal(["ssh://github.com"], ListOf(h).Load().Entries);
        gate.Check("git.fetch", "github.com", 22);
        Assert.Throws<OutboundRefusedException>(() => gate.Check("package.fetch", "api.nuget.org", 443));
        // the connection the list now leaves out is flagged on the card, in the status's problems and in the audit
        Assert.Equal("sql01.internal:5432", (string)after!["connections"]![0]!["destination"]!);
        var (_, runnerStatus) = await h.GetAsync("/api/v1/status", ServerRole.Viewer);
        Assert.Contains(runnerStatus!["problems"]!.AsArray(), p => (string)p!["subject"]! == "connection erp");
        Assert.Contains(h.Audit.Read(new AuditQuery(Verb: RunnerOutbound.ConnectionCheckVerb, Limit: 20)), r => r.Entry.TargetId == "erp");

        var (open, opened) = await h.CallAsync(HttpMethod.Put, "/api/v1/outbound", ServerRole.Admin, new { entries = (string[]?)null });
        Assert.Equal(HttpStatusCode.OK, open);
        Assert.False((bool)opened!["restricted"]!);
        Assert.Null(opened["entries"]);
        Assert.False(ListOf(h).Load().Restricted);
        gate.Check("package.fetch", "api.nuget.org", 443);

        var audited = h.Audit.Read(new AuditQuery(Verb: OutboundApi.SetVerb, Limit: 20));
        Assert.Equal(2, audited.Count(r => r.Entry.Outcome == AuditEvent.Ok));
        Assert.Equal(3, audited.Count(r => r.Entry.Outcome == AuditEvent.Refused));
    }

    /// <summary>`outbound set` changes the group's list in the state; the running server applies it within its refresh interval, as another instance of the group does.</summary>
    [Fact]
    public async Task The_command_sets_the_groups_list_and_a_running_server_applies_it()
    {
        await using var h = new RunnerHarness();
        h.Settings = h.Settings with { OutboundRefresh = TimeSpan.FromMilliseconds(200) };
        WriteConnection(h, "erp", "sql01.internal", 5432);
        await h.StartAsync();
        var gate = h.Services.GetRequiredService<OutboundGate>();
        Assert.False(gate.List.Restricted);

        async Task<(int Exit, string Out, string Error)> Run(params string[] args)
        {
            var (output, error) = (new StringWriter(), new StringWriter());
            var exit = await RunnerCli.Router(h.StateVariables).RunAsync([.. args, "--repo", h.Directory], new CliContext(output, error, new StringReader(""), CancellationToken.None));
            return (exit, output.ToString(), error.ToString());
        }

        var (cut, _, cutError) = await Run("outbound", "set", "ssh://github.com");
        Assert.NotEqual(0, cut);
        Assert.Contains("erp (sql01.internal:5432)", cutError);
        Assert.Null(ListOf(h).Text());

        var (exit, said, error) = await Run("outbound", "set", "ssh://github.com", "tcp://sql01.internal:5432");
        Assert.True(exit == 0, error);
        Assert.Contains("2 destinations", said);
        await h.WaitAsync(() => Task.FromResult(gate.List.Restricted ? gate : null), "the running server to apply the list");
        gate.Check("git.fetch", "github.com", 22);
        Assert.Contains("tcp://sql01.internal:5432", (await Run("outbound", "show")).Out);
        Assert.Contains(h.Audit.Read(new AuditQuery(Verb: OutboundCommand.SetVerb, Limit: 20)), r => r.Entry.ViaKind == "command" && r.Entry.Outcome == AuditEvent.Ok);

        Assert.Equal(0, (await Run("outbound", "clear")).Exit);
        await h.WaitAsync(() => Task.FromResult(gate.List.Restricted ? null : gate), "the running server to drop the list");
    }

    [Fact]
    public void An_outbound_line_left_in_server_yaml_stops_the_build_naming_where_the_list_lives()
    {
        var directory = Directory.CreateTempSubdirectory("dbdr-ob-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(directory, "server.yaml"), "outbound:\n  - https://api.nuget.org\n");
            var failure = Assert.Throws<OutboundSettingsException>(() => RunnerServer.Build(new RunnerSettings(directory, new Uri("https://127.0.0.1:0")) { State = TestFolderStates.For(directory).Settings }, RunnerServer.Certificate(directory), _ => { }, TestFolderStates.Environment(directory)));
            Assert.Contains("server.yaml", failure.Message);
            Assert.Contains("group's state", failure.Message);
            Assert.Contains("dbdatakit-runner outbound set", failure.Message);
        }
        finally
        {
            TestFolderStates.Release(directory);
            try { Directory.Delete(directory, true); } catch (IOException) { }
        }
    }

    /// <summary>`outbound_refresh_seconds` of server.yaml sets how often the server reads the group's list again; 10 seconds without it; a wrong value stops the build naming the file.</summary>
    [Fact]
    public async Task The_refresh_interval_comes_from_server_yaml()
    {
        await using (var h = new RunnerHarness())
        {
            await h.StartAsync();
            Assert.Equal(TimeSpan.FromSeconds(10), h.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<GroupOutboundRefresh>().Single().Interval);
        }

        await using (var h = new RunnerHarness())
        {
            File.WriteAllText(h.Settings.ServerYaml, "outbound_refresh_seconds: 45\n");
            await h.StartAsync();
            Assert.Equal(TimeSpan.FromSeconds(45), h.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<GroupOutboundRefresh>().Single().Interval);
        }

        await using (var h = new RunnerHarness())
        {
            File.WriteAllText(h.Settings.ServerYaml, "outbound_refresh_seconds: 0\n");
            var refused = Assert.Throws<OutboundSettingsException>(() => RunnerServer.Build(h.Settings, RunnerServer.Certificate(h.Directory), _ => { }, h.State));
            Assert.Contains("server.yaml", refused.Message);
            Assert.Contains("outbound_refresh_seconds", refused.Message);
        }
    }

    /// <summary>The `connections:` section of server.yaml sets which hosted calls the audit keeps and the handle limits; every call and 16 and 64 without it; a wrong value stops the build naming the file and the line.</summary>
    [Fact]
    public async Task The_hosted_audit_and_handle_limits_come_from_server_yaml()
    {
        await using (var h = new RunnerHarness())
        {
            await h.StartAsync();
            Assert.Equal(DbDataKit.Runner.Connectors.HostedConnectionSettings.Default, h.Services.GetRequiredService<DbDataKit.Runner.Connectors.HostedConnectionSettings>());
        }

        await using (var h = new RunnerHarness())
        {
            File.WriteAllText(h.Settings.ServerYaml, "connections:\n  audit: refusals\n  max_connections: 4\n  max_data_handles: 128\n");
            await h.StartAsync();
            var hosted = h.Services.GetRequiredService<DbDataKit.Runner.Connectors.HostedConnectionSettings>();
            Assert.Equal(DbDataKit.Runner.Connectors.HostedAuditLevel.OpensAndRefusals, hosted.Audit);
            Assert.Equal(4, hosted.Limits.Connections);
            Assert.Equal(128, hosted.Limits.Data);
        }

        await using (var h = new RunnerHarness())
        {
            File.WriteAllText(h.Settings.ServerYaml, "connections:\n  audit: some\n");
            var refused = Assert.Throws<DbDataKit.Runner.Connectors.HostedConnectionSettingsException>(() => RunnerServer.Build(h.Settings, RunnerServer.Certificate(h.Directory), _ => { }, h.State));
            Assert.Contains("server.yaml", refused.Message);
            Assert.Contains("`connections.audit` (line 2)", refused.Message);
        }
    }

    [Fact]
    public async Task A_copy_of_a_connection_on_an_unlisted_host_is_refused_naming_it()
    {
        await using var h = new RunnerHarness();
        ListOf(h).Save(["tcp://sql01.internal:5432"], Tester);
        await h.StartAsync();
        var (refused, why) = await h.CallAsync(HttpMethod.Put, "/api/v1/connection-copies/dwh", ServerRole.Admin,
            new { definition = "schema: connection/2\nname: dwh\nengine: postgres\naddress: { host: sql09.internal, port: 5432, database: d }\n" });
        Assert.Equal(HttpStatusCode.BadRequest, refused);
        Assert.Contains("sql09.internal:5432", (string)why!["error"]!);
        var (kept, _) = await h.CallAsync(HttpMethod.Put, "/api/v1/connection-copies/erp", ServerRole.Admin,
            new { definition = "schema: connection/2\nname: erp\nengine: postgres\naddress: { host: sql01.internal, port: 5432, database: d }\n" });
        Assert.Equal(HttpStatusCode.OK, kept);
    }

    /// <summary>
    /// A connection whose secret connection string goes to another host than the address it stores is flagged when the server starts, on the settings card, in the status's problems and in the audit,
    /// naming both; the list allows both hosts, so the mismatch alone is the problem.
    /// </summary>
    [Fact]
    public async Task A_connection_whose_secret_names_another_address_is_flagged_at_the_start()
    {
        // the engine reads an env: reference from the process's environment; the name is this test's own
        const string variable = "DBDATAKIT_TEST_RUNNER_OUTBOUND_ERP_STRING";
        Environment.SetEnvironmentVariable(variable, "Host=sql09.internal;Port=5432;Database=d;Username=u");
        await using var h = new RunnerHarness();
        ListOf(h).Save(["tcp://sql01.internal:5432", "tcp://sql09.internal:5432"], Tester);
        var folder = Path.Combine(h.Directory, "connections");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "erp.yaml"),
            $"schema: connection/2\nname: erp\nengine: postgres\naddress: {{ host: sql01.internal, port: 5432, database: d }}\nconnection_string_secret: env:{variable}\n");
        WriteConnection(h, "crm", "sql01.internal", 5432);
        await h.StartAsync();

        var flagged = await h.WaitAsync(async () =>
        {
            var (_, body) = await h.GetAsync("/api/v1/outbound", ServerRole.Viewer);
            return body!["connections"]!.AsArray().FirstOrDefault(c => (string)c!["connection"]! == "erp");
        }, "the mismatch to be flagged");
        Assert.Equal("sql09.internal:5432", (string)flagged!["destination"]!);
        Assert.Contains("sql01.internal:5432", (string)flagged["problem"]!);
        var (_, status) = await h.GetAsync("/api/v1/status", ServerRole.Viewer);
        Assert.Contains(status!["problems"]!.AsArray(), p => (string)p!["subject"]! == "connection erp");
        Assert.DoesNotContain(status["problems"]!.AsArray(), p => (string)p!["subject"]! == "connection crm");
        var audited = Assert.Single(h.Audit.Read(new AuditQuery(Verb: RunnerOutbound.ConnectionCheckVerb, Limit: 20)), r => r.Entry.TargetId == "erp");
        Assert.Contains("sql09.internal:5432", audited.Entry.Detail);
    }

    /// <summary>A connection given as a secret string is checked by the host and port the engine reads from it, compared with the address stored with the connection.</summary>
    [Fact]
    public void A_secret_that_names_another_address_than_the_stored_one_is_refused_naming_both()
    {
        var audit = new List<OutboundRefusal>();
        var gate = new OutboundGate(OutboundList.Parse(["tcp://sql01.internal:5432", "tcp://sql09.internal:5432"], "test"), "runner", new Recorder(audit));
        ConnectionGrant Grant(string secret) => new() { Slot = "source", Connection = "erp", Engine = EngineNames.Postgres, ConnectionStringSecret = secret };
        var stored = new DbDataKit.Connections.ConnectionDefinition { Name = "erp", Engine = EngineNames.Postgres, Address = new DbDataKit.Connections.AddressSpec { Host = "sql01.internal", Port = 5432 } };

        Assert.Null(RunnerConnectTest.Refusal(gate, Grant("Host=sql01.internal;Port=5432;Database=d"), stored));
        var mismatch = RunnerConnectTest.Refusal(gate, Grant("Host=sql09.internal;Port=5432;Database=d"), stored);
        Assert.Contains("sql01.internal:5432", mismatch);
        Assert.Contains("sql09.internal:5432", mismatch);
        Assert.Equal("sql01.internal:5432", Assert.Single(audit).Stored);

        var bare = new DbDataKit.Connections.ConnectionDefinition { Name = "erp", Engine = EngineNames.Postgres };
        Assert.Contains("not on the service's outbound list", RunnerConnectTest.Refusal(gate, Grant("Host=pg.other;Database=d"), bare));
        Assert.Contains("no host and port", RunnerConnectTest.Refusal(gate, Grant("Host=/var/run/postgresql;Database=d"), bare));
    }

    private sealed class Recorder(List<OutboundRefusal> entries) : IOutboundAudit
    {
        public void Refused(OutboundRefusal refusal) => entries.Add(refusal);
    }

    [Theory]
    [InlineData(EngineNames.SqlServer, "sql01.internal", null, "sql01.internal", 1433)]
    [InlineData(EngineNames.SqlServer, @"SQL01\Night", null, "sql01", 1433)]
    [InlineData(EngineNames.Postgres, "pg01", 5433, "pg01", 5433)]
    [InlineData(EngineNames.MariaDb, "db", null, "db", 3306)]
    [InlineData(EngineNames.Oracle, "ora", null, "ora", 1521)]
    public void A_connection_names_its_destination(string engine, string host, int? port, string expectedHost, int expectedPort) =>
        Assert.Equal(new OutboundDestination(expectedHost, expectedPort),
            DbDataKit.Connections.ConnectionDestinations.Stored(new DbDataKit.Connections.ConnectionDefinition { Engine = engine, Address = new DbDataKit.Connections.AddressSpec { Host = host, Port = port } }));

    [Theory]
    [InlineData(EngineNames.SqlServer, "Data Source=tcp:SQL01.internal,14330;Initial Catalog=x", "sql01.internal", 14330)]
    [InlineData(EngineNames.SqlServer, @"Server=sql01\Night;Database=x", "sql01", 1433)]
    [InlineData(EngineNames.Postgres, "Host=pg01,pg02;Port=5433", "pg01", 5433)]
    [InlineData(EngineNames.MySql, "Server=db.internal;Port=3307", "db.internal", 3307)]
    [InlineData(EngineNames.Oracle, "Data Source=tcps://ora.internal:2484/orcl", "ora.internal", 2484)]
    [InlineData(EngineNames.Oracle, "Data Source=(DESCRIPTION=(ADDRESS=(PROTOCOL=TCP)(HOST=ora2)(PORT=1522))(CONNECT_DATA=(SERVICE_NAME=x)))", "ora2", 1522)]
    public void A_connection_string_names_its_destination_through_the_engines_provider(string engine, string text, string host, int port) =>
        Assert.Equal(new OutboundDestination(host, port), DbDataKit.Connections.ConnectionDestinations.InString(RunnerOutbound.Providers, engine, text));

    [Theory]
    [InlineData(EngineNames.Oracle, "Data Source=ORCL_ALIAS")]
    [InlineData(EngineNames.SqlServer, "Data Source=np:\\\\.\\pipe\\sql\\query")]
    public void A_connection_string_that_names_no_address_gives_none(string engine, string text) => Assert.Null(DbDataKit.Connections.ConnectionDestinations.InString(RunnerOutbound.Providers, engine, text));
}
