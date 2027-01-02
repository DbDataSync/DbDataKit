using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Identity;
using DbDataKit.Secrets;
using DbDataKit.Secrets.Store;
using DbDataKit.State;
using DbDataKit.Testing.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// Which of a console's Gateway groups people sign in through: the one <c>identity.home</c> of <c>settings.yaml</c> names, whichever joined first, and another once a person chooses it; with
/// none named, the first that joined, written into the file. Each Gateway here is a server joined to the console that serves a real OpenID provider of its own.
/// </summary>
public sealed class ConsoleIdentityHomeTests : IAsyncLifetime
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "ddk-homes-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly HttpClient browser = new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, ServerCertificateCustomValidationCallback = (_, _, _, _) => true });
    private readonly List<Gateway> gateways = [];
    private WebApplication console = null!;
    private Uri origin = null!;

    private string ConsoleDirectory => Path.Combine(root, "console");
    private string SettingsFile => ConsoleState.SettingsFileIn(ConsoleDirectory);
    private ConsoleHome Home => console.Services.GetRequiredService<ConsoleHome>();

    private sealed class Mask : ISigningKeyProtector
    {
        public byte[] Protect(byte[] k) => k.Select(b => (byte)(b ^ 0x33)).ToArray();
        public byte[] Unprotect(byte[] k) => Protect(k);
    }

    /// <summary>A Gateway: a server joined to the console that says where its identity home is and keeps the home's clients.</summary>
    private sealed class Gateway : IAsyncDisposable
    {
        public required string Group { get; init; }
        public required WebApplication Home { get; init; }
        public required Uri Issuer { get; init; }
        public required OidcClients Clients { get; init; }
        public required IdentityUserStore Users { get; init; }
        public required HomeDirectory Directory { get; init; }
        public PairableServer Server { get; set; } = null!;
        public List<string> Registered { get; } = [];
        public List<string> Removed { get; } = [];
        public bool RefusesClients { get; set; }
        public string? Fingerprint { get; set; }

        public async ValueTask DisposeAsync()
        {
            await Server.DisposeAsync();
            await Home.DisposeAsync();
        }
    }

    private async Task<Gateway> StartGatewayAsync(string group)
    {
        var db = TestFolderStates.For(Path.Combine(root, "home-" + group)).Open(IdentityHomeState.Modules);
        var users = new IdentityUserStore(db);
        var directory = new HomeDirectory(db);
        var clients = new OidcClients(db);
        var keys = new SigningKeys(db, new Mask());
        var url = "";
        var app = await TestPorts.StartAsync(() =>
        {
            url = $"http://127.0.0.1:{TestPorts.Free()}";
            var builder = WebApplication.CreateSlimBuilder();
            builder.WebHost.UseUrls(url);
            var built = builder.Build();
            built.MapOpenIdProvider(new OpenIdProvider(db, users, directory, clients, keys, url), keys,
                new OpenIdHostOptions(c => c.Request.Headers["X-Signed-In-User"].FirstOrDefault(), EndSession: _ => Task.CompletedTask));
            return built;
        });
        var gateway = new Gateway { Group = group, Home = app, Issuer = new Uri(url), Clients = clients, Users = users, Directory = directory };
        gateway.Server = await PairableServer.StartAsync(product: "dbdatakit-gateway", instanceId: "gateway-" + group, map: server =>
        {
            server.MapGet("/api/v1/identity/home", () => Results.Json(new { issuer = gateway.Issuer.AbsoluteUri, port = gateway.Issuer.Port, certificate_fingerprint = gateway.Fingerprint }));
            server.MapPost("/api/v1/identity/clients", async (HttpContext context) =>
            {
                if (gateway.RefusesClients) return Results.Json(new { error = "the home takes no more clients" }, statusCode: 400);
                var body = (await context.Request.ReadFromJsonAsync<JsonObject>())!;
                string[] Uris(string name) => [.. body[name]!.AsArray().Select(u => (string)u!)];
                var (client, secret) = clients.Register((string)body["name"]!, Uris("redirect_uris"), confidential: true, postLogoutRedirectUris: Uris("logout_redirect_uris"));
                gateway.Registered.Add(client.ClientId);
                return Results.Json(new { id = client.ClientId, secret });
            });
            server.MapDelete("/api/v1/identity/clients/{id}", (string id) =>
            {
                clients.Remove(id);
                gateway.Removed.Add(id);
                return Results.NoContent();
            });
        });
        gateways.Add(gateway);
        return gateway;
    }

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(ConsoleDirectory);
        await StartConsoleAsync();
    }

    private async Task StartConsoleAsync() => console = await TestPorts.StartAsync(() =>
    {
        origin = new Uri($"https://localhost:{TestPorts.Free()}");
        return TestConsole.Build(new ConsoleSettings(ConsoleDirectory, origin), ConsoleHost.Certificate(ConsoleDirectory), _ => { }, webRoot: Path.Combine(ConsoleDirectory, "none"));
    });

    public async ValueTask DisposeAsync()
    {
        await console.DisposeAsync();
        foreach (var gateway in gateways) await gateway.DisposeAsync();
        browser.Dispose();
        TestFolders.Delete(root);
    }

    private async Task<Gateway> JoinAsync(string group)
    {
        var gateway = await StartGatewayAsync(group);
        await gateway.Server.JoinAsync(console, ServerRole.Admin, name: "Gateway " + group, kind: "gateway", group: group);
        return gateway;
    }

    private async Task<string> KeptSecretAsync()
    {
        using var held = await console.Services.GetRequiredService<EncryptedFileSecretStore>().TryResolveAsync(SecretRef.Parse("secret:" + ConsoleHome.ClientSecret));
        return held!.RevealString();
    }

    private Task PassAsync() => console.Services.GetRequiredService<ConsoleHomeService>().PassAsync(TestContext.Current.CancellationToken);

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? session, object? body = null)
    {
        var request = new HttpRequestMessage(method, new Uri(origin, path));
        if (session is not null) request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        if (body is not null) request.Content = JsonContent.Create(body);
        return await browser.SendAsync(request);
    }

    /// <summary>Where the sign-in page's button sends a browser now: the authority of the home's authorization request.</summary>
    private async Task<string> SignInGoesToAsync() => (await SendAsync(HttpMethod.Get, ConsoleFederation.SignInPath, null)).Headers.Location!.GetLeftPart(UriPartial.Authority);

    /// <summary>The browser's journey through the home for a person of it who is a viewer of the console: the session cookie.</summary>
    private async Task<string> SignInAsync(Gateway at, string name)
    {
        var person = at.Users.CreateUser(name, null);
        at.Directory.AssignApp(AssignmentSubject.User(person.Id), HomeRecord.DefaultApp, ServerRole.Viewer);
        var start = await SendAsync(HttpMethod.Get, ConsoleFederation.SignInPath, null);
        var authorize = new HttpRequestMessage(HttpMethod.Get, start.Headers.Location);
        authorize.Headers.Add("X-Signed-In-User", person.Id);
        var back = await browser.SendAsync(authorize);
        var callback = await browser.GetAsync(back.Headers.Location);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        var cookie = callback.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith(ConsoleHost.Auth.SessionCookie + "=", StringComparison.Ordinal));
        return cookie[(ConsoleHost.Auth.SessionCookie.Length + 1)..].Split(';')[0];
    }

    [Fact]
    public async Task The_setting_names_the_home_whichever_joined_first_and_another_choice_moves_the_sign_in_there()
    {
        var ct = TestContext.Current.CancellationToken;
        File.AppendAllText(SettingsFile, "# who people sign in through\nidentity:\n  home: dmz\n");
        var main = await JoinAsync("main");
        var dmz = await JoinAsync("dmz");
        await PassAsync();

        Assert.Equal(dmz.Server.Id, Home.Record!.Server);
        Assert.Empty(main.Registered);
        Assert.Equal(dmz.Issuer.GetLeftPart(UriPartial.Authority), await SignInGoesToAsync());
        var dora = await SignInAsync(dmz, "Dora");
        var admin = TestPeople.Session(console.Services, "Break Glass", ConsoleRole.Admin);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, ConsoleFederation.HomePath, dora)).StatusCode);
        var doraId = dmz.Users.List().Single(u => u.DisplayName == "Dora").Id;
        Assert.NotEqual(ServerRole.None, console.Services.GetRequiredService<FederatedUsers>().RolesIn(doraId));

        var chosen = await SendAsync(HttpMethod.Put, "/api/identity/home/choice", admin, new { gateway = "main" });

        Assert.Equal(HttpStatusCode.OK, chosen.StatusCode);
        Assert.Null((await chosen.Content.ReadFromJsonAsync<IdentityHomeChosen>(ct))!.Warning);
        Assert.Equal(main.Server.Id, Home.Record!.Server);
        Assert.Equal(dmz.Registered, dmz.Removed);                                            // the old home keeps no client of the console
        Assert.Equal(main.Issuer.GetLeftPart(UriPartial.Authority), await SignInGoesToAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, ConsoleFederation.HomePath, dora)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, ConsoleFederation.HomePath, admin)).StatusCode);
        Assert.NotNull(dmz.Users.List().SingleOrDefault(u => u.DisplayName == "Dora"));       // the old home's people are as they were
        Assert.Equal(ServerRole.None, console.Services.GetRequiredService<FederatedUsers>().RolesIn(doraId));   // and hold nothing here any more
        var maya = await SignInAsync(main, "Maya");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, ConsoleFederation.HomePath, maya)).StatusCode);
        var file = File.ReadAllText(SettingsFile);
        Assert.Contains("# who people sign in through\nidentity:\n  home: main\n", file);

        // a restart keeps it, though the other Gateway is in the list too
        await console.DisposeAsync();
        await StartConsoleAsync();
        await PassAsync();
        Assert.Equal(main.Server.Id, Home.Record!.Server);
    }

    [Fact]
    public async Task With_none_named_the_first_Gateway_that_joins_is_chosen_and_written_and_a_later_one_changes_nothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = await JoinAsync("first");
        await PassAsync();
        Assert.Equal("first", ConsoleIdentitySettings.Load(SettingsFile));
        var client = Home.Record!.ClientId;

        var later = await JoinAsync("later");
        await PassAsync();

        Assert.Equal(first.Server.Id, Home.Record!.Server);
        Assert.Equal(client, Home.Record.ClientId);
        Assert.Empty(later.Registered);
        var shown = Home.Show();
        Assert.Equal(("first", first.Server.Id, (string?)null), (shown.Setting, shown.Server, shown.Problem));
        Assert.Equal(2, shown.Gateways.Count);

        // forgetting the home's Gateway takes the setting with it, so another can be chosen
        await console.Services.GetRequiredService<ConsoleInstances>().RemoveAsync(first.Server.Id, ct);
        await Home.ForgetAsync(first.Server.Id, ct);
        Assert.Null(ConsoleIdentitySettings.Load(SettingsFile));
        Assert.Null(Home.Record);
    }

    [Fact]
    public async Task A_second_instance_of_the_home_s_group_changes_nothing_and_its_people_keep_their_roles()
    {
        var ct = TestContext.Current.CancellationToken;
        var first = await JoinAsync("main");
        await PassAsync();
        var dora = await SignInAsync(first, "Dora");
        var doraId = first.Users.List().Single(u => u.DisplayName == "Dora").Id;
        var held = console.Services.GetRequiredService<FederatedUsers>().RolesIn(doraId);
        var client = Home.Record!.ClientId;

        // the second instance joins as a join records it: the group's instance id, from an address of its own
        var second = new JoinedServer(first.Server.Id, "Gateway main", "gateway", new Uri("https://127.0.0.1:1"), "", [], ServerRole.Admin, "main", "jt-2", "test", DateTimeOffset.UtcNow) { TrustDomain = DbDataKit.Trust.LocalSuiteIssuer.TestDomain };
        await console.Services.GetRequiredService<ConsoleJoins>().RecordAsync(second, ct);
        await PassAsync();

        var shown = Home.Show();
        Assert.Equal(("main", first.Server.Id, (string?)null), (shown.Setting, shown.Server, shown.Problem));
        Assert.Equal(first.Server.Id, Assert.Single(shown.Gateways).Id);
        Assert.Equal(2, console.Services.GetRequiredService<ConsoleInstances>().All().Single().Addresses.Count);
        await Home.ChooseAsync("main", ct);
        Assert.Equal(client, Home.Record!.ClientId);
        Assert.Single(first.Registered);
        Assert.Equal(held, console.Services.GetRequiredService<FederatedUsers>().RolesIn(doraId));
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, ConsoleFederation.HomePath, dora)).StatusCode);
    }

    [Fact]
    public async Task A_Gateway_that_cannot_take_the_console_changes_nothing()
    {
        var first = await JoinAsync("first");
        await PassAsync();
        var second = await JoinAsync("second");
        second.RefusesClients = true;
        var before = Home.Record;
        var admin = TestPeople.Session(console.Services, "Break Glass", ConsoleRole.Admin);

        var refused = await SendAsync(HttpMethod.Put, "/api/identity/home/choice", admin, new { gateway = "second" });
        var unknown = await SendAsync(HttpMethod.Put, "/api/identity/home/choice", admin, new { gateway = "no-such" });

        Assert.Contains("the home takes no more clients", await refused.Content.ReadAsStringAsync());
        Assert.Contains("no Gateway the console manages", await unknown.Content.ReadAsStringAsync());
        Assert.False(refused.IsSuccessStatusCode);
        Assert.False(unknown.IsSuccessStatusCode);
        Assert.Equal(before, Home.Record);
        Assert.Equal("first", ConsoleIdentitySettings.Load(SettingsFile));
        Assert.Empty(first.Removed);
    }

    [Fact]
    public async Task A_home_the_console_cannot_record_leaves_the_setting_the_home_and_its_sessions_as_they_were()
    {
        // a text column of PostgreSQL holds no NUL character, so the home's record cannot be written after the console registered there
        Assert.SkipUnless(TestStateEngines.RunEngine.Id == TestStateEngines.Postgres, "the fault is one PostgreSQL has");
        var first = await JoinAsync("first");
        await PassAsync();
        var dora = await SignInAsync(first, "Dora");
        var second = await JoinAsync("second");
        second.Fingerprint = "no\0such";
        var before = Home.Record;
        var secret = await KeptSecretAsync();
        var admin = TestPeople.Session(console.Services, "Break Glass", ConsoleRole.Admin);

        var refused = await SendAsync(HttpMethod.Put, "/api/identity/home/choice", admin, new { gateway = "second" });

        Assert.False(refused.IsSuccessStatusCode);
        Assert.Contains("could not record it", await refused.Content.ReadAsStringAsync());
        Assert.Equal("first", ConsoleIdentitySettings.Load(SettingsFile));
        Assert.Equal(before, Home.Record);
        Assert.Equal(second.Registered, second.Removed);
        Assert.Empty(first.Removed);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(HttpMethod.Get, ConsoleFederation.HomePath, dora)).StatusCode);
        // the old home's client secret is still the one kept
        Assert.Equal(secret, await KeptSecretAsync());
    }

    [Fact]
    public async Task The_setup_command_shows_the_home_and_while_the_console_is_stopped_writes_the_choice()
    {
        var first = await JoinAsync("first");
        await PassAsync();
        var second = await JoinAsync("second");
        await console.DisposeAsync();

        var (exit, output, error) = await RunAsync("setup", "identity-home", "second", "--repo", ConsoleDirectory, "--recovery");

        Assert.True(exit == 0, error + output);
        Assert.Equal("second", ConsoleIdentitySettings.Load(SettingsFile));
        await StartConsoleAsync();
        await PassAsync();
        Assert.Equal(second.Server.Id, Home.Record!.Server);
        Assert.Equal(first.Registered, first.Removed);
    }

    private static async Task<(int Exit, string Out, string Error)> RunAsync(params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = await TestConsole.RunAsync(args, new CliContext(output, error, TextReader.Null, TestContext.Current.CancellationToken));
        return (exit, output.ToString(), error.ToString());
    }
}

