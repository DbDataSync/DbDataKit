using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using DbDataKit.Server;
using DbDataKit.Identity;
using DbDataKit.State;
using DbDataKit.Web.Auth;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// Who a person is at a managed server (the token's subject, what its audit records): a person who signs in through the identity home is the home's user id and holds the home's roles, and no account
/// of the console; a break-glass administrator is the console's own account, apart from the home's people even with the same address. A local passkey user and a Windows account with the same address
/// are one account. The Windows sign-in is a fake: the identity the Windows handler would produce, given to the code that maps it to a user (there is no domain on the machine these run on).
/// </summary>
public sealed class ConsoleOneAccountTests : IAsyncLifetime
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ddk-one-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<IAsyncDisposable> started = [];
    private HttpClient home = null!, console = null!;
    private WebApplication app = null!;
    private PairableServer server = null!;
    private IUserAccounts homeUsers = null!;
    private HomeDirectory directory = null!;
    private IUserAccounts users = null!;
    private ISessionStore sessions = null!;
    private string homeUrl = null!;

    private const string ServerId = "server-a";

    private static int FreePort() => TestPorts.Free();

    private sealed class Mask : ISigningKeyProtector
    {
        public byte[] Protect(byte[] k) => k.Select(b => (byte)(b ^ 0x33)).ToArray();
        public byte[] Unprotect(byte[] k) => Protect(k);
    }

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(root);
        var db = TestFolderStates.For(Path.Combine(root, "home")).Open(DbDataKit.Identity.IdentityHomeState.Modules);
        homeUsers = new IdentityUserStore(db);
        directory = new HomeDirectory(db);
        var clients = new OidcClients(db);
        var keys = new SigningKeys(db, new Mask());
        var homeApp = await TestPorts.StartAsync(() =>
        {
            homeUrl = $"http://127.0.0.1:{FreePort()}";
            var provider = new OpenIdProvider(db, homeUsers, directory, clients, keys, homeUrl);
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls(homeUrl);
            var built = builder.Build();
            built.MapOpenIdProvider(provider, keys, new OpenIdHostOptions(c => c.Request.Headers["X-Signed-In-User"].FirstOrDefault()));
            return built;
        });
        started.Add(homeApp);
        home = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });

        server = await PairableServer.StartAsync(instanceId: ServerId);
        var consoleDirectory = Path.Combine(root, "console");
        Directory.CreateDirectory(consoleDirectory);
        // the console's client is registered at the home for the console's address: a start that loses its port to another program removes that client,
        // so the home keeps one, and starts again on a new port with a new one
        var consoleStart = await TestPorts.StartAsync(
            () =>
            {
                var port = FreePort();
                var made = clients.Register("Console", [$"https://localhost:{port}" + ConsoleFederation.CallbackPath], confidential: true);
                var built = TestConsole.Build(new ConsoleSettings(consoleDirectory, new Uri($"https://localhost:{port}")), ConsoleHost.Certificate(consoleDirectory), _ => { }, webRoot: Path.Combine(consoleDirectory, "none"));
                return (App: built, Port: port, made.Client.ClientId, Secret: made.Secret!);
            },
            async attempt =>
            {
                await attempt.App.StartAsync();
                await attempt.App.Services.GetRequiredService<ConsoleHome>().UseAsync(new HomeRecord("home", new Uri(homeUrl), new Uri(homeUrl), null, attempt.ClientId, "console-a"), attempt.Secret);
            },
            async attempt =>
            {
                clients.Remove(attempt.ClientId);
                await attempt.App.DisposeAsync();
            });
        app = consoleStart.App;
        started.Add(app);
        console = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { BaseAddress = new Uri($"https://localhost:{consoleStart.Port}") };
        await app.Services.GetRequiredService<ConsoleInstances>().PairAsync(server.Url, server.NewCodeWith(ServerRole.Admin | ServerRole.Operator | ServerRole.Author | ServerRole.Approver), "Server A", default);
        users = app.Services.GetRequiredService<IUserAccounts>();
        sessions = app.Services.GetRequiredService<ISessionStore>();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var s in Enumerable.Reverse(started)) await s.DisposeAsync();
        await server.DisposeAsync();
        console.Dispose(); home.Dispose();
        TestFolders.Delete(root);
    }

    /// <summary>What the managed server receives for a session: the token's subject and name, which is what its audit records.</summary>
    private async Task<(string Subject, string[] Roles)> AuditOf(string sessionId)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/relay/{ServerId}/api/echo");
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={sessionId}");
        var response = await console.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var echo = JsonNode.Parse(await response.Content.ReadAsStringAsync())!;
        return ((string)echo["subject"]!, [.. echo["roles"]!.AsArray().Select(r => (string)r!)]);
    }

    private async Task<(string? Session, HttpStatusCode Status, string Body)> SignInThroughHome(string homeUser)
    {
        var start = await console.GetAsync(ConsoleFederation.SignInPath);
        var authorize = new HttpRequestMessage(HttpMethod.Get, start.Headers.Location);
        authorize.Headers.Add("X-Signed-In-User", homeUser);
        var back = await home.SendAsync(authorize);
        var callback = await console.GetAsync(back.Headers.Location);
        if (callback.StatusCode != HttpStatusCode.Redirect) return (null, callback.StatusCode, await callback.Content.ReadAsStringAsync());
        var cookie = callback.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(ConsoleHost.Auth.SessionCookie + "=", StringComparison.Ordinal));
        return (cookie[(ConsoleHost.Auth.SessionCookie.Length + 1)..].Split(';')[0], callback.StatusCode, "");
    }

    private UserRecord HomePerson(string name, string email, bool verified)
    {
        var person = homeUsers.CreateUser(name, email, UserRole.Viewer, emailVerified: verified);
        directory.AssignApp(AssignmentSubject.User(person.Id), "console-a", ServerRole.Admin);
        directory.Assign(AssignmentSubject.User(person.Id), ServerId, ServerRole.Admin | ServerRole.Operator);
        return person;
    }

    private static WindowsIdentityResult Windows(string sid, string sam, string? upn, UserRole? role = UserRole.Admin) => new(sid, sam, role, upn);

    [Fact]
    public async Task A_person_of_the_home_is_the_homes_user_id_at_the_server_and_a_break_glass_administrator_stays_apart()
    {
        // the break-glass administrator Ada made a passkey at the console; the domain says her user principal name is ADA@EXAMPLE.COM: the same account, in any case
        var local = users.CreateUser("Ada Lovelace", "Ada@Example.com", UserRole.Admin, emailVerified: true);
        users.AddCredential(local.Id, CredentialMethods.Passkey, "ada-passkey", "public-key", label: "Passkey");
        var passkeySession = sessions.Create(users.FindByCredential(CredentialMethods.Passkey, "ada-passkey")!.Id);
        var viaWindows = WindowsSignIn.Upsert(users, Windows("S-1-5-21-100-1", "CORP\\ada", "ADA@EXAMPLE.COM"), UserRole.Admin);
        Assert.Equal(local.Id, viaWindows.Id);
        Assert.Equal(local.Id, (await AuditOf(passkeySession.Id)).Subject);

        // the identity home knows her as another user with the same address, which it verified: signing in through it is that user, never the console's account
        var person = HomePerson("Ada Lovelace", "ada@EXAMPLE.com", verified: true);
        var (homeSession, status, _) = await SignInThroughHome(person.Id);
        Assert.Equal(HttpStatusCode.Redirect, status);
        var byHome = await AuditOf(homeSession!);
        Assert.Equal(person.Id, byHome.Subject);
        Assert.Equal(["admin", "approver", "author", "operator", "viewer"], byHome.Roles.Order());   // the home's admin, which holds every other role

        // the console's accounts are still the one break-glass administrator, and her passkey is still hers
        Assert.Equal(local.Id, Assert.Single(users.List()).Id);
        Assert.Equal(local.Id, (await AuditOf(passkeySession.Id)).Subject);
        Assert.Equal(person.Id, (await AuditOf((await SignInThroughHome(person.Id)).Session!)).Subject);
        Assert.Single(users.List());
    }

    [Fact]
    public void A_windows_account_with_no_upn_is_refused_with_a_message_and_a_sam_name_is_never_a_key()
    {
        var refused = Assert.Throws<AccountConflictException>(() => WindowsSignIn.Upsert(users, Windows("S-1-5-21-100-3", "CORP\\ada", upn: null), UserRole.Admin));
        Assert.Contains("no user principal name", refused.Message);
        Assert.Throws<AccountConflictException>(() => WindowsSignIn.Upsert(users, Windows("S-1-5-21-100-3", "CORP\\ada", upn: "CORP\\ada"), UserRole.Admin));
        Assert.Empty(users.List());

        // the same person by UPN is an account, and the SAM name alone afterwards (the claim missing once) is still that account, by its SID
        var ada = WindowsSignIn.Upsert(users, Windows("S-1-5-21-100-4", "CORP\\ada", "ada@corp.example"), UserRole.Admin);
        Assert.Equal(ada.Id, WindowsSignIn.Upsert(users, Windows("S-1-5-21-100-4", "CORP\\ada", upn: null), UserRole.Admin).Id);
        Assert.Single(users.List());
    }
}
