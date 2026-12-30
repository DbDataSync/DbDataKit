using DbDataGateway.Tests.Support;
using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using DbDataKit.Identity;
using DbDataKit.Secrets;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Server.Secrets;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace DbDataGateway.Tests.Config;

/// <summary>
/// Plan 20 O06: the identity home as a module of the serving layer. It has a listener of its own (never the Flight or management port), its people and keys in the Gateway's state, its first-run invitation in the
/// data directory, the shared administration verbs at the command line, and a console (an OpenID Connect client) signs a person in through it.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed class IdentityModuleTests : IAsyncLifetime
{
    private readonly string dataDirectory = Path.Combine(Path.GetTempPath(), "dbgateway-identity-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication? app;
    private int flightPort, managementPort, identityPort;

    private static int FreePort() => TestPorts.Free();

    private static HttpClient Trusting(Uri? baseAddress = null, Version? version = null) =>
        new(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, ServerCertificateCustomValidationCallback = (_, _, _, _) => true })
        {
            BaseAddress = baseAddress,
            DefaultRequestVersion = version ?? HttpVersion.Version11,
            DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact,
        };

    private string IdentityUrl => $"https://localhost:{identityPort}";

    public ValueTask InitializeAsync()
    {
        var config = GatewayConfigFile.DirectoryIn(dataDirectory);
        Directory.CreateDirectory(config);
        File.WriteAllText(Path.Combine(config, "server.yaml"), "schemaVersion: 2\ntls: { mode: selfSigned }\n");
        TestGateway.WriteState(dataDirectory);   // the identity verbs on the folder find the state the server uses
        return ValueTask.CompletedTask;
    }

    private Task StartAsync(params string[] more) => StartAsync(null, more);

    private async Task StartAsync(Action<IServiceCollection>? services, params string[] more)
    {
        // a free port is looked up and released before the server binds it, so another process can take it in between: that is answered by looking up others
        for (var attempt = 1; ; attempt++)
        {
            (flightPort, managementPort, identityPort) = (FreePort(), FreePort(), FreePort());
            app = TestGateway.Build([
                $"--Gateway:DataDirectory={dataDirectory}", $"--Gateway:FlightSql:Listen=https://127.0.0.1:{flightPort}",
                "--Gateway:Management:Enabled=true", $"--Gateway:Management:Listen=https://127.0.0.1:{managementPort}",
                $"--Gateway:Identity:Listen=https://127.0.0.1:{identityPort}", .. more,
            ], overrideServices: services);
            try
            {
                await app.StartAsync();
                return;
            }
            catch (IOException ex) when (attempt < 5 && ex.Message.Contains("address already in use", StringComparison.OrdinalIgnoreCase))
            {
                await app.DisposeAsync();
                app = null;
            }
        }
    }

    private async Task StopAsync()
    {
        if (app is null) return;
        await app.StopAsync();
        await app.DisposeAsync();
        app = null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        TestFolder.Delete(dataDirectory);
    }

    [Fact]
    public void The_options_refuse_an_identity_home_without_tls_on_another_listeners_port_or_with_a_public_address_that_is_not_https()
    {
        static IReadOnlyList<DbDataKit.Config.Yaml.ConfigDiagnostic> Load(string yaml)
        {
            using var file = TempConfig.Create(("server.yaml", yaml));
            return ConfigTestSupport.LoadDirectory(file.Directory).Diagnostics;
        }

        // the home is on in every Gateway that serves https: it has no switch, so `enabled` is an unknown key
        Assert.Contains(Load("identity: { enabled: true }\n"), d => d.Message.Contains("Unknown key `enabled`", StringComparison.Ordinal));
        Assert.DoesNotContain(Load("tls: { mode: none }\nflightsql: { listen: http://127.0.0.1:9000 }\n"), d => d.KeyPath?.StartsWith("Identity", StringComparison.Ordinal) == true);
        Assert.Contains(Load("flightsql: { listen: https://127.0.0.1:8817 }\nidentity: { listen: https://127.0.0.1:8817 }\n"), d => d.KeyPath == "Identity.Listen");
        Assert.Contains(Load("management: { enabled: true, listen: https://127.0.0.1:8817 }\nidentity: { listen: https://127.0.0.1:8817 }\n"), d => d.KeyPath == "Identity.Listen");
        Assert.Contains(Load("identity: { address: 'everywhere' }\n"), d => d.Message.Contains("Unknown key `address`", StringComparison.Ordinal));
        // the home's address is the sign-in host of the host-name list: `publicUrl` is not a key of the section
        Assert.Contains(Load("identity: { publicUrl: 'https://identity.example' }\n"), d => d.Message.Contains("Unknown key `publicUrl`", StringComparison.Ordinal));

        // personal access tokens (U20): an install may lower the maximum, never past a year
        Assert.Contains(Load("identity: { accessTokenMaxDays: 400 }\n"), d => d.KeyPath == "Identity.AccessTokenMaxDays");
        Assert.DoesNotContain(Load("identity: { accessTokenMaxDays: 30 }\n"), d => d.KeyPath == "Identity.AccessTokenMaxDays");

        // Entra (O06b): the tenant over https, with the app's id and secret; no half a section
        Assert.Contains(Load("identity: { entra: { authority: 'http://login.example/t/v2.0', clientId: a, clientSecret: 'vault:corp/entra' } }\n"), d => d.KeyPath == "Identity.Entra.Authority");
        Assert.Contains(Load("identity: { entra: { authority: 'https://login.microsoftonline.com/t/v2.0', clientSecret: 'vault:corp/entra' } }\n"), d => d.KeyPath == "Identity.Entra.ClientId");
        Assert.Contains(Load("identity: { entra: { authority: 'https://login.microsoftonline.com/t/v2.0', clientId: a } }\n"), d => d.KeyPath == "Identity.Entra.ClientSecret");
        Assert.Contains(Load("identity: { entra: { clientId: a } }\n"), d => d.KeyPath == "Identity.Entra.Authority");
        Assert.DoesNotContain(Load($"identity: {{ windows: {{ enabled: true{WindowsAccount} }}, entra: {{ authority: 'https://login.microsoftonline.com/t/v2.0', clientId: a, clientSecret: 'vault:corp/entra' }} }}\n"),
            d => d.KeyPath?.StartsWith("Identity", StringComparison.Ordinal) == true);

        // the app's secret is a vault reference: the Gateway's own store, any other reference and the secret itself are refused, naming the file and the setting
        foreach (var held in new[] { "secret:dbdatakit:gateway:identity:entra", "env:ENTRA_SECRET", "file:/run/secrets/entra", "the-secret-itself", "vault:corp" })
        {
            var refused = Assert.Single(Load($"identity: {{ entra: {{ authority: 'https://login.microsoftonline.com/t/v2.0', clientId: a, clientSecret: '{held}' }} }}\n"), d => d.KeyPath == "Identity.Entra.ClientSecret");
            Assert.Contains("`identity.entra.clientSecret` in server.yaml must be a `vault:` reference", refused.Message, StringComparison.Ordinal);
            Assert.EndsWith("server.yaml", refused.Path, StringComparison.Ordinal);
            Assert.DoesNotContain("the-secret-itself", refused.Message, StringComparison.Ordinal);
        }

        // Windows sign-in: on Linux with one of the Gateway's Kerberos accounts, which Windows does not take
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains(Load("identity: { windows: { enabled: true, kerberosAccount: web } }\n"), d => d.KeyPath == "Identity.Windows.KerberosAccount");
            Assert.Contains(Load("identity: { windows: { enabled: true, ldap: [dc1.corp.example.com] } }\n"), d => d.KeyPath == "Identity.Windows.Ldap");
        }
        else
        {
            Assert.Contains(Load("identity: { windows: { enabled: true } }\n"), d => d.KeyPath == "Identity.Windows.KerberosAccount" && d.Message.Contains("Kerberos accounts", StringComparison.Ordinal));
            Assert.Contains(Load("identity: { windows: { enabled: true, kerberosAccount: 'Web Site' } }\n"), d => d.KeyPath == "Identity.Windows.KerberosAccount");
            // in a container of a host service on Windows the host's front signs people in, and no Kerberos account is named
            using var front = TempConfig.Create(("server.yaml", "identity: { windows: { enabled: true } }\n"));
            using var root = (Microsoft.Extensions.Configuration.ConfigurationRoot)new Microsoft.Extensions.Configuration.ConfigurationBuilder().Add(new GatewayConfigDirectorySource(front.Directory)).Build();
            Assert.DoesNotContain(GatewayConfig.Load(root, new GatewayConfigLoadOptions { FrontSignsInWindows = true }).Diagnostics, d => d.KeyPath?.StartsWith("Identity", StringComparison.Ordinal) == true);
            Assert.Contains(GatewayConfig.Load(root, new GatewayConfigLoadOptions { FrontSignsInWindows = false }).Diagnostics, d => d.KeyPath == "Identity.Windows.KerberosAccount");
            Assert.DoesNotContain(Load("identity: { windows: { enabled: true, kerberosAccount: web, ldap: [dc1.corp.example.com, 'dc2.corp.example.com:389'] } }\n"),
                d => d.KeyPath?.StartsWith("Identity", StringComparison.Ordinal) == true);
        }
    }

    /// <summary>The Kerberos account the Windows sign-in names on Linux, as the YAML of the <c>windows</c> section's tail.</summary>
    private static string WindowsAccount => OperatingSystem.IsWindows() ? "" : ", kerberosAccount: web";

    [Fact]
    public async Task The_home_is_served_on_its_own_listener_and_on_no_other_and_writes_its_first_run_invitation()
    {
        await StartAsync();
        using var http = Trusting(new Uri(IdentityUrl));
        var discovery = JsonNode.Parse(await http.GetStringAsync("/.well-known/openid-configuration"))!;
        Assert.Equal(IdentityUrl, (string?)discovery["issuer"]);
        Assert.Contains("identity-sign-in", await http.GetStringAsync(IdentityHome.SignInPath));
        Assert.Contains("identity-invite", await http.GetStringAsync(IdentityHome.InvitePath));
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/users")).StatusCode);   // the people are not listed to anyone not signed in

        // a browser speaks HTTP/1.1 to it; the Flight listener is HTTP/2 only and the management API is the console's
        using var flight = Trusting(new Uri($"https://127.0.0.1:{flightPort}"), HttpVersion.Version20);
        Assert.Equal(HttpStatusCode.NotFound, (await flight.GetAsync("/.well-known/openid-configuration")).StatusCode);
        using var management = Trusting(new Uri($"https://127.0.0.1:{managementPort}"));
        foreach (var path in new[] { "/.well-known/openid-configuration", IdentityHome.SignInPath, IdentityHome.InvitePath })
            Assert.Equal(HttpStatusCode.NotFound, (await management.GetAsync(path)).StatusCode);

        // no first-run invitation: people come by the invitations a console makes
        Assert.False(File.Exists(Path.Combine(GatewayIdentityModule.DirectoryOf(new GatewayOptions { DataDirectory = dataDirectory }), DbDataKit.Web.Auth.BootstrapInvite.FileName)));
    }

    [Fact]
    public async Task An_instance_that_lists_only_the_identity_module_opens_no_flight_port()
    {
        File.WriteAllText(Path.Combine(GatewayConfigFile.DirectoryIn(dataDirectory), "server.yaml"), "schemaVersion: 2\ntls: { mode: selfSigned }\nmodules: [identity]\n");
        await StartAsync();

        using var home = Trusting(new Uri(IdentityUrl));
        Assert.Equal(HttpStatusCode.OK, (await home.GetAsync("/.well-known/openid-configuration")).StatusCode);
        using var flight = new TcpClient();
        await Assert.ThrowsAsync<SocketException>(async () => await flight.ConnectAsync(IPAddress.Loopback, flightPort));
    }

    [Fact]
    public void A_module_that_does_not_exist_is_refused_naming_the_setting_and_the_known_ones()
    {
        using var file = TempConfig.Create(("server.yaml", "modules: [flightsql, ftp]\n"));
        var diagnostics = ConfigTestSupport.LoadDirectory(file.Directory).Diagnostics;
        var refused = Assert.Single(diagnostics, d => d.KeyPath == "Modules");
        Assert.Contains("`ftp`", refused.Message);
        Assert.Contains("flightsql, identity", refused.Fix);
    }

    [Fact]
    public async Task A_console_signs_a_person_in_through_the_serving_layer_with_the_homes_id_and_roles()
    {
        await StartAsync();
        var state = app!.Services.GetRequiredService<StateDatabase>();
        var ada = new IdentityUserStore(state).CreateUser("Ada Lovelace", "ada@example.invalid", emailVerified: true);

        // the operator's commands, on the same state, with the server running
        static async Task<(int Exit, IDictionary<string, object?> Data)> Run(params string[] args)
        {
            var context = new DbDataKit.Cli.CliContext(new StringWriter(), new StringWriter(), TextReader.Null);
            return (await DbDataGateway.Server.Hosting.Cli.Router().RunAsync(args, context), context.Data);
        }
        const string Redirect = "https://console.example.invalid/api/identity/callback";
        var registered = await Run("identity", "client-add", "--repo", dataDirectory, "--name", "Operations console", "--redirect", Redirect);
        Assert.Equal(0, registered.Exit);
        Assert.Equal(0, (await Run("identity", "assign", "--repo", dataDirectory, "--user", ada.Id, "--server", "build-1", "--roles", "operator")).Exit);

        // the console begins a sign-in; the person, signed in at the home (the session a passkey sign-in makes), is sent back with a code; the console completes it
        var client = new OpenIdClient(new OpenIdClientOptions(IdentityUrl, (string)registered.Data["client_id"]!, (string)registered.Data["secret"]!, Redirect), Trusting());
        var authorize = await client.BeginAsync("/servers", default);
        Assert.StartsWith(IdentityUrl + "/identity/authorize?", authorize.AbsoluteUri);

        using var browser = Trusting();
        var notSignedIn = await browser.GetAsync(authorize);
        Assert.Equal(HttpStatusCode.Redirect, notSignedIn.StatusCode);
        Assert.StartsWith(IdentityHome.SignInPath, notSignedIn.Headers.Location!.OriginalString);

        var request = new HttpRequestMessage(HttpMethod.Get, authorize);
        request.Headers.Add("Cookie", $"{GatewayIdentityModule.Auth.SessionCookie}={new IdentitySessionStore(state).Create(ada.Id).Id}");
        var back = await browser.SendAsync(request);
        Assert.Equal(HttpStatusCode.Redirect, back.StatusCode);
        Assert.StartsWith(Redirect + "?", back.Headers.Location!.AbsoluteUri);

        var query = System.Web.HttpUtility.ParseQueryString(back.Headers.Location.Query);
        var signedIn = await client.CompleteAsync(query["state"], query["code"], query["error"], default);
        Assert.Equal(ada.Id, signedIn.Identity.UserId);
        Assert.Equal("/servers", signedIn.ReturnUrl);
        Assert.Contains(signedIn.Identity.Roles, r => r.Key.Contains("build-1", StringComparison.Ordinal) && r.Value.Contains("operator"));
    }

    [Fact]
    public async Task The_command_line_reads_the_settings_without_keeping_a_watch_on_the_folder()
    {
        // every `dbdatakit-gateway identity` verb reads the settings; a watcher left behind each time is an inotify instance on Linux, and a user has 128 of them
        if (!OperatingSystem.IsLinux()) return;
        static int Watches() => new DirectoryInfo("/proc/self/fd").GetFileSystemInfos().Count(f => f.LinkTarget?.Contains("inotify", StringComparison.Ordinal) == true);
        var before = Watches();
        for (var i = 0; i < 20; i++)
        {
            var context = new DbDataKit.Cli.CliContext(new StringWriter(), new StringWriter(), TextReader.Null);
            Assert.Equal(0, await DbDataGateway.Server.Hosting.Cli.Router().RunAsync(["identity", "client-list", "--repo", dataDirectory], context));
        }
        Assert.True(Watches() <= before, $"{Watches() - before} inotify instances were left behind by 20 commands.");
    }

    /// <summary><c>dbdatakit-gateway identity ...</c> on this instance's directory: its exit code and what it wrote.</summary>
    private async Task<(int Exit, string Out)> Identity(params string[] args)
    {
        var output = new StringWriter();
        var exit = await DbDataGateway.Server.Hosting.Cli.Router().RunAsync(["identity", .. args, "--repo", dataDirectory], new DbDataKit.Cli.CliContext(output, new StringWriter(), TextReader.Null));
        return (exit, output.ToString());
    }

    /// <summary>The data of the JSON document <c>dbdatakit-gateway identity ... --format json</c> writes.</summary>
    private async Task<JsonObject> IdentityData(params string[] args)
    {
        var (exit, output) = await Identity([.. args, "--format", "json"]);
        Assert.Equal(0, exit);
        return (JsonObject)JsonNode.Parse(output)!["data"]!;
    }

    [Fact]
    public async Task The_identity_noun_registers_clients_and_gives_roles_and_a_wrong_use_is_refused()
    {
        var list = await Identity("client-list");
        Assert.Equal(0, list.Exit);
        Assert.Contains("No client yet", list.Out);

        Assert.Equal(0, (await Identity("client-add", "--name", "App", "--redirect", "https://app.example/cb, https://app.example/cb2", "--public")).Exit);
        var clients = (await IdentityData("client-list"))["clients"]!.AsArray();
        var app = Assert.Single(clients)!;
        Assert.Equal("App", (string)app["name"]!);
        Assert.Equal(["https://app.example/cb", "https://app.example/cb2"], app["redirect_uris"]!.AsArray().Select(u => (string)u!));
        Assert.False((bool)app["confidential"]!);

        Assert.Equal(2, (await Identity("client-add", "--name", "Bad", "--redirect", "not a uri")).Exit);
        Assert.Equal(2, (await Identity("client-add", "--name", "NoRedirect")).Exit);
        Assert.Equal(2, (await Identity("assign", "--user", "x", "--roles", "admin")).Exit);                         // no server or app
        Assert.Equal(2, (await Identity("assign", "--user", "x", "--server", "s", "--app", "a", "--roles", "admin")).Exit);
        Assert.Equal(2, (await Identity("assign", "--user", "x", "--server", "s", "--roles", "emperor")).Exit);
        Assert.Equal(1, (await Identity("assign", "--user", "nobody", "--server", "s", "--roles", "admin")).Exit);
    }

    [Fact]
    public async Task An_external_group_is_mapped_and_unmapped_from_the_command_line()
    {
        var state = TestGateway.StateOf(dataDirectory);
        var grace = new IdentityUserStore(state).CreateUser("Grace", "grace@example.invalid");
        var home = new HomeDirectory(state);
        home.SetExternalGroups(grace.Id, ExternalSources.Entra, ["Group-1"]);

        Assert.Equal(0, (await Identity("map-group", "--source", "entra", "--group", "group-1", "--server", "s1", "--project", "sales", "--roles", "author")).Exit);
        Assert.Equal(ServerRole.Author, home.RolesOn(grace.Id, "s1").Projects["sales"] & ServerRole.Author);
        Assert.Equal(0, (await Identity("map-group", "--source", "entra", "--group", "group-1", "--app", "console", "--roles", "viewer")).Exit);
        Assert.Equal(ServerRole.Viewer, home.RolesIn(grace.Id, "console"));
        Assert.Equal(0, (await Identity("map-group", "--source", "entra", "--group", "group-1", "--app", "console", "--roles", "none")).Exit);
        Assert.Equal(ServerRole.None, home.RolesIn(grace.Id, "console"));
        Assert.Equal(2, (await Identity("map-group", "--source", "ldap", "--group", "g", "--app", "c", "--roles", "viewer")).Exit);
    }

    [Fact]
    public async Task The_signing_keys_survive_a_restart_and_an_instance_with_another_group_key_refuses_to_start_naming_it()
    {
        await StartAsync();
        using (var http = Trusting(new Uri(IdentityUrl)))
        {
            var before = await http.GetStringAsync("/identity/jwks");
            await StopAsync();
            await StartAsync();
            using var again = Trusting(new Uri(IdentityUrl));
            Assert.Equal(before, await again.GetStringAsync("/identity/jwks"));
        }
        await StopAsync();
        var store = SecretsRuntime.OpenStore(new GatewayOptions { DataDirectory = dataDirectory });

        // another group key in this instance's store: what an instance given another group's key would have
        using (var other = SecretValue.From(KeySigningKeyProtector.NewKey()))
            await store.SetAsync(SecretName.Parse(DbDataGateway.Server.State.GroupSessionKey.Secret), other);
        var failed = await Assert.ThrowsAnyAsync<SecretConfigurationException>(() => StartAsync());
        Assert.Contains(DbDataGateway.Server.State.GroupSessionKey.Secret, failed.Message);
        Assert.Contains("same key", failed.Message);
        if (app is not null) { await app.DisposeAsync(); app = null; }
    }

    [Fact]
    public async Task A_start_refuses_signing_keys_another_key_protected_naming_the_group_key()
    {
        // signing keys protected with another key: the start stops, naming the group's key
        var state = TestGateway.StateOf(dataDirectory);
        _ = new SigningKeys(state, KeySigningKeyProtector.FromBase64(KeySigningKeyProtector.NewKey())).Current();
        var failed = await Assert.ThrowsAnyAsync<SecretConfigurationException>(() => StartAsync());
        Assert.Contains(DbDataGateway.Server.State.GroupSessionKey.Secret, failed.Message);
        Assert.Contains("do not open", failed.Message);
        if (app is not null) { await app.DisposeAsync(); app = null; }
    }

    [Fact]
    public async Task A_person_signs_in_at_the_serving_layer_through_entra_with_the_mapped_roles_and_a_refused_sign_in_signs_nobody_in()
    {
        // a stand-in tenant: discovery, keys, and a token endpoint that signs an RS256 id token with a groups claim for the home's app
        using var tenantKey = RSA.Create(2048);
        var authority = "";   // known once the tenant listens: it binds port 0 and its address is read back
        var nonce = "";
        var tenantBuilder = WebApplication.CreateSlimBuilder();
        tenantBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var tenant = tenantBuilder.Build();
        tenant.MapGet("/t/v2.0/.well-known/openid-configuration", () => Results.Json(new { issuer = authority, authorization_endpoint = authority + "/authorize", token_endpoint = authority + "/token", jwks_uri = authority + "/keys" }));
        tenant.MapGet("/t/v2.0/keys", () =>
        {
            var p = tenantKey.ExportParameters(false);
            return Results.Json(new { keys = new[] { new { kty = "RSA", kid = "k1", n = Base64Url.EncodeToString(p.Modulus!), e = Base64Url.EncodeToString(p.Exponent!) } } });
        });
        tenant.MapPost("/t/v2.0/token", async (HttpRequest request) =>
        {
            var form = await request.ReadFormAsync();
            if (form["client_secret"] != "tenant-secret") return Results.Json(new { error = "invalid_client" }, statusCode: 401);
            static string B(object o) => Base64Url.EncodeToString(JsonSerializer.SerializeToUtf8Bytes(o));
            var input = B(new { alg = "RS256", kid = "k1" }) + "." + B(new Dictionary<string, object>
            {
                ["iss"] = authority, ["aud"] = "home-app", ["exp"] = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds(), ["sub"] = "oid-ada", ["name"] = "Ada Lovelace", ["nonce"] = nonce, ["groups"] = new[] { "g-operators" },
            });
            return Results.Json(new { id_token = input + "." + Base64Url.EncodeToString(tenantKey.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)) });
        });
        await tenant.StartAsync();
        authority = tenant.Urls.Single() + "/t/v2.0";

        await using var secret = await VaultedEntraSecret.StartAsync("tenant-secret", dataDirectory);
        await StartAsync(secret.Services, $"--Gateway:Identity:Entra:Authority={authority}", "--Gateway:Identity:Entra:ClientId=home-app", $"--Gateway:Identity:Entra:ClientSecret={VaultedEntraSecret.Reference}", "--Gateway:Identity:Windows:Enabled=true",
            OperatingSystem.IsWindows() ? "--Gateway:Identity:Windows:Enabled=true" : "--Gateway:Identity:Windows:KerberosAccount=web");
        var state = app!.Services.GetRequiredService<StateDatabase>();
        new HomeDirectory(state).MapExternalGroup(ExternalSources.Entra, "g-operators", "build-1", ServerRole.Operator);
        using var browser = Trusting(new Uri(IdentityUrl));

        // the home's sign-in page offers both upstreams
        var page = await browser.GetStringAsync(IdentityHome.SignInPath);
        Assert.Contains("identity-sign-in-entra", page);
        Assert.Contains("identity-sign-in-windows", page);

        async Task<HttpResponseMessage> ThroughTenant(string back)
        {
            var start = await browser.GetAsync(UpstreamSignIn.EntraPath);
            Assert.Equal(HttpStatusCode.Redirect, start.StatusCode);
            Assert.StartsWith(authority + "/authorize?", start.Headers.Location!.AbsoluteUri);
            var query = System.Web.HttpUtility.ParseQueryString(start.Headers.Location.Query);
            Assert.Equal(IdentityUrl + UpstreamSignIn.EntraCallbackPath, query["redirect_uri"]);
            nonce = query["nonce"]!;
            return await browser.GetAsync($"{UpstreamSignIn.EntraCallbackPath}?state={Uri.EscapeDataString(query["state"]!)}&{back}");
        }
        static bool SetsSession(HttpResponseMessage r) => r.Headers.TryGetValues("Set-Cookie", out var c) && c.Any(v => v.StartsWith(GatewayIdentityModule.Auth.SessionCookie + "=", StringComparison.Ordinal));

        var refused = await ThroughTenant("error=access_denied");
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.False(SetsSession(refused));
        Assert.Empty(new IdentityUserStore(state).List());

        var signedIn = await ThroughTenant("code=from-tenant");
        Assert.Equal(HttpStatusCode.Redirect, signedIn.StatusCode);
        Assert.True(SetsSession(signedIn));
        var ada = Assert.Single(new IdentityUserStore(state).List());
        Assert.Equal("Ada Lovelace", ada.DisplayName);
        Assert.True(new HomeDirectory(state).RolesOn(ada.Id, "build-1").Roles.HasFlag(ServerRole.Operator));
    }

    [Fact]
    public async Task Windows_sign_in_is_offered_and_challenged_where_the_home_is_under_the_public_listener()
    {
        var publicPort = 0;
        // the home has no listener of its own here: it is mounted under /-/identity on the public one
        app = await TestPorts.StartAsync(() =>
        {
            publicPort = FreePort();
            return TestGateway.Build([
                $"--Gateway:DataDirectory={dataDirectory}", "--Gateway:FlightSql:Listen=https://127.0.0.1:0", "--Gateway:Management:Enabled=false",
                $"--Gateway:Public:Listen=https://127.0.0.1:{publicPort}", "--Gateway:Identity:Windows:Enabled=true",
                OperatingSystem.IsWindows() ? "--Gateway:Identity:Windows:Enabled=true" : "--Gateway:Identity:Windows:KerberosAccount=web",
            ]);
        });
        using var browser = Trusting(new Uri($"https://localhost:{publicPort}"));

        var page = await browser.GetStringAsync("/-/identity/sign-in");
        Assert.Contains("identity-sign-in-windows", page);

        var challenged = await browser.GetAsync("/-/identity/upstream/windows");
        Assert.Equal(HttpStatusCode.Unauthorized, challenged.StatusCode);
        Assert.Contains(challenged.Headers.WwwAuthenticate, h => h.Scheme == "Negotiate");
    }

    [Fact]
    public async Task A_vault_reference_that_names_nothing_leaves_the_gateway_running_and_refuses_the_entra_sign_in()
    {
        var authority = "";
        var tenantBuilder = WebApplication.CreateSlimBuilder();
        tenantBuilder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var tenant = tenantBuilder.Build();
        tenant.MapGet("/t/v2.0/.well-known/openid-configuration", () => Results.Json(new { issuer = authority, authorization_endpoint = authority + "/authorize", token_endpoint = authority + "/token", jwks_uri = authority + "/keys" }));
        await tenant.StartAsync();
        authority = tenant.Urls.Single() + "/t/v2.0";

        await using var secret = await VaultedEntraSecret.StartAsync("tenant-secret", dataDirectory);
        await StartAsync(secret.Services, $"--Gateway:Identity:Entra:Authority={authority}", "--Gateway:Identity:Entra:ClientId=home-app", "--Gateway:Identity:Entra:ClientSecret=vault:corp/no-such-secret");
        using var browser = Trusting(new Uri(IdentityUrl));

        var start = await browser.GetAsync(UpstreamSignIn.EntraPath);
        var state = System.Web.HttpUtility.ParseQueryString(start.Headers.Location!.Query)["state"]!;
        var back = await browser.GetAsync($"{UpstreamSignIn.EntraCallbackPath}?state={Uri.EscapeDataString(state)}&code=from-tenant");

        Assert.Equal(HttpStatusCode.Forbidden, back.StatusCode);
        var page = await back.Content.ReadAsStringAsync();
        Assert.Contains("could not read its Entra app", page, StringComparison.Ordinal);
        Assert.DoesNotContain("Entra ID did not sign you in", page, StringComparison.Ordinal);   // the tenant refused nothing
        Assert.DoesNotContain("no-such-secret", page, StringComparison.Ordinal);   // the reference is for the log, not for who is signing in
    }

    [Fact]
    public async Task The_management_api_administers_the_home_this_gateway_serves_and_says_so_when_it_serves_none()
    {
        // the home's admin API, under the management API's prefix; the local channel's caller holds every role
        var database = TestFolderStates.For(Path.Combine(dataDirectory, "admin-test")).Open(DbDataKit.Identity.IdentityHomeState.Modules);
        Directory.CreateDirectory(dataDirectory);
        var configuration = new ConfigurationBuilder().Build();
        var served = new DbDataGateway.Server.Management.GatewayManagement(configuration, dataDirectory, "gateway-1", "test", identityAdmin: new IdentityAdminApi(database, "https://identity.example.invalid/"));
        var caller = DbDataGateway.Server.Management.ManagementCaller.Local("operator");

        var made = await served.HandleAsync("POST", IdentityAdminApi.Prefix + "/service-accounts", "{\"name\":\"nightly\"}", caller);
        Assert.Equal(200, made.Status);
        var listed = await served.HandleAsync("GET", IdentityAdminApi.Prefix + "/service-accounts", null, caller);
        Assert.Equal("nightly", (string?)listed.Body["service_accounts"]![0]!["name"]);
        Assert.Equal(204, (await served.HandleAsync("DELETE", IdentityAdminApi.Prefix + "/service-accounts/nightly", null, caller)).Status);

        var none = new DbDataGateway.Server.Management.GatewayManagement(configuration, dataDirectory, "gateway-1", "test");
        var refused = await none.HandleAsync("GET", IdentityAdminApi.Prefix + "/people", null, caller);
        Assert.Equal(404, refused.Status);
        Assert.Contains("serves no identity home", (string?)refused.Body["error"]);
    }

    /// <summary>An audit log held in memory, for a test that builds the management object itself.</summary>
    private sealed class ListAudit : DbDataKit.Web.Trust.IAuditLog
    {
        public List<DbDataKit.Web.Trust.AuditEntry> Entries { get; } = [];
        public void Append(DbDataKit.Web.Trust.AuditEntry entry) => Entries.Add(entry);
        public IReadOnlyList<DbDataKit.Web.Trust.AuditEntry> Read(int limit = 100) => Entries;
    }

    private static DbDataGateway.Server.Management.ManagementCaller CallerHolding(ServerRole roles)
    {
        var now = DateTimeOffset.UtcNow;
        var client = new DbDataKit.Web.Trust.TrustedTokenIssuer("console-1", "Console", [], ServerRole.Admin);
        return new DbDataGateway.Server.Management.ManagementCaller(new DbDataKit.Web.Trust.ValidatedToken(client, "ada", "Ada", false, roles, new Dictionary<string, ServerRole>(), "token-1", now, now.AddMinutes(5)));
    }

    [Fact]
    public async Task A_console_reads_where_the_home_is_and_registers_itself_there_with_its_own_token()
    {
        // what a joined console does to sign people in through this Gateway's home: read the home, then register as a client, both as the console itself
        var database = TestFolderStates.For(Path.Combine(dataDirectory, "console-client-test")).Open(DbDataKit.Identity.IdentityHomeState.Modules);
        Directory.CreateDirectory(dataDirectory);
        var home = new System.Text.Json.Nodes.JsonObject { ["issuer"] = "https://gateway.example.invalid:7820/identity", ["port"] = 7820, ["certificate_fingerprint"] = "ab12" };
        var served = new DbDataGateway.Server.Management.GatewayManagement(new ConfigurationBuilder().Build(), dataDirectory, "gateway-1", "test",
            identityAdmin: new IdentityAdminApi(database, "https://gateway.example.invalid:7820/identity/"), identityHome: () => home, audit: new ListAudit());
        var now = DateTimeOffset.UtcNow;
        var client = new DbDataKit.Web.Trust.TrustedTokenIssuer("console-1", "Console", [], ServerRole.Admin);
        DbDataGateway.Server.Management.ManagementCaller Console(ServerRole roles) =>
            new(new DbDataKit.Web.Trust.ValidatedToken(client, "console-1", "Console", true, roles, new Dictionary<string, ServerRole>(), "token-" + roles, now, now.AddMinutes(5)));

        var where = await served.HandleAsync("GET", "/api/v1/identity/home", null, Console(ServerRole.Admin));
        Assert.Equal(200, where.Status);
        Assert.Equal(7820, (int)where.Body["port"]!);
        Assert.Equal(403, (await served.HandleAsync("GET", "/api/v1/identity/home", null, Console(ServerRole.Viewer))).Status);

        var registered = await served.HandleAsync("POST", "/api/v1/identity/clients",
            "{\"name\":\"DbDataKit console\",\"redirect_uris\":[\"https://console:7800/api/identity/callback\"],\"public\":false}", Console(ServerRole.Admin));
        Assert.Equal(200, registered.Status);
        Assert.False(string.IsNullOrEmpty((string?)registered.Body["secret"]));
        Assert.Equal(403, (await served.HandleAsync("POST", "/api/v1/identity/clients", "{\"name\":\"x\",\"redirect_uris\":[\"https://x/cb\"]}", Console(ServerRole.Viewer))).Status);
    }

    [Fact]
    public async Task A_console_has_the_home_make_a_persons_token_and_asks_it_who_a_token_signs_in_as()
    {
        // the tokens of the console's MCP clients: made at the home for the client's owner, checked at the home on each use (with no secret kept at the console)
        var database = TestFolderStates.For(Path.Combine(dataDirectory, "console-token-test")).Open(DbDataKit.Identity.IdentityHomeState.Modules);
        Directory.CreateDirectory(dataDirectory);
        var served = new DbDataGateway.Server.Management.GatewayManagement(new ConfigurationBuilder().Build(), dataDirectory, "gateway-1", "test",
            identityAdmin: new IdentityAdminApi(database, "https://gateway.example.invalid:7820/identity/"), audit: new ListAudit());
        var now = DateTimeOffset.UtcNow;
        var client = new DbDataKit.Web.Trust.TrustedTokenIssuer("console-1", "Console", [], ServerRole.Admin);
        DbDataGateway.Server.Management.ManagementCaller Console(ServerRole roles) =>
            new(new DbDataKit.Web.Trust.ValidatedToken(client, "console-1", "Console", true, roles, new Dictionary<string, ServerRole>(), "token-" + roles, now, now.AddMinutes(5)));
        var ada = new IdentityUserStore(database).CreateUser("Ada Lovelace", "ada@example.invalid", emailVerified: true);
        new HomeDirectory(database).AssignApp(AssignmentSubject.User(ada.Id), HomeRecord.DefaultApp, ServerRole.Author);

        Assert.Equal(403, (await served.HandleAsync("POST", "/api/v1/identity/tokens", $"{{\"user\":\"{ada.Id}\",\"name\":\"cursor\"}}", Console(ServerRole.Viewer))).Status);
        var made = await served.HandleAsync("POST", "/api/v1/identity/tokens", $"{{\"user\":\"{ada.Id}\",\"name\":\"cursor\",\"days\":30}}", Console(ServerRole.Admin));
        Assert.Equal(200, made.Status);
        var token = (string)made.Body["token"]!;
        Assert.StartsWith(AccessTokens.TokenPrefix, token);

        var answer = await served.HandleAsync("POST", "/api/v1/identity/" + AccessTokenVerification.Path, new System.Text.Json.Nodes.JsonObject { ["token"] = token }.ToJsonString(), Console(ServerRole.Viewer));
        Assert.Equal(200, answer.Status);
        var verified = AccessTokenVerification.Read(answer.Body)!;
        Assert.Equal((ada.Id, "Ada Lovelace", (string)made.Body["id"]!, "cursor"), (verified.Identity.UserId, verified.Identity.Name, verified.TokenId, verified.TokenName));
        Assert.Contains("author", verified.Identity.Roles["app:" + HomeRecord.DefaultApp]);
        Assert.NotNull(verified.ExpiresAtUtc);

        // a wrong token, none at all, and a revoked one sign nobody in, and the answer says nothing more
        foreach (var body in new[] { "{\"token\":\"ddk_nope_nope\"}", "{}", "{\"token\":7}" })
            Assert.Equal("{\"active\":false}", (await served.HandleAsync("POST", "/api/v1/identity/" + AccessTokenVerification.Path, body, Console(ServerRole.Viewer))).Body.ToJsonString());
        Assert.Equal(204, (await served.HandleAsync("DELETE", "/api/v1/identity/tokens/" + (string)made.Body["id"]!, null, Console(ServerRole.Admin))).Status);
        Assert.Null(AccessTokenVerification.Read((await served.HandleAsync("POST", "/api/v1/identity/" + AccessTokenVerification.Path, $"{{\"token\":\"{token}\"}}", Console(ServerRole.Viewer))).Body));

        // an answer that says active and describes nobody is not the home's: refused loudly
        Assert.Throws<FormatException>(() => AccessTokenVerification.Read(new System.Text.Json.Nodes.JsonObject { ["active"] = true }));
    }

    [Fact]
    public void A_Gateway_without_https_serves_no_home()
    {
        Assert.True(GatewayModules.Has(new GatewayOptions(), GatewayModules.Identity));
        Assert.False(GatewayModules.Has(new GatewayOptions { Tls = new TlsOptions { Mode = TlsMode.None } }, GatewayModules.Identity));
    }

    [Fact]
    public async Task Attribute_mappings_are_made_listed_and_removed_through_the_management_api_by_an_administrator_only_and_every_change_is_audited()
    {
        // plan 33 UE15: a directory group gives its members an attribute value (plan 22a GP04); the admin API of the identity home, behind the management API's roles and audit
        var database = TestFolderStates.For(Path.Combine(dataDirectory, "attributes-test")).Open(DbDataKit.Identity.IdentityHomeState.Modules);
        Directory.CreateDirectory(dataDirectory);
        var audit = new ListAudit();
        var served = new DbDataGateway.Server.Management.GatewayManagement(new ConfigurationBuilder().Build(), dataDirectory, "gateway-1", "test",
            identityAdmin: new IdentityAdminApi(database, "https://identity.example.invalid/"), audit: audit);
        var admin = CallerHolding(ServerRole.Admin);
        const string Route = "/api/v1/identity/attribute-mappings";
        const string East = "{\"source\":\"entra\",\"group\":\"00000000-0000-0000-0000-00000000ea57\",\"attribute\":\"region\",\"value\":\"east\"}";

        // every role below administrator is refused, on the read and on each change, by the operation: each refused change is recorded by it, a read is not
        foreach (var roles in new[] { ServerRole.Viewer, ServerRole.Operator, ServerRole.Author, ServerRole.Approver })
        {
            Assert.Equal(403, (await served.HandleAsync("GET", Route, null, CallerHolding(roles))).Status);
            Assert.Equal(403, (await served.HandleAsync("POST", Route, East, CallerHolding(roles))).Status);
            Assert.Equal(403, (await served.HandleAsync("DELETE", Route + "/x", null, CallerHolding(roles))).Status);
        }
        Assert.Equal(8, audit.Entries.Count);
        Assert.All(audit.Entries, e => Assert.StartsWith("role: 'attribute-mapping ", e.Outcome));
        Assert.DoesNotContain(audit.Entries, e => e.Command == "attribute-mapping.list");
        audit.Entries.Clear();
        Assert.Empty((await served.HandleAsync("GET", Route, null, admin)).Body["attribute_mappings"]!.AsArray());

        // a mapping is made, the same again changes nothing, a second group gives a second value of the same attribute
        Assert.Equal(200, (await served.HandleAsync("POST", Route, East, admin)).Status);
        Assert.Equal(200, (await served.HandleAsync("POST", Route, East, admin)).Status);
        var both = await served.HandleAsync("POST", Route, East.Replace("ea57", "e57a").Replace("east", "west"), admin);
        Assert.Equal(["east", "west"], both.Body["attribute_mappings"]!.AsArray().Select(m => (string)m!["value"]!).Order().ToArray());
        Assert.Equal(2, (await served.HandleAsync("GET", Route, null, admin)).Body["attribute_mappings"]!.AsArray().Count);

        // what the form checks first, the home checks again and says in the same words; nothing is stored
        var badName = await served.HandleAsync("POST", Route, East.Replace("\"region\"", "\"Not A Name\""), admin);
        Assert.Equal(400, badName.Status);
        Assert.Contains("lower case letters, digits and underscores", (string)badName.Body["error"]!);
        Assert.Equal(400, (await served.HandleAsync("POST", Route, East.Replace("\"east\"", "\" \""), admin)).Status);
        Assert.Equal(400, (await served.HandleAsync("POST", Route, East.Replace("\"entra\"", "\"\""), admin)).Status);
        Assert.Equal(400, (await served.HandleAsync("POST", Route, "[]", admin)).Status);
        Assert.Equal(2, (await served.HandleAsync("GET", Route, null, admin)).Body["attribute_mappings"]!.AsArray().Count);

        // a mapping is removed by its id, once
        var id = (string)(await served.HandleAsync("GET", Route, null, admin)).Body["attribute_mappings"]![0]!["id"]!;
        Assert.Equal(204, (await served.HandleAsync("DELETE", Route + "/" + id, null, admin)).Status);
        Assert.Equal(404, (await served.HandleAsync("DELETE", Route + "/" + id, null, admin)).Status);
        Assert.Single((await served.HandleAsync("GET", Route, null, admin)).Body["attribute_mappings"]!.AsArray());

        // each change is one entry the operation writes, with who made it, the attribute or the mapping's id as its target and nothing else of the input; a failure as a failure, a read not at all
        Assert.All(audit.Entries, e => Assert.Equal("ada", e.UserId));
        Assert.Equal(3, audit.Entries.Count(e => e.Command == "attribute-mapping.add" && e.Target == "region" && e.Outcome == "ok"));
        Assert.Equal(3, audit.Entries.Count(e => e.Command == "attribute-mapping.add" && e.Outcome.StartsWith("failed: ", StringComparison.Ordinal)));
        Assert.Contains(audit.Entries, e => e.Command == "attribute-mapping.remove" && e.Target == id && e.Outcome == "ok");
        Assert.Contains(audit.Entries, e => e.Command == "attribute-mapping.remove" && e.Target == id && e.Outcome == "failed: There is no such attribute mapping.");
        Assert.DoesNotContain(audit.Entries, e => e.Command.Contains("list", StringComparison.Ordinal) || e.Outcome.Contains("east", StringComparison.Ordinal));
        Assert.Equal(8, audit.Entries.Count);   // three adds, three failed adds, two removes (a body that is no JSON object is refused before the home is asked)
    }
}
