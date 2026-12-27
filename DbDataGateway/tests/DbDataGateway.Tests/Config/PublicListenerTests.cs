using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Apps;
using DbDataKit.Identity;
using DbDataKit.Serving.Semantic;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.Serving;
using DbDataGateway.Server.State;
using DbDataGateway.Tests.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataGateway.Tests.Config;

/// <summary>
/// The Gateway's public listener: the modules that have no port of their own answer on one HTTPS port at <c>/-/&lt;module&gt;</c>, after the base path when one is set. One process serves sign-in, an app, a store read, a view,
/// a feed, an MCP call and the health checks on that port; a module with a port of its own answers there and not under its prefix; a module that is off answers 404 under its prefix; a <c>path</c> setting of a module is refused.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed class PublicListenerTests : IAsyncLifetime
{
    private const string Model = "sales_catalog";
    private const string Source = "sales-ro";
    private const string Analysts = "analysts";

    private const string Queries = """

        queries:
          revenue_by_region:
            description: Net revenue by region
            sql: SELECT customers.region, MEASURE(orders.net_revenue) AS net FROM sales_catalog GROUP BY ALL ORDER BY customers.region LIMIT 1000
        """;

    private const string Manifest = "schemaVersion: 1\nname: notes\nversion: 1.0.0\nentry: index.html\nroles: [viewer]\nmodels:\n  - model: territories\n    entities: {territory: [read, write]}\n";

    private readonly string dataDirectory = Path.Combine(Path.GetTempPath(), "dbgateway-public-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication? app;
    private int publicPort;

    private static int FreePort() => TestPorts.Free();

    private string ConfigDirectory => GatewayConfigFile.DirectoryIn(dataDirectory);

    public ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(ConfigDirectory, "connections"));
        File.WriteAllText(Path.Combine(ConfigDirectory, "server.yaml"), "schemaVersion: 2\ntls: { mode: selfSigned }\n");
        var file = Path.Combine(dataDirectory, "sales.duckdb");
        using (var connection = new DuckDB.NET.Data.DuckDBConnection("Data Source=" + file))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "semantic", "seed.sql"));
            command.ExecuteNonQuery();
        }
        File.WriteAllText(Path.Combine(ConfigDirectory, "connections", Source + ".yaml"), Conn.Yaml(Source, EngineNames.DuckDb, "Data Source=" + file, gateway: [$"groups: [{Analysts}]"]));
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (app is not null) { await app.StopAsync(); await app.DisposeAsync(); }
        TestFolder.Delete(dataDirectory);
    }

    private static HttpClient Trusting(string url) =>
        new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { BaseAddress = new Uri(url) };

    private Task StartAsync(IEnumerable<string> modules, params string[] more) => StartAsync(modules, null, null, more);

    /// <summary>
    /// Starts the host on <see cref="publicPort"/>. When a port was taken before the host bound it, the host is built again on a new public port, the
    /// apps host's sign-in <paramref name="client"/> (its id and callback path) is told the new callback, and <paramref name="perAttempt"/> gives the
    /// settings that name the other ports again.
    /// </summary>
    private async Task StartAsync(IEnumerable<string> modules, (string Id, string CallbackPath)? client, Func<string[]>? perAttempt, params string[] more)
    {
        var first = true;
        app = await TestPorts.StartAsync(() =>
        {
            if (!first)
            {
                publicPort = FreePort();
                if (client is { } c) new OidcClients(TestGateway.StateOf(dataDirectory)).SetRedirectUris(c.Id, [$"https://localhost:{publicPort}{c.CallbackPath}"]);
            }
            first = false;
            var args = new List<string> { $"--Gateway:DataDirectory={dataDirectory}", "--Gateway:Management:Enabled=false", "--Gateway:DefinitionPollSeconds=1", $"--Gateway:Public:Listen=https://127.0.0.1:{publicPort}" };
            args.AddRange(modules.Select((m, i) => $"--Gateway:Modules:{i}={m}"));
            args.AddRange(more);
            if (perAttempt is not null) args.AddRange(perAttempt());
            return TestGateway.Build([.. args]);
        });
    }

    private T Get<T>() where T : notnull => app!.Services.GetRequiredService<T>();

    private void PublishModel()
    {
        var models = Get<PublishedSemanticModels>();
        models.Publish(Model, File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "semantic", "catalog.yaml")) + Queries, null, "test", new Dictionary<string, string> { ["sqlserver_sales"] = Source }, [], DateTimeOffset.UtcNow);
        models.ServeNow(Model);
        Get<DefinitionFollower>().Poll();
    }

    /// <summary>A person of the home with a role on this server, and their personal access token.</summary>
    private string Person()
    {
        var state = Get<StateDatabase>();
        var (user, token) = HomeSeed.Person(state, "Ann", "ann@example.invalid", Analysts);
        var serverId = GatewayStoreModule.ServerIdOf(Get<Microsoft.Extensions.Options.IOptionsMonitor<GatewayOptions>>().CurrentValue, state);
        new HomeDirectory(state).Assign(AssignmentSubject.User(user.Id), serverId, ServerRole.Viewer | ServerRole.Author);
        return token;
    }

    /// <summary>Whether the feeds module itself answered: its not-found names its prefix, the listener's does not.</summary>
    private static async Task<bool> FeedsAnsweredAsync(HttpClient http, string token) =>
        (await (await CallAsync(http, HttpMethod.Get, "/-/feeds/api/v1/nothing", token)).Content.ReadAsStringAsync()).Contains("/-/feeds/api/v1/queries/", StringComparison.Ordinal);

    private static async Task<HttpResponseMessage> CallAsync(HttpClient http, HttpMethod method, string path, string? token, string? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return await http.SendAsync(request);
    }

    [Fact]
    public async Task One_process_serves_sign_in_an_app_a_store_read_a_view_a_feed_and_an_mcp_call_on_one_port()
    {
        publicPort = FreePort();
        // the state a person with a role on an app and the home's client for the apps host would be in
        string ada;
        string clientId;
        {
            var database = TestGateway.StateOf(dataDirectory);
            ada = new IdentityUserStore(database).CreateUser("Ada Lovelace", "ada@example.invalid").Id;
            new HomeDirectory(database).AssignApp(AssignmentSubject.User(ada), "acme", ServerRole.Viewer);
            var instances = new AppInstanceStore(new DefinitionStore(database));
            instances.PublishApp(new AppPackage(Manifest, new Dictionary<string, byte[]> { ["index.html"] = Encoding.UTF8.GetBytes("<html><head></head><body>hello notes</body></html>"), ["app.js"] = "1"u8.ToArray() }), "ada");
            instances.Save(new AppInstance("acme", "notes"), "ada");
            clientId = new OidcClients(database).Register("Apps", [$"https://localhost:{publicPort}/-/apps/-/callback"], confidential: false).Item1.ClientId;
        }
        await StartAsync(["identity", "apps", "store", "views", "feeds", "mcp"], (clientId, "/-/apps/-/callback"), null, $"--Gateway:Apps:RolesRefreshSeconds=1", $"--Gateway:Apps:Home:ClientId={clientId}");
        var state = Get<StateDatabase>();
        var token = Person();
        PublishModel();
        using var http = Trusting($"https://localhost:{publicPort}");

        // sign-in: the home is under /-/identity, its discovery document is at <issuer>/.well-known/openid-configuration and names the public port and the path as its issuer, its pages are served
        var discovery = JsonNode.Parse(await http.GetStringAsync("/-/identity/.well-known/openid-configuration"))!;
        Assert.Equal($"https://localhost:{publicPort}/-/identity", ((string)discovery["issuer"]!).TrimEnd('/'));
        Assert.Equal($"https://localhost:{publicPort}/-/identity/authorize", (string)discovery["authorization_endpoint"]!);
        Assert.Equal($"https://localhost:{publicPort}/-/identity/jwks", (string)discovery["jwks_uri"]!);
        var signIn = await http.GetAsync("/-/identity/sign-in");
        Assert.Equal(HttpStatusCode.OK, signIn.StatusCode);
        Assert.StartsWith("text/html", signIn.Content.Headers.ContentType!.MediaType);
        // the page calls the sign-in API under the home's versioned API path
        Assert.Contains("const API = \"/-/identity/api/v1\"", await signIn.Content.ReadAsStringAsync());
        Assert.Contains("const API = \"/-/identity/api/v1\"", await http.GetStringAsync("/-/identity/invite"));
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/-/identity/api/v1/auth/status")).StatusCode);
        // the API without its version, the old module paths and the home's old root paths are the listener's 404
        foreach (var old in new[] { "/-/identity/api/auth/status", "/identity/api/auth/status", "/identity/sign-in", "/identity/.well-known/openid-configuration", "/invite", "/api/auth/status", "/.well-known/openid-configuration", "/api/invites/check?code=x", "/" })
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync(old)).StatusCode);

        // the health checks are module paths too, and the old root path is gone
        Assert.Equal("Healthy", await http.GetStringAsync("/-/health/live"));
        var ready = await http.GetAsync("/-/health/ready");
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.True((bool)JsonNode.Parse(await ready.Content.ReadAsStringAsync())!["ready"]!);
        Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync("/health/live")).StatusCode);

        // an app: the host sends the browser to the home on the same port, the home returns it, and the shell is served
        var start = await http.GetAsync("/-/apps/acme/");
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        var authorize = new HttpRequestMessage(HttpMethod.Get, start.Headers.Location);
        Assert.Equal(publicPort, authorize.RequestUri!.Port);
        Assert.StartsWith($"https://localhost:{publicPort}/-/identity/authorize", start.Headers.Location!.AbsoluteUri);
        authorize.Headers.Add("Cookie", $"{GatewayIdentityModule.Auth.SessionCookie}={new IdentitySessionStore(state).Create(ada).Id}");
        var back = await http.SendAsync(authorize);
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        var callback = await http.GetAsync(back.Headers.Location);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        var cookie = callback.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(AppsEndpoints.SessionCookie + "=", StringComparison.Ordinal)).Split(';')[0];
        var shell = new HttpRequestMessage(HttpMethod.Get, "/-/apps/acme/");
        shell.Headers.Add("Cookie", cookie);
        var page = await http.SendAsync(shell);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("sandbox=", await page.Content.ReadAsStringAsync());

        // the frame's calls are under the instance's api/v1, its about page beside them, and the module's own paths under /-/apps/-/
        async Task<HttpResponseMessage> AsAda(HttpMethod method, string path, bool shell = false)
        {
            var request = new HttpRequestMessage(method, path);
            request.Headers.Add("Cookie", cookie);
            if (shell) request.Headers.Add("X-DbData-Shell", "1");
            return await http.SendAsync(request);
        }
        var brokered = await AsAda(HttpMethod.Post, "/-/apps/acme/api/v1/token", shell: true);
        Assert.Equal(HttpStatusCode.OK, brokered.StatusCode);
        Assert.Equal("app:acme", (string?)JsonNode.Parse(await brokered.Content.ReadAsStringAsync())!["audience"]);
        var about = await AsAda(HttpMethod.Get, "/-/apps/acme/about");
        Assert.Equal(HttpStatusCode.OK, about.StatusCode);
        Assert.StartsWith("text/html", about.Content.Headers.ContentType!.MediaType);
        var catalog = JsonNode.Parse(await (await AsAda(HttpMethod.Get, "/-/apps/-/api/v1/catalog")).Content.ReadAsStringAsync())!;
        Assert.Equal("/-/apps/acme/?launch", (string?)catalog["instances"]![0]!["launch"]);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/-/apps/-/shell.js")).StatusCode);
        // the frame's old calls and pages, and the catalog's old address, are gone
        foreach (var (method, old) in new[] { (HttpMethod.Post, "/-/apps/acme/_token"), (HttpMethod.Post, "/-/apps/acme/_storage"), (HttpMethod.Get, "/-/apps/acme/_about"), (HttpMethod.Get, "/-/apps/acme/_data/api/v1/models/m/schema"), (HttpMethod.Get, "/-/apps/catalog") })
            Assert.Equal(HttpStatusCode.NotFound, (await AsAda(method, old, shell: true)).StatusCode);

        // a store read: a caller with no token is refused by the store module, one with a token reads the models
        Assert.Equal(HttpStatusCode.Unauthorized, (await CallAsync(http, HttpMethod.Get, "/-/store/api/v1/models", null)).StatusCode);
        var models = await CallAsync(http, HttpMethod.Get, "/-/store/api/v1/models", token);
        Assert.Equal(HttpStatusCode.OK, models.StatusCode);
        Assert.NotNull(JsonNode.Parse(await models.Content.ReadAsStringAsync()));

        // a view: the person's own views
        var views = await CallAsync(http, HttpMethod.Get, "/-/views/api/v1/my/views", token);
        Assert.Equal(HttpStatusCode.OK, views.StatusCode);

        // a feed: a saved query's rows, and the module's own not-found names the prefix
        var feed = await CallAsync(http, HttpMethod.Get, $"/-/feeds/api/v1/queries/{Model}/revenue_by_region", token);
        Assert.Equal(HttpStatusCode.OK, feed.StatusCode);
        var rows = JsonNode.Parse(await feed.Content.ReadAsStringAsync())!;
        Assert.Equal("ok", (string?)rows["status"]);
        Assert.NotEmpty(rows["rows"]!.AsArray());
        var missing = await CallAsync(http, HttpMethod.Get, "/-/feeds/api/v1/nothing", token);
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains("/-/feeds/api/v1/queries/", await missing.Content.ReadAsStringAsync());

        // an MCP call
        var mcp = await CallAsync(http, HttpMethod.Post, "/-/mcp", token, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
        Assert.Equal(HttpStatusCode.OK, mcp.StatusCode);
        Assert.NotEmpty(JsonNode.Parse(await mcp.Content.ReadAsStringAsync())!["result"]!["tools"]!.AsArray());
        Assert.Equal(HttpStatusCode.Unauthorized, (await CallAsync(http, HttpMethod.Post, "/-/mcp", null, """{"jsonrpc":"2.0","id":1,"method":"ping"}""")).StatusCode);

        // the old module paths and a path nobody serves are 404s from the listener itself
        foreach (var path in new[] { "/apps/acme/", "/store/api/v1/models", "/views/api/v1/my/views", "/feeds/api/v1/nothing", "/mcp", "/nothing/here", "/-/nothing" })
            Assert.Equal(HttpStatusCode.NotFound, (await CallAsync(http, HttpMethod.Get, path, token)).StatusCode);
    }

    [Fact]
    public async Task Under_a_base_path_every_module_and_the_health_checks_answer_after_it_and_not_at_the_root()
    {
        publicPort = FreePort();
        string ada, clientId;
        {
            var database = TestGateway.StateOf(dataDirectory);
            ada = new IdentityUserStore(database).CreateUser("Ada Lovelace", "ada@example.invalid").Id;
            new HomeDirectory(database).AssignApp(AssignmentSubject.User(ada), "acme", ServerRole.Viewer);
            var instances = new AppInstanceStore(new DefinitionStore(database));
            instances.PublishApp(new AppPackage(Manifest, new Dictionary<string, byte[]> { ["index.html"] = Encoding.UTF8.GetBytes("<html><head></head><body>hello notes</body></html>"), ["app.js"] = "1"u8.ToArray() }), "ada");
            instances.Save(new AppInstance("acme", "notes"), "ada");
            // the redirect URI of the apps host is under the base path
            clientId = new OidcClients(database).Register("Apps", [$"https://localhost:{publicPort}/data/-/apps/-/callback"], confidential: false).Item1.ClientId;
        }
        await StartAsync(["identity", "apps", "store", "views", "feeds", "mcp"], (clientId, "/data/-/apps/-/callback"), null, "--Gateway:Apps:RolesRefreshSeconds=1", $"--Gateway:Apps:Home:ClientId={clientId}",
            "--Gateway:Public:BasePath=/data");
        var state = Get<StateDatabase>();
        var token = Person();
        PublishModel();
        using var http = Trusting($"https://localhost:{publicPort}");

        // identity: discovery, pages, the API and the issuer under the base path
        var discovery = JsonNode.Parse(await http.GetStringAsync("/data/-/identity/.well-known/openid-configuration"))!;
        Assert.Equal($"https://localhost:{publicPort}/data/-/identity", ((string)discovery["issuer"]!).TrimEnd('/'));
        Assert.Equal($"https://localhost:{publicPort}/data/-/identity/authorize", (string)discovery["authorization_endpoint"]!);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/data/-/identity/sign-in")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/data/-/identity/invite")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/data/-/identity/api/v1/auth/status")).StatusCode);
        Assert.Equal("Healthy", await http.GetStringAsync("/data/-/health/live"));
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync("/data/-/health/ready")).StatusCode);

        // an app: the host sends the browser to the home under the base path, with the redirect URI under it, and the shell is served there
        var start = await http.GetAsync("/data/-/apps/acme/");
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        Assert.StartsWith($"https://localhost:{publicPort}/data/-/identity/authorize", start.Headers.Location!.AbsoluteUri);
        Assert.Contains(Uri.EscapeDataString($"https://localhost:{publicPort}/data/-/apps/-/callback"), start.Headers.Location!.Query);
        var authorize = new HttpRequestMessage(HttpMethod.Get, start.Headers.Location);
        authorize.Headers.Add("Cookie", $"{GatewayIdentityModule.Auth.SessionCookie}={new IdentitySessionStore(state).Create(ada).Id}");
        var back = await http.SendAsync(authorize);
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        var callback = await http.GetAsync(back.Headers.Location);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        var cookie = callback.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(AppsEndpoints.SessionCookie + "=", StringComparison.Ordinal));
        Assert.Contains("path=/data/-/apps/", cookie);
        var shell = new HttpRequestMessage(HttpMethod.Get, "/data/-/apps/acme/");
        shell.Headers.Add("Cookie", cookie.Split(';')[0]);
        var page = await http.SendAsync(shell);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync();
        Assert.Contains("data-base=\"/data/-/apps\"", html);
        Assert.DoesNotContain("src=\"/apps/", html);

        // the other modules answer under the base path
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(http, HttpMethod.Get, "/data/-/store/api/v1/models", token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(http, HttpMethod.Get, "/data/-/views/api/v1/my/views", token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(http, HttpMethod.Get, $"/data/-/feeds/api/v1/queries/{Model}/revenue_by_region", token)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(http, HttpMethod.Post, "/data/-/mcp", token, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""")).StatusCode);

        // at the root nothing answers
        foreach (var path in new[] { "/-/identity/sign-in", "/-/identity/.well-known/openid-configuration", "/-/apps/acme/", "/-/store/api/v1/models", "/-/views/api/v1/my/views", "/-/feeds/api/v1/nothing", "/-/mcp", "/-/health/live", "/" })
            Assert.Equal(HttpStatusCode.NotFound, (await CallAsync(http, HttpMethod.Get, path, token)).StatusCode);
    }

    /// <summary>A client that sends every request to the public listener, whatever name its address has: the name rides in the TLS handshake and the Host header as a browser's would.</summary>
    private HttpClient Named() =>
        new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false, UseCookies = false, UseProxy = false,
#pragma warning disable CA5359 // the test server's own self-signed certificate; the test checks what it serves, not who it is
            SslOptions = { RemoteCertificateValidationCallback = (_, _, _, _) => true },
#pragma warning restore CA5359
            ConnectCallback = async (_, ct) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                await socket.ConnectAsync(IPAddress.Loopback, publicPort, ct);
                return new NetworkStream(socket, ownsSocket: true);
            },
        });

    [Fact]
    public async Task Two_bound_names_serve_two_instances_at_their_roots_every_module_path_stays_but_no_other_instances_and_an_unbound_root_goes_to_the_default_app_host()
    {
        publicPort = FreePort();
        string ada, clientId;
        {
            var database = TestGateway.StateOf(dataDirectory);
            ada = new IdentityUserStore(database).CreateUser("Ada Lovelace", "ada@example.invalid").Id;
            new HomeDirectory(database).AssignApp(AssignmentSubject.User(ada), "acme", ServerRole.Viewer);
            new HomeDirectory(database).AssignApp(AssignmentSubject.User(ada), "globex", ServerRole.Viewer);
            var instances = new AppInstanceStore(new DefinitionStore(database));
            instances.PublishApp(new AppPackage(Manifest, new Dictionary<string, byte[]> { ["index.html"] = Encoding.UTF8.GetBytes("<html><head></head><body>hello notes</body></html>"), ["app.js"] = "1"u8.ToArray() }), "ada");
            instances.Save(new AppInstance("acme", "notes"), "ada");
            instances.Save(new AppInstance("globex", "notes"), "ada");
            clientId = new OidcClients(database).Register("Apps", [$"https://localhost:{publicPort}/-/apps/-/callback"], confidential: false).Item1.ClientId;
        }
        Directory.CreateDirectory(Path.Combine(ConfigDirectory, "gateway"));
        File.WriteAllText(Path.Combine(ConfigDirectory, DbDataGateway.Server.Tls.HostNames.FileName),
            "schema: host-names/1\nnames:\n  - name: sales.example.test\n  - name: north.example.test\n  - name: spare.example.test\ndefaultAppHost: sales.example.test\n");
        var bindingsFile = Path.Combine(ConfigDirectory, HostBindings.FileName);
        File.WriteAllText(bindingsFile, HostBindings.ToFile(new HostBindingList([new HostBinding("sales.example.test", "acme"), new HostBinding("north.example.test", "globex")])));
        await StartAsync(["identity", "apps"], (clientId, "/-/apps/-/callback"), null, $"--Gateway:Apps:Home:ClientId={clientId}");
        var state = Get<StateDatabase>();
        using var http = Named();
        var sales = $"https://sales.example.test:{publicPort}";
        var north = $"https://north.example.test:{publicPort}";

        // starting the module made each bound name's callback a redirect URI of the client the apps host signs in with
        Assert.Contains($"{north}/-/apps/-/callback", new OidcClients(state).Find(clientId)!.RedirectUris);

        // sign-in at the first name: its callback is on that name, and the session cookie is limited to the path the instance is served at there
        var start = await http.GetAsync($"{sales}/");
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        Assert.Contains(Uri.EscapeDataString($"{sales}/-/apps/-/callback"), start.Headers.Location!.Query);
        var identityCookie = $"{GatewayIdentityModule.Auth.SessionCookie}={new IdentitySessionStore(state).Create(ada).Id}";
        var authorize = new HttpRequestMessage(HttpMethod.Get, start.Headers.Location);
        authorize.Headers.Add("Cookie", identityCookie);
        var back = await http.SendAsync(authorize);
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        Assert.StartsWith($"{sales}/-/apps/-/callback", back.Headers.Location!.AbsoluteUri);
        var callback = await http.GetAsync(back.Headers.Location);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        var set = callback.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(AppsEndpoints.SessionCookie + "=", StringComparison.Ordinal));
        Assert.Contains("path=/;", set + ";");
        var cookie = set.Split(';')[0];
        async Task<HttpResponseMessage> With(string url, string? accept = null)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Add("Cookie", cookie);
            if (accept is not null) request.Headers.Add("Accept", accept);
            return await http.SendAsync(request);
        }
        var page = await With($"{sales}/");
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("sandbox=", await page.Content.ReadAsStringAsync());

        // the second name asks the home again, and the home, which knows the person, sends them straight back: no sign-in page
        var second = await http.GetAsync($"{north}/");
        Assert.Equal(HttpStatusCode.Redirect, second.StatusCode);
        Assert.Contains(Uri.EscapeDataString($"{north}/-/apps/-/callback"), second.Headers.Location!.Query);
        var again = new HttpRequestMessage(HttpMethod.Get, second.Headers.Location);
        again.Headers.Add("Cookie", identityCookie);
        var returned = await http.SendAsync(again);
        Assert.Equal(HttpStatusCode.Redirect, returned.StatusCode);
        Assert.StartsWith($"{north}/-/apps/-/callback", returned.Headers.Location!.AbsoluteUri);

        // every module path stays the Gateway's on a bound name
        foreach (var host in new[] { sales, north })
        {
            Assert.Equal("Healthy", await http.GetStringAsync($"{host}/-/health/live"));
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"{host}/-/identity/sign-in")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"{host}/-/apps/-/shell.js")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await http.GetAsync($"{host}/-/nothing")).StatusCode);
        }

        // the session cookie at a bound name reaches every path there, so the other instance's page, token and data answer 404 on it, though the person holds a role on it; the name's own instance and the module's own paths answer
        async Task<HttpResponseMessage> Shell(HttpMethod method, string url)
        {
            var request = new HttpRequestMessage(method, url);
            request.Headers.Add("Cookie", cookie);
            request.Headers.Add("X-DbData-Shell", "1");
            if (method == HttpMethod.Post) request.Content = new StringContent("{}", Encoding.UTF8, "application/json");
            return await http.SendAsync(request);
        }
        foreach (var (method, path) in new[] { (HttpMethod.Get, "/-/apps/globex/"), (HttpMethod.Post, "/-/apps/globex/api/v1/token"), (HttpMethod.Post, "/-/apps/globex/api/v1/storage"), (HttpMethod.Get, "/-/apps/globex/api/v1/data/models/m/entities/e/rows"), (HttpMethod.Get, "/-/apps/globex/about"), (HttpMethod.Get, "/-/apps/globex/_app/index.html") })
            Assert.True((await Shell(method, $"{sales}{path}")).StatusCode == HttpStatusCode.NotFound, $"{method} {path} at {sales}");
        Assert.Equal(HttpStatusCode.OK, (await Shell(HttpMethod.Get, $"{sales}/-/apps/acme/")).StatusCode);
        Assert.NotEqual(HttpStatusCode.NotFound, (await Shell(HttpMethod.Post, $"{sales}/-/apps/acme/api/v1/token")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Shell(HttpMethod.Get, $"{sales}/-/apps/-/api/v1/catalog")).StatusCode);
        // a name nothing is bound to serves every instance under the module
        Assert.Equal(HttpStatusCode.Redirect, (await http.GetAsync($"https://spare.example.test:{publicPort}/-/apps/globex/")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await http.GetAsync($"https://spare.example.test:{publicPort}/-/apps/globex/_app/index.html")).StatusCode);

        // a name nothing is bound to: its root goes to the default app host's
        var spare = await http.GetAsync($"https://spare.example.test:{publicPort}/");
        Assert.Equal(HttpStatusCode.Redirect, spare.StatusCode);
        Assert.Equal($"{sales}/", spare.Headers.Location!.AbsoluteUri);

        // with nothing bound to the default app host, the root is a 404: a page for a browser, JSON for everything else
        File.WriteAllText(bindingsFile, HostBindings.ToFile(new HostBindingList([new HostBinding("north.example.test", "globex")])));
        File.SetLastWriteTimeUtc(bindingsFile, DateTime.UtcNow.AddSeconds(5));
        var browser = await With($"https://spare.example.test:{publicPort}/", "text/html,application/xhtml+xml");
        Assert.Equal(HttpStatusCode.NotFound, browser.StatusCode);
        Assert.Equal("text/html", browser.Content.Headers.ContentType!.MediaType);
        var script = await With($"{sales}/");
        Assert.Equal(HttpStatusCode.NotFound, script.StatusCode);
        Assert.Equal("not_found", (string?)JsonNode.Parse(await script.Content.ReadAsStringAsync())!["code"]);
    }

    [Fact]
    public async Task Instances_have_names_of_their_own_two_of_one_app_in_prod_at_their_own_names_and_a_preview_in_test_at_its_own_path_opened_by_the_people_of_the_instance_it_previews()
    {
        publicPort = FreePort();
        string ada, bob, clientId;
        {
            var database = TestGateway.StateOf(dataDirectory);
            var people = new IdentityUserStore(database);
            ada = people.CreateUser("Ada Lovelace", "ada@example.invalid").Id;
            bob = people.CreateUser("Bob Babbage", "bob@example.invalid").Id;
            var home = new HomeDirectory(database);
            home.AssignApp(AssignmentSubject.User(ada), "billing-eu", ServerRole.Viewer);
            home.AssignApp(AssignmentSubject.User(ada), "billing-us", ServerRole.Viewer);
            home.AssignApp(AssignmentSubject.User(bob), "billing-us", ServerRole.Viewer);
            var instances = new AppInstanceStore(new DefinitionStore(database));
            var billing = "schemaVersion: 1\nname: billing\nversion: 1.0.0\nentry: index.html\nroles: [viewer]\n";
            instances.PublishApp(new AppPackage(billing, new Dictionary<string, byte[]> { ["index.html"] = Encoding.UTF8.GetBytes("<html><head></head><body>billing</body></html>") }), "ada");
            instances.PublishApp(new AppPackage(billing.Replace("1.0.0", "1.1.0", StringComparison.Ordinal), new Dictionary<string, byte[]> { ["index.html"] = Encoding.UTF8.GetBytes("<html><head></head><body>billing fixed</body></html>") }), "ada", "test");
            instances.Save(new AppInstance("billing-eu", "billing"), "ada", create: true);
            instances.Save(new AppInstance("billing-us", "billing"), "ada", create: true);
            instances.Save(new AppInstance("billing-orders-fix", "billing", Channel: "test", Previews: "billing-eu"), "ada", create: true);
            // a second instance with a taken name fails naming both
            var taken = Assert.Throws<AppInstanceException>(() => instances.Save(new AppInstance("billing-eu", "billing", Channel: "test"), "ada", create: true));
            Assert.Equal("The name 'billing-eu' is taken: the instance billing-eu runs the app billing in prod. Choose another name for this instance of billing in test.", taken.Message);
            clientId = new OidcClients(database).Register("Apps", [$"https://localhost:{publicPort}/-/apps/-/callback"], confidential: false).Item1.ClientId;
        }
        Directory.CreateDirectory(Path.Combine(ConfigDirectory, "gateway"));
        File.WriteAllText(Path.Combine(ConfigDirectory, DbDataGateway.Server.Tls.HostNames.FileName),
            "schema: host-names/1\nnames:\n  - name: billing.eu.example.test\n  - name: billing.us.example.test\n");
        File.WriteAllText(Path.Combine(ConfigDirectory, HostBindings.FileName),
            HostBindings.ToFile(new HostBindingList([new HostBinding("billing.eu.example.test", "billing-eu"), new HostBinding("billing.us.example.test", "billing-us")])));
        await StartAsync(["identity", "apps"], (clientId, "/-/apps/-/callback"), null, $"--Gateway:Apps:Home:ClientId={clientId}");
        var state = Get<StateDatabase>();
        using var http = Named();

        // a person signs in where the page is asked for, and the page names the instance it serves
        async Task<HttpResponseMessage> Open(string url, string person)
        {
            var start = await http.GetAsync(url);
            Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
            var authorize = new HttpRequestMessage(HttpMethod.Get, start.Headers.Location);
            authorize.Headers.Add("Cookie", $"{GatewayIdentityModule.Auth.SessionCookie}={new IdentitySessionStore(state).Create(person).Id}");
            var callback = await http.GetAsync((await http.SendAsync(authorize)).Headers.Location);
            var cookie = callback.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(AppsEndpoints.SessionCookie + "=", StringComparison.Ordinal)).Split(';')[0];
            var page = new HttpRequestMessage(HttpMethod.Get, url);
            page.Headers.Add("Cookie", cookie);
            return await http.SendAsync(page);
        }
        var local = $"https://localhost:{publicPort}";
        foreach (var (url, instance) in new[]
        {
            ($"https://billing.eu.example.test:{publicPort}/", "billing-eu"), ($"https://billing.us.example.test:{publicPort}/", "billing-us"),
            ($"{local}/-/apps/billing-eu/", "billing-eu"), ($"{local}/-/apps/billing-us/", "billing-us"), ($"{local}/-/apps/billing-orders-fix/", "billing-orders-fix"),
        })
        {
            var page = await Open(url, ada);
            Assert.True(page.StatusCode == HttpStatusCode.OK, $"{url}: {page.StatusCode}");
            Assert.Contains($"data-instance=\"{instance}\"", await page.Content.ReadAsStringAsync());
        }
        // the preview runs its own version in test, says what it previews, and is opened by the people of billing-eu only
        var preview = await (await Open($"{local}/-/apps/billing-orders-fix/", ada)).Content.ReadAsStringAsync();
        Assert.Contains("Preview of billing-eu (test channel", preview);
        Assert.Equal(HttpStatusCode.Forbidden, (await Open($"{local}/-/apps/billing-orders-fix/", bob)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Open($"{local}/-/apps/billing-us/", bob)).StatusCode);

        // a reference in the old form fails naming it
        var old = await http.GetAsync($"{local}/-/apps/billing-eu~test/");
        Assert.Equal(HttpStatusCode.NotFound, old.StatusCode);
        Assert.Contains("'billing-eu~test' names an app instance in the old '<instance>~<channel>' form", await old.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("identity: { path: /accounts }\n", "path", "Identity")]
    [InlineData("apps: { path: /programs }\nmodules: [flightsql, apps]\n", "path", "Apps")]
    [InlineData("store: { path: /warehouse }\nmodules: [flightsql, store]\n", "path", "Store")]
    [InlineData("views: { path: /reports }\n", "path", "Views")]
    [InlineData("rest: { path: /odata }\n", "path", "Rest")]
    [InlineData("mcp: { path: /agents }\n", "path", "Mcp")]
    public void A_path_setting_of_a_module_is_refused_naming_it(string yaml, string key, string section)
    {
        Assert.Contains(Load("flightsql: { listen: https://127.0.0.1:9000 }\n" + yaml), d => d.Severity == DbDataKit.Config.Yaml.ConfigSeverity.Error && d.Message.Contains($"Unknown key `{key}` in `{section}`", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("data")]
    [InlineData("/data/")]
    [InlineData("/")]
    [InlineData("/-")]
    [InlineData("/data/-")]
    [InlineData("/a b")]
    public void A_base_path_that_is_not_one_is_an_error_on_the_setting(string path)
    {
        Assert.Contains(Load($"flightsql: {{ listen: https://127.0.0.1:9000 }}\npublic: {{ basePath: '{path}' }}\n"), d => d.KeyPath == "Public.BasePath");
    }

    [Fact]
    public void A_base_path_of_two_segments_is_accepted()
    {
        Assert.DoesNotContain(Load("flightsql: { listen: https://127.0.0.1:9000 }\npublic: { basePath: /data/gateway }\n"), d => d.KeyPath == "Public.BasePath");
    }

    [Fact]
    public async Task A_module_with_a_port_of_its_own_answers_there_and_not_under_its_prefix()
    {
        publicPort = FreePort();
        var storePort = 0;
        await StartAsync(["store", "feeds"], null, () =>
        {
            storePort = FreePort();
            return [$"--Gateway:Store:Listen=https://127.0.0.1:{storePort}"];
        });
        var token = Person();
        using var pub = Trusting($"https://localhost:{publicPort}");
        using var own = Trusting($"https://localhost:{storePort}");

        Assert.Equal(HttpStatusCode.OK, (await CallAsync(own, HttpMethod.Get, "/api/v1/models", token)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await CallAsync(pub, HttpMethod.Get, "/-/store/api/v1/models", token)).StatusCode);
        // the feeds module has no port set and stays on the public listener
        Assert.True(await FeedsAnsweredAsync(pub, token));
    }

    [Fact]
    public async Task A_module_that_is_off_answers_404_under_its_prefix()
    {
        publicPort = FreePort();
        await StartAsync(["feeds"]);
        var token = Person();
        using var http = Trusting($"https://localhost:{publicPort}");

        foreach (var path in new[] { "/-/store/api/v1/models", "/-/views/api/v1/my/views", "/-/mcp", "/-/apps/acme/" })
        {
            var response = await CallAsync(http, HttpMethod.Get, path, token);
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, $"{path}: {(int)response.StatusCode}");
        }
        // the identity home is on in every Gateway that serves https, whatever modules are listed
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(http, HttpMethod.Get, "/-/identity/.well-known/openid-configuration", token)).StatusCode);
        Assert.True(await FeedsAnsweredAsync(http, token));
    }

    private static IReadOnlyList<DbDataKit.Config.Yaml.ConfigDiagnostic> Load(string yaml)
    {
        using var file = TempConfig.Create(("server.yaml", yaml));
        return ConfigTestSupport.LoadDirectory(file.Directory).Diagnostics;
    }

    [Fact]
    public void Port_clashes_are_named_on_the_later_setting_and_a_module_without_a_port_never_clashes()
    {
        // the public listener against the Flight port, and a module's own port against the public listener's
        Assert.Contains(Load("flightsql: { listen: https://127.0.0.1:9000 }\npublic: { listen: https://127.0.0.1:9000 }\nmodules: [flightsql, store]\n"), d => d.KeyPath == "Public.Listen");
        Assert.Contains(Load("public: { listen: https://127.0.0.1:9000 }\nstore: { listen: https://127.0.0.1:9000 }\nfeeds: { }\nmodules: [flightsql, store, feeds]\n"), d => d.KeyPath == "Store.Listen" || d.KeyPath == "Public.Listen");
        // with every module on a port of its own the public listener is not used, so its port clashes with nothing
        Assert.DoesNotContain(Load("flightsql: { listen: https://127.0.0.1:9000 }\npublic: { listen: https://127.0.0.1:9002 }\nstore: { listen: https://127.0.0.1:9001 }\nmodules: [flightsql, store]\n"), d => d.KeyPath == "Public.Listen");
        Assert.DoesNotContain(Load("modules: [flightsql, store, feeds]\n"), d => d.KeyPath?.EndsWith(".Port", StringComparison.Ordinal) == true);
    }
}
