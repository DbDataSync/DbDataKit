using System.Data.Common;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Connections;
using DbDataKit.Connections.Api.Database;
using DbDataKit.Connectors;
using DbDataKit.Hosting.Startup;
using DbDataKit.OdbcProxy;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataOdbcProxy;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataKit.Server.Servers.Tests;

/// <summary>
/// An ODBC proxy joined to a real console, in this process: an administrator publishes a source through the console's relay, a Runner group the console's
/// policy lets read it reads it with its suite certificate, a group the policy does not list is refused, and the proxy keeps serving the source after a
/// restart while the console is stopped. Each read is in the proxy's audit with the group and the run it was for. A build machine has no ODBC driver for an Access file, so the proxy opens a DuckDB file in its place
/// (<see cref="DuckDbInPlaceOfOdbc"/>), after resolving the source's login from its store as it does for a driver.
/// </summary>
public sealed class ProxySourcesThroughConsoleTests : IAsyncLifetime
{
    private const string Group = "runner-group-1";
    private const string ProxyGroup = "plant-a";
    private readonly string root = Path.Combine(Path.GetTempPath(), "ddk-e2e-proxy-" + Guid.NewGuid().ToString("N")[..8]);
    private DbDataKit.Trust.SuiteTrustFolder caller = null!;
    private WebApplication console = null!;
    private WebApplication? proxy;
    private HttpClient http = null!;
    private string adminId = null!;
    private string viewerId = null!;
    private string proxyId = null!;
    private ProxySettings settings = null!;
    private X509Certificate2 proxyCertificate = null!;
    private DuckDbInPlaceOfOdbc driver = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private string ProxyDirectory => Path.Combine(root, "proxy");

    public async ValueTask InitializeAsync()
    {
        var consoleDirectory = Path.Combine(root, "console");
        Directory.CreateDirectory(ProxyDirectory);
        Directory.CreateDirectory(consoleDirectory);
        var sales = Path.Combine(root, "sales.duckdb");
        await using (var db = await DatabaseConnector.OpenAsync(new ConnectionContext
        {
            Definition = new ConnectionDefinition { Name = "sales", Engine = EngineNames.DuckDb, Access = AccessMode.Readwrite, Address = new AddressSpec { Database = sales } },
        }, cancellationToken: Ct))
        {
            await db.ExecuteAsync(new DatabaseCommand("CREATE TABLE orders (id INTEGER, region VARCHAR)"), Ct);
            await db.ExecuteAsync(new DatabaseCommand("INSERT INTO orders VALUES (1, 'east'), (2, 'west'), (3, 'east')"), Ct);
        }
        driver = new DuckDbInPlaceOfOdbc(sales);

        proxyCertificate = ProxyServer.Certificate(SuiteServices.OdbcProxy32, ProxyDirectory);
        await StartProxyAsync();

        console = TestConsole.Build(new ConsoleSettings(consoleDirectory, new Uri("https://localhost:0")), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"));
        await console.StartAsync(Ct);
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(console.Urls.First()) };
        var accounts = console.Services.GetRequiredService<IUserAccounts>();
        adminId = accounts.CreateUser("Ada Admin", null).Id;
        // the policy lets the Runners of the group read the source sales through the proxies of group plant-a
        Assert.Null(console.Services.GetRequiredService<ConsoleSuiteTrust>().SavePolicy(
            $"schema: {DbDataKit.Trust.TrustPolicy.Schema}\nrules:\n  - caller: runner/{Group}\n    read_source: sales\n    proxy: proxy/{ProxyGroup}\n"));
        proxyId = (await JoinProxyAsync("Access proxy")).InstanceId;
        // an instance of the Runner group, as the caller: its suite certificate from the same console
        caller = new DbDataKit.Trust.SuiteTrustFolder(Path.Combine(root, "runner-trust"), new DbDataKit.Trust.FileSuiteKeys(Path.Combine(root, "runner-key.pem")));
        await TestJoins.IssueAsync(console, caller, "127.0.0.1", "runner-1", DbDataKit.Trust.SuiteKinds.Runner, Group);
        await PublishAsync();
        viewerId = TestPeople.Create(console.Services, "Val Viewer", ConsoleRole.Viewer).Id;
    }