public sealed class ConsoleIdentitySettingsTests
{
    private static RegisteredInstance Gateway(string id, string name, string? group) => new(id, name, new Uri("https://localhost:1"), DbDataKit.Trust.SuiteKinds.Gateway, group, 1, null);

    [Fact]
    public void A_Gateway_is_named_by_its_id_its_group_or_its_name_and_a_name_two_share_is_refused()
    {
        RegisteredInstance[] servers = [Gateway("g1", "Alpha", "main"), Gateway("g2", "Beta", null), Gateway("g3", "Beta", null)];

        Assert.Equal("g1", ConsoleIdentitySettings.Resolve("main", servers).Gateway!.InstanceId);
        Assert.Equal("g1", ConsoleIdentitySettings.Resolve("alpha", servers).Gateway!.InstanceId);
        Assert.Equal("g2", ConsoleIdentitySettings.Resolve("g2", servers).Gateway!.InstanceId);
        Assert.Contains("names 2 Gateways", ConsoleIdentitySettings.Resolve("Beta", servers).Problem);
        Assert.Equal("main", ConsoleIdentitySettings.NameFor(servers[0], servers));
        Assert.Equal("g2", ConsoleIdentitySettings.NameFor(servers[1], servers));
    }

    [Fact]
    public void A_setting_of_the_section_that_is_not_one_is_refused_naming_the_file_and_the_line()
    {
        var file = Path.Combine(Path.GetTempPath(), "ddk-identity-" + Guid.NewGuid().ToString("N")[..8] + ".yaml");
        File.WriteAllText(file, "identity:\n  hom: main\n");
        try
        {
            var refused = Assert.Throws<InvalidOperationException>(() => ConsoleIdentitySettings.Load(file));
            Assert.Contains("line 2: 'hom' is not an identity setting (home)", refused.Message);
        }
        finally { File.Delete(file); }
    }
}
