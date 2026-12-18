using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using DbDataKit.Server;
using DbDataKit.Identity;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using DbDataKit.Web.Auth;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// One person signs in to two consoles through the identity home and is the same user in both, in what each console tells its server; a console keeps no accounts for the home's people; and the
/// second console's ceiling for its server still applies whatever the home says. Each console's home is set as a Gateway's join sets it (<see cref="ConsoleHome.UseAsync"/>).
/// </summary>
public sealed class ConsoleFederationTests : IAsyncLifetime
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ddk-fed-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<IAsyncDisposable> started = [];
    private HttpClient home = null!, consoleA = null!, consoleB = null!;
    private WebApplication appA = null!;
    private PairableServer serverA = null!, serverB = null!;
    private UserRecord ada = null!, bob = null!;
    private string homeUrl = null!;
    private OidcClients clients = null!;
    private WebApplication homeApp = null!, appB = null!;
    private HomeDirectory directory = null!;
    private IdentityUserStore users = null!;
    private readonly List<string> endedAtHome = [];
    private readonly Clock clockA = new(), clockB = new();

    /// <summary>The console's clock for the home's word: a test moves it, so the refresh interval and the grace pass without waiting.</summary>
    private sealed class Clock : TimeProvider
    {
        public TimeSpan Offset { get; set; }
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + Offset;
    }

    private const string ServerAId = "server-a", ServerBId = "server-b";

    private static int FreePort() => TestPorts.Free();

    private sealed class Mask : ISigningKeyProtector
    {
        public byte[] Protect(byte[] k) => k.Select(b => (byte)(b ^ 0x33)).ToArray();
        public byte[] Unprotect(byte[] k) => Protect(k);
    }

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(root);
        // the identity home
        var db = TestFolderStates.For(Path.Combine(root, "home")).Open(DbDataKit.Identity.IdentityHomeState.Modules);
        users = new IdentityUserStore(db);
        directory = new HomeDirectory(db);
        clients = new OidcClients(db);
        var keys = new SigningKeys(db, new Mask());
        homeApp = await TestPorts.StartAsync(() =>
        {
            homeUrl = $"http://127.0.0.1:{FreePort()}";
            var provider = new OpenIdProvider(db, users, directory, clients, keys, homeUrl);
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls(homeUrl);
            var app = builder.Build();
            // the home's own session is the header here; ending it is noting that the home was asked to
            app.MapOpenIdProvider(provider, keys, new OpenIdHostOptions(c => c.Request.Headers["X-Signed-In-User"].FirstOrDefault(), EndSession: c =>
            {
                lock (endedAtHome) endedAtHome.Add(c.Request.Headers["X-Signed-In-User"].FirstOrDefault() ?? "");
                return Task.CompletedTask;
            }));
            return app;
        });
        started.Add(homeApp);
        home = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });

        // two consoles, each with a server of its own and a client registered at the home
        serverA = await PairableServer.StartAsync(instanceId: ServerAId);
        serverB = await PairableServer.StartAsync(instanceId: ServerBId);
        (appA, var portA) = await StartConsole("a", "Console A", "console-a", clockA);
        (appB, var portB) = await StartConsole("b", "Console B", "console-b", clockB);
        consoleA = ConsoleClient(portA);
        consoleB = ConsoleClient(portB);
        await appA.Services.GetRequiredService<ConsoleInstances>().PairAsync(serverA.Url, serverA.NewCodeWith(ServerRole.Admin | ServerRole.Operator | ServerRole.Author | ServerRole.Approver), "Server A", default);
        // the second console may grant reading only on its server, whatever the home says
        await appB.Services.GetRequiredService<ConsoleInstances>().PairAsync(serverB.Url, serverB.NewCodeWith(ServerRole.Viewer), "Server B", default);

        ada = users.CreateUser("Ada Lovelace", "ada@example.invalid");
        bob = users.CreateUser("Bob", null);
        var adaSubject = AssignmentSubject.User(ada.Id);
        directory.AssignApp(adaSubject, "console-a", ServerRole.Admin);
        directory.AssignApp(adaSubject, "console-b", ServerRole.Viewer);
        directory.Assign(adaSubject, ServerAId, ServerRole.Admin | ServerRole.Operator);
        directory.Assign(adaSubject, ServerBId, ServerRole.Admin);       // the home says admin; console B's ceiling says viewer
        // Bob has an account at the home and no role on either console
    }

    /// <summary>
    /// A console on a port of its own whose client is registered at the home for that port's address. A start that loses the port to another program
    /// removes the client it registered, so the home keeps one client for the console, and starts again on a new port with a new one.
    /// </summary>
    private async Task<(WebApplication App, int Port)> StartConsole(string name, string clientName, string appId, TimeProvider clock)
    {
        var directory = Path.Combine(root, name);
        Directory.CreateDirectory(directory);
        var console = await TestPorts.StartAsync(
            () =>
            {
                var port = FreePort();
                var origin = $"https://localhost:{port}";
                var (client, secret) = clients.Register(clientName, [origin + ConsoleFederation.CallbackPath], confidential: true, postLogoutRedirectUris: [origin + "/"]);
                var app = TestConsole.Build(new ConsoleSettings(directory, new Uri(origin)), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"), configure: services => services.AddSingleton(clock));
                return (App: app, Port: port, client.ClientId, Secret: secret!);
            },
            async attempt =>
            {
                await attempt.App.StartAsync();
                // what a Gateway's join sets up: the home, the console's client there and its secret
                await attempt.App.Services.GetRequiredService<ConsoleHome>().UseAsync(new HomeRecord("home", new Uri(homeUrl), new Uri(homeUrl), null, attempt.ClientId, appId), attempt.Secret);
            },
            async attempt =>
            {
                clients.Remove(attempt.ClientId);
                await attempt.App.DisposeAsync();
            });
        started.Add(console.App);
        return (console.App, console.Port);
    }

    private static HttpClient ConsoleClient(int port) =>
        new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { BaseAddress = new Uri($"https://localhost:{port}") };

    public async ValueTask DisposeAsync()
    {
        foreach (var s in Enumerable.Reverse(started)) await s.DisposeAsync();
        await serverA.DisposeAsync();
        await serverB.DisposeAsync();
        consoleA.Dispose(); consoleB.Dispose(); home.Dispose();
        TestFolders.Delete(root);
    }

    /// <summary>The browser's journey: console to home to console, the person being signed in at the home. Returns the console's session cookie, or the refusal.</summary>
    private async Task<(string? Session, HttpStatusCode Status)> SignIn(HttpClient console, string homeUser)
    {
        var start = await console.GetAsync(ConsoleFederation.SignInPath + "?returnUrl=/users");
        Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
        var authorize = new HttpRequestMessage(HttpMethod.Get, start.Headers.Location);
        authorize.Headers.Add("X-Signed-In-User", homeUser);
        var back = await home.SendAsync(authorize);
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        var callback = await console.GetAsync(back.Headers.Location);
        if (callback.StatusCode != HttpStatusCode.Redirect) return (null, callback.StatusCode);
        Assert.Equal("/users", callback.Headers.Location!.ToString());
        var cookie = callback.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(ConsoleHost.Auth.SessionCookie + "=", StringComparison.Ordinal));
        return (cookie[(ConsoleHost.Auth.SessionCookie.Length + 1)..].Split(';')[0], callback.StatusCode);
    }

    private static async Task<HttpStatusCode> EchoStatus(HttpClient console, string session, string serverId)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/relay/{serverId}/api/echo");
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        return (await console.SendAsync(request)).StatusCode;
    }

    private static async Task<HttpResponseMessage> SignOut(HttpClient console, string session)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/sign-out");
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        return await console.SendAsync(request);
    }

    private static readonly TimeSpan PastTheInterval = FederationPolicy.DefaultRefreshInterval + TimeSpan.FromSeconds(5);
    private static readonly TimeSpan PastTheGrace = FederationPolicy.DefaultRefreshInterval + FederationPolicy.DefaultGrace + TimeSpan.FromSeconds(5);

    private static async Task<JsonNode> Echo(HttpClient console, string session, string serverId)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/relay/{serverId}/api/echo");
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        var response = await console.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
    }

    private static string[] Roles(JsonNode echo) => [.. echo["roles"]!.AsArray().Select(r => (string)r!)];

    [Fact]
    public async Task One_person_signs_in_to_two_consoles_and_is_the_same_user_in_both_servers_audit()
    {
        var (sessionA, _) = await SignIn(consoleA, ada.Id);
        var (sessionB, _) = await SignIn(consoleB, ada.Id);
        Assert.NotNull(sessionA);
        Assert.NotNull(sessionB);

        var seenByA = await Echo(consoleA, sessionA!, ServerAId);
        var seenByB = await Echo(consoleB, sessionB!, ServerBId);
        Assert.Equal(ada.Id, (string)seenByA["subject"]!);          // the home's id, in both
        Assert.Equal(ada.Id, (string)seenByB["subject"]!);
        Assert.Equal("Ada Lovelace", (string)seenByA["name"]!);

        // each console holds her under the home's id, with no credential of its own
        var mirrored = appA.Services.GetRequiredService<IUserAccounts>().Get(ada.Id);
        Assert.Equal("Ada Lovelace", mirrored!.DisplayName);
        Assert.Empty(appA.Services.GetRequiredService<IUserAccounts>().CredentialsOf(ada.Id));
    }

    [Fact]
    public async Task The_roles_are_the_homes_per_server_and_the_second_consoles_ceiling_still_applies()
    {
        var (sessionA, _) = await SignIn(consoleA, ada.Id);
        var (sessionB, _) = await SignIn(consoleB, ada.Id);

        var onA = Roles(await Echo(consoleA, sessionA!, ServerAId));
        Assert.Contains("admin", onA);
        Assert.Contains("operator", onA);
        Assert.Equal(["admin", "approver", "author", "operator", "viewer"], onA.Order());   // the home gave admin, which holds every other role

        // the home says admin on server B; the second console may grant only viewer there
        Assert.Equal(["viewer"], Roles(await Echo(consoleB, sessionB!, ServerBId)));
    }

    [Fact]
    public async Task A_workspace_servers_relay_checks_the_roles_the_home_gives_there_and_in_a_project_not_the_consoles_own()
    {
        var reached = new System.Collections.Concurrent.ConcurrentQueue<string>();
        await using var workspace = await PairableServer.StartAsync(instanceId: "workspace-a", product: ServerProducts.Workspace, map: (app, _, _) =>
        {
            IResult Needs(HttpContext c, string project, ServerRole role)
            {
                reached.Enqueue($"{c.Request.Method} {c.Request.Path}");
                return ManagementAuthorization.Authorize(c.ManagementToken(), role, project).Allowed ? Results.Ok() : Results.Json(new { error = "the server refused" }, statusCode: 403);
            }
            app.MapPost("/api/v1/projects", (HttpContext c) => Needs(c, "", ServerRole.Admin));
            app.MapPost("/api/v1/projects/{project}/workspaces", (string project, HttpContext c) => Needs(c, project, ServerRole.Author));
            app.MapPost("/api/v1/projects/{project}/workspaces/{id}/merge", (string project, HttpContext c) => Needs(c, project, ServerRole.Approver));
        });
        await appA.Services.GetRequiredService<ConsoleInstances>().PairAsync(workspace.Url, workspace.NewCodeWith(ServerRole.Admin | ServerRole.Author | ServerRole.Approver), "Workspaces", default);
        var adaSubject = AssignmentSubject.User(ada.Id);
        directory.Assign(adaSubject, "workspace-a", ServerRole.Author);                              // an author on the server ...
        directory.Assign(adaSubject, "workspace-a", ServerRole.Approver, project: "orders");         // ... and an approver in one project
        var (session, _) = await SignIn(consoleA, ada.Id);       // her role in this console is administrator; the home's word is what the relay uses

        async Task<HttpStatusCode> Call(HttpMethod method, string path)
        {
            var request = new HttpRequestMessage(method, $"/relay/workspace-a/{path}") { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") };
            request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
            return (await consoleA.SendAsync(request)).StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await Call(HttpMethod.Post, "api/v1/projects/orders/workspaces"));
        Assert.Equal(HttpStatusCode.OK, await Call(HttpMethod.Post, "api/v1/projects/other/workspaces"));
        Assert.Equal(HttpStatusCode.OK, await Call(HttpMethod.Post, "api/v1/projects/orders/workspaces/ada-x/merge"));          // approver in that project
        var before = reached.Count;
        Assert.Equal(HttpStatusCode.Forbidden, await Call(HttpMethod.Post, "api/v1/projects/other/workspaces/ada-x/merge"));    // not in this one
        Assert.Equal(HttpStatusCode.Forbidden, await Call(HttpMethod.Post, "api/v1/projects"));                                  // the home gave no administrator role there
        Assert.Equal(before, reached.Count);                                                                                      // the server was not asked
    }

    [Fact]
    public async Task Roles_from_a_homes_group_and_a_mapped_windows_group_reach_the_console_a_server_and_an_app_with_no_assignment_of_the_person()
    {
        var carol = users.CreateUser("Carol", "carol@example.invalid");
        var operators = directory.CreateGroup("Operators");
        directory.AddMember(operators.Id, carol.Id);
        directory.AssignApp(AssignmentSubject.Group(operators.Id), "console-a", ServerRole.Viewer);
        directory.Assign(AssignmentSubject.Group(operators.Id), ServerAId, ServerRole.Operator);
        directory.MapExternalGroupToApp(ExternalSources.Windows, @"DBKIT\Sales", "sales-app", ServerRole.Author);
        directory.MapExternalGroup(ExternalSources.Windows, @"DBKIT\Sales", ServerAId, ServerRole.Author);
        directory.SetExternalGroups(carol.Id, ExternalSources.Windows, [@"DBKIT\Sales"]);     // what her Windows sign-in at the home recorded

        var (session, status) = await SignIn(consoleA, carol.Id);
        Assert.Equal(HttpStatusCode.Redirect, status);
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/auth/status");
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        var console = JsonNode.Parse(await (await consoleA.SendAsync(request)).Content.ReadAsStringAsync())!;
        Assert.Equal("viewer", (string?)console["role"]);                                                   // the group's role on the console
        Assert.Equal(["author", "operator", "viewer"], Roles(await Echo(consoleA, session!, ServerAId)).Order());   // the group's and the Windows group's, on the server
        var federated = appA.Services.GetRequiredService<FederatedUsers>();
        Assert.Equal(ServerRoles.Close(ServerRole.Author), federated.RolesIn(carol.Id, "sales-app"));      // the Windows group's, in the app
        Assert.Equal(ServerRole.None, federated.RolesIn(carol.Id, "other-app"));

        // out of the group, she holds only what the Windows group gives, and nothing on the console
        directory.RemoveMember(operators.Id, carol.Id);
        clockA.Offset = PastTheInterval;
        Assert.Equal(HttpStatusCode.Unauthorized, await EchoStatus(consoleA, session!, ServerAId));
    }

    [Fact]
    public async Task Someone_the_home_gives_no_role_on_the_console_does_not_get_in()
    {
        var (session, status) = await SignIn(consoleA, bob.Id);
        Assert.Null(session);
        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Null(appA.Services.GetRequiredService<IUserAccounts>().Get(bob.Id));
    }

    [Fact]
    public async Task People_who_sign_in_through_the_home_are_no_accounts_of_the_console_and_the_sign_in_screen_offers_the_home()
    {
        var (session, _) = await SignIn(consoleA, ada.Id);
        Assert.NotNull(session);
        // the console's own accounts are its break-glass administrators: the home's people are not among them
        Assert.False(appA.Services.GetRequiredService<IUserAccounts>().Any());
        Assert.Empty(appA.Services.GetRequiredService<IUserAccounts>().List());

        // the sign-in screen is told the home is a way in, beside the passkeys of the break-glass administrators
        var status = JsonNode.Parse(await consoleA.GetStringAsync("/api/auth/status"))!;
        Assert.Contains("identity-home", status["methods"]!.AsArray().Select(m => (string?)m));
    }

    [Fact]
    public async Task A_console_with_no_home_offers_only_its_own_sign_in()
    {
        var directory = Path.Combine(root, "c");
        Directory.CreateDirectory(directory);
        var alone = await TestPorts.StartAsync<(WebApplication App, int Port)>(
            () =>
            {
                var port = FreePort();
                return (TestConsole.Build(new ConsoleSettings(directory, new Uri($"https://localhost:{port}")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none")), port);
            },
            attempt => attempt.App.StartAsync(),
            attempt => attempt.App.DisposeAsync());
        started.Add(alone.App);
        using var client = ConsoleClient(alone.Port);
        var status = JsonNode.Parse(await client.GetStringAsync("/api/auth/status"))!;
        Assert.DoesNotContain("identity-home", status["methods"]!.AsArray().Select(m => (string?)m));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(ConsoleFederation.SignInPath)).StatusCode);
        // people sign in with Windows at the identity home only: the console never offers it
        Assert.DoesNotContain("windows", status["methods"]!.AsArray().Select(m => (string?)m));
        // its first break-glass administrator is invited by the first-run invitation
        Assert.True(File.Exists(Path.Combine(directory, "FIRST-RUN.txt")));
    }

    [Fact]
    public async Task A_callback_that_was_not_started_here_signs_nobody_in_and_a_sign_in_state_works_once()
    {
        var forged = await consoleA.GetAsync(ConsoleFederation.CallbackPath + "?state=made-up&code=x");
        Assert.Equal(HttpStatusCode.BadRequest, forged.StatusCode);

        var start = await consoleA.GetAsync(ConsoleFederation.SignInPath);
        var authorize = new HttpRequestMessage(HttpMethod.Get, start.Headers.Location);
        authorize.Headers.Add("X-Signed-In-User", ada.Id);
        var back = (await home.SendAsync(authorize)).Headers.Location!;
        Assert.Equal(HttpStatusCode.Redirect, (await consoleA.GetAsync(back)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await consoleA.GetAsync(back)).StatusCode);       // replaying the redirect
    }

    [Theory]
    [InlineData("https://evil.example/")]
    [InlineData("//evil.example/")]
    [InlineData("/\\evil.example")]
    public async Task Sign_in_returns_only_to_a_path_of_this_console(string returnUrl)
    {
        var start = await consoleA.GetAsync(ConsoleFederation.SignInPath + "?returnUrl=" + Uri.EscapeDataString(returnUrl));
        var authorize = new HttpRequestMessage(HttpMethod.Get, start.Headers.Location);
        authorize.Headers.Add("X-Signed-In-User", ada.Id);
        var back = (await home.SendAsync(authorize)).Headers.Location!;
        Assert.Equal("/", (await consoleA.GetAsync(back)).Headers.Location!.ToString());
    }

    [Fact]
    public async Task Signing_out_of_the_console_ends_the_homes_session()
    {
        var (sessionA, _) = await SignIn(consoleA, ada.Id);
        var (sessionB, _) = await SignIn(consoleB, ada.Id);
        Assert.Equal(HttpStatusCode.OK, await EchoStatus(consoleA, sessionA!, ServerAId));

        var signOut = await SignOut(consoleA, sessionA!);
        Assert.Equal(HttpStatusCode.OK, signOut.StatusCode);
        var redirectTo = new Uri((string)JsonNode.Parse(await signOut.Content.ReadAsStringAsync())!["redirectTo"]!);

        // the console's own session is over at once
        Assert.Equal(HttpStatusCode.Unauthorized, await EchoStatus(consoleA, sessionA!, ServerAId));
        Assert.Null(appA.Services.GetRequiredService<ISessionStore>().Resolve(sessionA!, appA.Services.GetRequiredService<IUserAccounts>()));

        // and the browser is sent to the home's end-session endpoint, with the id token that says whose session and which client
        Assert.Equal(homeUrl, redirectTo.GetLeftPart(UriPartial.Authority));
        Assert.Equal("/identity/end-session", redirectTo.AbsolutePath);
        var query = System.Web.HttpUtility.ParseQueryString(redirectTo.Query);
        Assert.False(string.IsNullOrEmpty(query["id_token_hint"]));
        Assert.StartsWith("https://localhost:", query["post_logout_redirect_uri"]);

        var visit = new HttpRequestMessage(HttpMethod.Get, redirectTo);
        visit.Headers.Add("X-Signed-In-User", ada.Id);
        var atHome = await home.SendAsync(visit);
        Assert.Equal(new[] { ada.Id }, endedAtHome);                                         // the home's session was ended
        Assert.Equal(HttpStatusCode.Redirect, atHome.StatusCode);
        Assert.Equal(query["post_logout_redirect_uri"], atHome.Headers.Location!.ToString());  // and the person is brought back to the console

        // what the home ended was the person's sign-in, so the other console's session of hers ends at its next refresh, and her refresh there is refused
        Assert.Equal(HttpStatusCode.OK, await EchoStatus(consoleB, sessionB!, ServerBId));
        clockB.Offset = PastTheInterval;
        Assert.Equal(HttpStatusCode.Unauthorized, await EchoStatus(consoleB, sessionB!, ServerBId));
    }

    [Fact]
    public async Task A_role_removed_at_the_home_applies_within_the_refresh_interval_without_a_new_sign_in()
    {
        var (sessionA, _) = await SignIn(consoleA, ada.Id);
        Assert.Contains("operator", Roles(await Echo(consoleA, sessionA!, ServerAId)));

        directory.Assign(AssignmentSubject.User(ada.Id), ServerAId, ServerRole.Viewer);          // the operator and admin roles are taken away at the home
        // inside the interval the console still goes by what the home said at the last answer
        Assert.Contains("operator", Roles(await Echo(consoleA, sessionA!, ServerAId)));

        clockA.Offset = PastTheInterval;
        Assert.Equal(["viewer"], Roles(await Echo(consoleA, sessionA!, ServerAId)));              // the same session, no new sign-in
        Assert.Equal(HttpStatusCode.OK, await EchoStatus(consoleA, sessionA!, ServerAId));
    }

    [Fact]
    public async Task A_refresh_lowers_the_homes_roles_by_the_consoles_ceiling_as_a_sign_in_does()
    {
        var (sessionB, _) = await SignIn(consoleB, ada.Id);
        Assert.Equal(["viewer"], Roles(await Echo(consoleB, sessionB!, ServerBId)));

        directory.Assign(AssignmentSubject.User(ada.Id), ServerBId, ServerRole.Admin | ServerRole.Operator | ServerRole.Author | ServerRole.Approver);
        clockB.Offset = PastTheInterval;
        Assert.Equal(["viewer"], Roles(await Echo(consoleB, sessionB!, ServerBId)));              // refreshed, and still the ceiling's
        var held = appB.Services.GetRequiredService<FederatedUsers>().RolesOn(ada.Id, ServerBId)!.Roles;     // the copy is the home's word; the ceiling is applied when the token is made
        Assert.True(ServerRoles.Allows(held, ServerRole.Approver));
    }

    [Fact]
    public async Task Requests_that_arrive_together_when_a_refresh_is_due_share_one_refresh_and_none_ends_the_session()
    {
        var (sessionA, _) = await SignIn(consoleA, ada.Id);
        clockA.Offset = PastTheInterval;
        // a refresh token works once: two requests each using it would end the person's sign-in at the home
        var statuses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => EchoStatus(consoleA, sessionA!, ServerAId)));
        Assert.All(statuses, status => Assert.Equal(HttpStatusCode.OK, status));
        clockA.Offset = PastTheInterval + PastTheInterval;
        Assert.Equal(HttpStatusCode.OK, await EchoStatus(consoleA, sessionA!, ServerAId));       // and the next token in the chain is the one that was kept
    }

    [Fact]
    public async Task A_person_the_home_no_longer_gives_a_role_on_the_console_is_signed_out_at_the_next_refresh()
    {
        var (sessionA, _) = await SignIn(consoleA, ada.Id);
        directory.AssignApp(AssignmentSubject.User(ada.Id), "console-a", ServerRole.None);
        Assert.Equal(HttpStatusCode.OK, await EchoStatus(consoleA, sessionA!, ServerAId));       // not before the interval
        clockA.Offset = PastTheInterval;
        Assert.Equal(HttpStatusCode.Unauthorized, await EchoStatus(consoleA, sessionA!, ServerAId));
        Assert.Null(appA.Services.GetRequiredService<FederatedUsers>().RolesOn(ada.Id, ServerAId));   // nothing of the home's word is kept
    }

    [Fact]
    public async Task A_home_that_cannot_be_reached_keeps_the_last_roles_for_the_grace_and_then_none()
    {
        var (sessionA, _) = await SignIn(consoleA, ada.Id);
        await homeApp.StopAsync();

        // past the interval the console asks, cannot, and goes on with the last answer for the grace
        clockA.Offset = PastTheInterval;
        Assert.Contains("operator", Roles(await Echo(consoleA, sessionA!, ServerAId)));

        // past the interval and the grace the token carries no role (a server's own authentication refuses a token that holds none: "the token holds no role here"), and the person's sign-in to the console itself is not ended
        clockA.Offset = PastTheGrace;
        Assert.Empty(Roles(await Echo(consoleA, sessionA!, ServerAId)));
        var status = new HttpRequestMessage(HttpMethod.Get, "/api/auth/status");
        status.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={sessionA}");
        Assert.True((bool)JsonNode.Parse(await (await consoleA.SendAsync(status)).Content.ReadAsStringAsync())!["authenticated"]!);
        Assert.Equal(ServerRole.None, appA.Services.GetRequiredService<FederatedUsers>().RolesOn(ada.Id, ServerAId)!.Roles);
    }

    [Fact]
    public async Task A_local_user_is_kept_and_neither_the_refresh_nor_the_sign_out_involves_the_home()
    {
        var local = appA.Services.GetRequiredService<IUserAccounts>().CreateUser("Local Admin", "local@example.invalid");
        var session = appA.Services.GetRequiredService<ISessionStore>().Create(local.Id).Id;
        clockA.Offset = PastTheGrace;
        await homeApp.StopAsync();
        var users = new HttpRequestMessage(HttpMethod.Get, "/api/users");
        users.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        Assert.Equal(HttpStatusCode.OK, (await consoleA.SendAsync(users)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await SignOut(consoleA, session)).StatusCode);
    }
}