    /// <summary>Joins the proxy as its join token does: its suite certificate of group plant-a, listed by the console, holding the console's policy.</summary>
    private Task<RegisteredInstance> JoinProxyAsync(string name) =>
        TestJoins.JoinAsync(console, proxy!.Services.GetRequiredService<SuiteTrustService>().Folder, settings.Listen[0], settings.InstanceId(), DbDataKit.Trust.SuiteKinds.Proxy, ProxyGroup,
            ServerRole.Admin, name, ProxyServer.JoinProduct(SuiteServices.OdbcProxy32));

    /// <summary>The console's policy now, kept by the proxy and the caller as the console's push keeps it: it lists every certificate the console issued.</summary>
    private async Task PublishAsync()
    {
        await TestJoins.PublishToAsync(console, proxy!.Services.GetRequiredService<SuiteTrustService>().Folder);
        await TestJoins.PublishToAsync(console, caller);
    }

    /// <summary>Starts the 32-bit program's host on its folder, as a service start does: its sources, its suite certificate and the policy come from the folder.</summary>
    private async Task StartProxyAsync()
    {
        proxy = await DbDataKit.Testing.TestPorts.StartAsync(() =>
        {
            settings = new ProxySettings(SuiteServices.OdbcProxy32, ProxyDirectory, [new Uri($"https://127.0.0.1:{DbDataKit.Testing.TestPorts.Free()}")],
                new Uri($"https://127.0.0.1:{DbDataKit.Testing.TestPorts.Free()}"));
            return ProxyServer.Build(settings, proxyCertificate, _ => { }, _ => driver);
        });
    }

    private async Task StopProxyAsync()
    {
        if (proxy is null) return;
        await proxy.StopAsync(Ct);
        await proxy.DisposeAsync();
        proxy = null;
    }

    public async ValueTask DisposeAsync()
    {
        http?.Dispose();
        if (console is not null) await console.DisposeAsync();
        if (proxy is not null) await proxy.DisposeAsync();
        TestFolders.Delete(root);
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> As(string person, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={TestPeople.Session(console.Services, person)}");
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        return (response.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
    }

    /// <summary>The regions the caller in <paramref name="from"/> reads from the source sales, through the proxy's Flight listener with its suite certificate.</summary>
    private async Task<List<string>> ReadRegionsAsync(DbDataKit.Trust.SuiteTrustFolder from)
    {
        await using var connection = await OdbcProxyConnection.OpenAsync(new DbDataKit.Trust.SuiteClient(from), new OdbcProxyEndpoint(settings.FlightListen, ProxyGroup), "sales", onBehalfOf: "run:42", ct: Ct);
        await using var result = await connection.QueryAsync(new DatabaseCommand("SELECT region FROM orders WHERE region = 'east' ORDER BY id"), cancellationToken: Ct);
        var regions = new List<string>();
        await foreach (var batch in result.ReadBatchesAsync(Ct))
            for (var i = 0; i < batch.Length; i++) regions.Add(((Apache.Arrow.StringArray)batch.Column(0)).GetString(i));
        return regions;
    }

    [Fact]
    public async Task A_source_published_through_the_console_is_served_also_after_a_restart_with_the_console_stopped_and_each_read_is_audited()
    {
        var reference = ProxySources.LoginReference("sales");
        var connectionString = "Driver={Microsoft Access Driver (*.mdb, *.accdb)};Dbq=C:\\data\\sales.accdb;Uid=reader;Pwd=" + reference;

        // a viewer reads the proxy's sources and may not publish one; the relay refuses before the proxy is asked, and a call outside the proxy's table is not relayed at all
        var (viewerPut, viewerBody) = await As(viewerId, HttpMethod.Put, $"/relay/{proxyId}/api/v1/sources/sales", new { connection_string = connectionString });
        Assert.True(viewerPut == HttpStatusCode.Forbidden, $"{viewerPut} {viewerBody}");
        Assert.Equal(HttpStatusCode.OK, (await As(viewerId, HttpMethod.Get, $"/relay/{proxyId}/api/v1/sources")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await As(adminId, HttpMethod.Get, $"/relay/{proxyId}/api/v1/certificate")).Status);

        // the administrator publishes the source with its password; the proxy keeps the password in its store and the file holds the reference
        var (put, published) = await As(adminId, HttpMethod.Put, $"/relay/{proxyId}/api/v1/sources/sales",
            new { connection_string = connectionString, logins = new Dictionary<string, string> { [reference] = "Pa55-word" } });
        Assert.True(put == HttpStatusCode.OK, $"{put} {published}");
        Assert.True((bool)published!["valid"]!, published.ToJsonString());
        Assert.True((bool)published["logins"]![0]!["held"]!);
        Assert.DoesNotContain("Pa55-word", File.ReadAllText(Path.Combine(ProxyDirectory, ProxySources.FolderName, "sales.yaml")), StringComparison.Ordinal);
        var (tested, test) = await As(adminId, HttpMethod.Post, $"/relay/{proxyId}/api/v1/sources/sales/test");
        Assert.True(tested == HttpStatusCode.OK && (bool)test!["ok"]!, $"{tested} {test}");

        // the Runner group the policy lists reads it with its suite certificate; the proxy resolved the password from its store for the driver
        Assert.Equal(["east", "east"], await ReadRegionsAsync(caller));
        Assert.EndsWith("Pwd=Pa55-word", driver.LastLogin, StringComparison.Ordinal);

        // the console stops, the proxy restarts on its folder and serves the source from what it kept
        await console.StopAsync(Ct);
        await StopProxyAsync();
        driver.LastLogin = null;
        await StartProxyAsync();
        Assert.Equal(["east", "east"], await ReadRegionsAsync(caller));
        Assert.EndsWith("Pwd=Pa55-word", driver.LastLogin, StringComparison.Ordinal);

        // the audit names the person who published it and, for each read, the caller's suite name, its group, its instance and the run
        var entries = new FileAuditLog(Path.Combine(ProxyDirectory, ProxyAudit.FileName)).Read(100);
        Assert.Contains(entries, e => e is { Command: "source.write", Target: "sales", Outcome: "ok", UserName: "Ada Admin" });
        var reads = entries.Where(e => e.Command == "source.query").ToList();
        Assert.Equal(2, reads.Count);
        Assert.All(reads, e => Assert.Equal(($"dbdatakit:runner:{Group}:runner-1", Group, "sales", "ok", "peer:runner-1", "for run:42"), (e.ConsoleId, e.UserId, e.Target, e.Outcome, e.TokenId, e.Detail)));
        Assert.DoesNotContain(entries, e => JsonSerializer.Serialize(e).Contains("Pa55-word", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_Runner_group_the_policy_does_not_list_is_refused_the_source_naming_the_source_and_its_group()
    {
        var reference = ProxySources.LoginReference("sales");
        Assert.Equal(HttpStatusCode.OK, (await As(adminId, HttpMethod.Put, $"/relay/{proxyId}/api/v1/sources/sales", new
        {
            connection_string = "Driver={Microsoft Access Driver (*.mdb, *.accdb)};Dbq=C:\\data\\sales.accdb;Uid=reader;Pwd=" + reference,
            logins = new Dictionary<string, string> { [reference] = "Pa55-word" },
        })).Status);

        // an instance of another Runner group, with a suite certificate from the same console: the policy lists no rule for its group
        var other = new DbDataKit.Trust.SuiteTrustFolder(Path.Combine(root, "other-trust"), new DbDataKit.Trust.FileSuiteKeys(Path.Combine(root, "other-key.pem")));
        await TestJoins.IssueAsync(console, other, "127.0.0.1", "runner-9", DbDataKit.Trust.SuiteKinds.Runner, "runner-group-2");
        await PublishAsync();
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => ReadRegionsAsync(other));
        Assert.Contains("the source 'sales'", refused.Message, StringComparison.Ordinal);
        Assert.Contains("runner group runner-group-2", refused.Message, StringComparison.Ordinal);

        // the group the policy lists reads it, and the proxy's audit names the refusal with the other group
        Assert.Equal(["east", "east"], await ReadRegionsAsync(caller));
        var entries = new FileAuditLog(Path.Combine(ProxyDirectory, ProxyAudit.FileName)).Read(100);
        Assert.Contains(entries, e => e.Command.StartsWith("source.", StringComparison.Ordinal) && e.UserId == "runner-group-2" && e.Outcome.StartsWith("refused", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_source_is_kept_in_the_consoles_repository_and_a_proxy_that_replaces_a_lost_one_gets_it_back_and_reads_only_once_its_login_is_typed()
    {
        var reference = ProxySources.LoginReference("sales");
        var connectionString = "Driver={Microsoft Access Driver (*.mdb, *.accdb)};Dbq=C:\\data\\sales.accdb;Uid=reader;Pwd=" + reference;
        Assert.Equal(HttpStatusCode.OK, (await As(adminId, HttpMethod.Put, $"/relay/{proxyId}/api/v1/sources/sales",
            new { connection_string = connectionString, logins = new Dictionary<string, string> { [reference] = "Pa55-word" } })).Status);

        // the console takes the change into its repository in the administrator's name; the password never goes there
        var distribution = console.Services.GetRequiredService<ConsoleConfigDistribution>();
        var instances = console.Services.GetRequiredService<ConsoleInstances>();
        await distribution.SyncAsync(instances.Registry.Find(proxyId)!, Ct);
        var config = console.Services.GetRequiredService<ConsoleConfigRepository>();
        var history = config.History(ConsoleConfigDistribution.FolderOf(proxyId) + "sources/sales.yaml");
        Assert.Contains(history, c => c.Message.Contains("Publish the source 'sales'", StringComparison.Ordinal) && c.AuthorName.StartsWith("Ada Admin", StringComparison.Ordinal));
        var (commit, part) = distribution.PartOf(proxyId);
        Assert.Contains(reference, part["sources/sales.yaml"], StringComparison.Ordinal);
        Assert.DoesNotContain("Pa55-word", part["sources/sales.yaml"], StringComparison.Ordinal);
        var status = distribution.Statuses().Single(s => s.Server == proxyId);
        Assert.True(status.KeepsCopy && !status.Behind, status.Problem);
        Assert.Equal(commit, status.Held);

        // the proxy's machine is lost: a new proxy joins in its place, and the lost one is forgotten
        var lost = proxyId;
        await StopProxyAsync();
        Directory.Delete(ProxyDirectory, recursive: true);
        Directory.CreateDirectory(ProxyDirectory);
        proxyCertificate = ProxyServer.Certificate(SuiteServices.OdbcProxy32, ProxyDirectory);
        await StartProxyAsync();
        proxyId = (await JoinProxyAsync("Access proxy 2")).InstanceId;
        await PublishAsync();
        Assert.NotEqual(lost, proxyId);
        var (early, refusedEarly) = await As(adminId, HttpMethod.Post, $"/api/config/servers/{proxyId}/replace?from={lost}");
        Assert.True(early == HttpStatusCode.Conflict && ((string?)refusedEarly!["error"])!.Contains("is still registered", StringComparison.Ordinal), $"{early} {refusedEarly}");
        Assert.True(await instances.RemoveAsync(lost, TestContext.Current.CancellationToken));

        var (replaced, after) = await As(adminId, HttpMethod.Post, $"/api/config/servers/{proxyId}/replace?from={lost}");
        Assert.True(replaced == HttpStatusCode.OK && !(bool)after!["behind"]!, $"{replaced} {after}");
        Assert.Contains(reference, File.ReadAllText(Path.Combine(ProxyDirectory, ProxySources.FolderName, "sales.yaml")), StringComparison.Ordinal);

        // the source is back, but the proxy holds no login for it: a read is refused until an administrator types it
        var refused = await Assert.ThrowsAnyAsync<Exception>(() => ReadRegionsAsync(caller));
        Assert.Contains("login", refused.Message, StringComparison.OrdinalIgnoreCase);
        var (listed, view) = await As(adminId, HttpMethod.Get, $"/relay/{proxyId}/api/v1/sources/sales");
        Assert.True(listed == HttpStatusCode.OK && !(bool)view!["valid"]!, $"{listed} {view}");
        Assert.Equal(HttpStatusCode.OK, (await As(adminId, HttpMethod.Put, $"/relay/{proxyId}/api/v1/sources/sales",
            new { connection_string = connectionString, version = (string?)view["version"], logins = new Dictionary<string, string> { [reference] = "Pa55-word" } })).Status);
        Assert.Equal(["east", "east"], await ReadRegionsAsync(caller));
    }

    [Fact]
    public async Task A_password_written_into_a_source_on_the_proxys_machine_holds_the_proxy_back_and_never_enters_the_repository()
    {
        var instances = console.Services.GetRequiredService<ConsoleInstances>();
        var distribution = console.Services.GetRequiredService<ConsoleConfigDistribution>();
        await distribution.SyncAsync(instances.Registry.Find(proxyId)!, Ct);
        Directory.CreateDirectory(Path.Combine(ProxyDirectory, ProxySources.FolderName));
        File.WriteAllText(Path.Combine(ProxyDirectory, ProxySources.FolderName, "sales.yaml"),
            ProxySources.FileText("sales", "Driver={Microsoft Access Driver (*.mdb, *.accdb)};Dbq=C:\\data\\sales.accdb;Uid=reader;Pwd=Typed-by-hand"));

        var status = await distribution.SyncAsync(instances.Registry.Find(proxyId)!, Ct);

        Assert.Equal(ConfigBlock.SecretKind, status.Block?.Kind);
        Assert.Contains("sources/sales.yaml at line 6 (connection_string: Pwd)", status.Problem, StringComparison.Ordinal);
        Assert.DoesNotContain("Typed-by-hand", status.Problem, StringComparison.Ordinal);
        Assert.Empty(distribution.PartOf(proxyId).Files);
    }

    /// <summary>Opens a DuckDB file where the proxy would open an ODBC source, and keeps the login the proxy resolved for it.</summary>
    private sealed class DuckDbInPlaceOfOdbc(string file) : IDbProvider
    {
        private readonly IDbProvider duckDb = ShippedConnectors.Databases.TryGet(EngineNames.DuckDb, out var found) ? found : throw new InvalidOperationException("DuckDB is not shipped.");

        public string? LastLogin { get; set; }

        private ConnectionContext InPlace(ConnectionContext context)
        {
            LastLogin = context.Login?.ConnectionString?.RevealString();
            Assert.True(context.ReadOnly);
            return new ConnectionContext { Definition = InPlace(context.Definition) };
        }

        private ConnectionDefinition InPlace(ConnectionDefinition definition) =>
            new() { Name = definition.Name, Engine = EngineNames.DuckDb, Access = AccessMode.Readonly, Address = new AddressSpec { Database = file } };

        public DbDataKit.Dialect.EngineId Engine => duckDb.Engine;
        public DbDataKit.Dialect.EngineCaps Caps => duckDb.Caps;
        public IConnectionStringComposer Composer => duckDb.Composer;
        public ReadOnlySession ReadOnly => duckDb.ReadOnly;
        public IFailureMapper FailureMapper => duckDb.FailureMapper;
        public DbDataKit.Dialect.ISqlDialect Dialect(ConnectionDefinition definition) => duckDb.Dialect(InPlace(definition));
        public DbConnection Create(ConnectionContext context) => duckDb.Create(InPlace(context));
        public Task<DbConnection> OpenAsync(ConnectionContext context, CancellationToken ct = default) => duckDb.OpenAsync(InPlace(context), ct);
        public Task<ConnectionTestResult> TestAsync(ConnectionContext context, CancellationToken ct = default) => duckDb.TestAsync(InPlace(context), ct);
    }
}
