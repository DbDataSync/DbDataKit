using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace DbDataKit.Server.Tests;

/// <summary>
/// A machine's join to a console on another machine: an administrator makes one single-use token for the machine's services, the host spends it over
/// TLS pinned to the suite's root, and then asks, with the suite certificate the join gave it, for a join token for each service the token named. A token that
/// is reused, names other services or has ended is refused, and the refusal names why. The console's own state, on the run's test engine.
/// </summary>
public sealed class ConsoleHostsTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-hosts-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication app = null!;
    private HttpClient http = null!;
    private Uri console = null!;
    private string fingerprint = null!;

    public async ValueTask InitializeAsync()
    {
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0"), PublicUrl: new Uri("https://console.example.com:7800")),
            ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
        await app.StartAsync();
        // a machine joins at the console's listener for peers, pinned to the suite's root
        console = new UriBuilder(app.Urls.First()) { Port = app.Services.GetRequiredService<ConsolePeersListener>().Port }.Uri;
        fingerprint = (await app.Services.GetRequiredService<ConsoleSuiteTrust>().StatusAsync(TestContext.Current.CancellationToken)).Root;
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = console };
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        TestFolders.Delete(directory);
    }

    private ConsoleHosts Hosts => app.Services.GetRequiredService<ConsoleHosts>();

    private async Task<JsonNode> MakeAsync(string services, string machine)
    {
        var user = TestPeople.Create(app.Services, "Ada", ConsoleRole.Admin);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/join-tokens")
        {
            Content = new StringContent($$"""{"product":"host","services":{{services}},"machine":"{{machine}}","url":"https://console.example.com:7800"}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={TestPeople.Session(app.Services, user)}");
        using var made = await http.SendAsync(request);
        var text = await made.Content.ReadAsStringAsync();
        Assert.True(made.StatusCode == HttpStatusCode.OK, $"{made.StatusCode}: {text}");
        Assert.Equal("no-store", made.Headers.CacheControl?.ToString());
        return JsonNode.Parse(text)!;
    }

    private static async Task<HostJoinException> RefusedAsync(Func<Task> call)
    {
        var refused = await Assert.ThrowsAsync<HostJoinException>(call);
        Assert.True(refused.Refused, refused.Message);
        return refused;
    }

    [Fact]
    public async Task A_host_that_names_no_service_joins_and_is_told_what_the_token_names()
    {
        var made = await MakeAsync("""["runner:eu"]""", "runner-2.example.com");
        using var suiteKey = DbDataKit.Trust.SuiteCredential.NewKey();
        var joined = await HostJoinClient.JoinAsync(console, fingerprint, (string)made["token"]!, "runner-2.example.com", ConsoleSigningKey.Generate(), [],
            TestContext.Current.CancellationToken, certificateRequest: DbDataKit.Trust.SuiteCredential.Request(suiteKey));
        var grant = Assert.Single(joined.Grants);
        Assert.Equal(("runner", "eu"), (grant.Service, grant.Group));
    }

    [Fact]
    public async Task A_machine_joins_once_with_its_token_and_then_gets_a_token_for_each_service_the_token_names_and_no_other()
    {
        var made = await MakeAsync("""["runner:eu","gateway"]""", "runner-1.example.com");
        var token = (string)made["token"]!;
        Assert.Equal($"sudo dbdatakit join --console https://console.example.com:{console.Port} --token {token} --suite-root {Thumbprints.Format(fingerprint)} --machine runner-1.example.com", (string)made["command"]!);
        Assert.Equal("runner-1.example.com", (string)made["machine"]!);
        Assert.NotNull(JoinTokenText.Normalize(token));
        Assert.Equal(["runner:eu", "gateway"], made["services"]!.AsArray().Select(s => (string)s!));
        Assert.Equal("host", (string)made["product"]!);

        var key = ConsoleSigningKey.Generate();
        var ct = TestContext.Current.CancellationToken;
        using var suiteKey = DbDataKit.Trust.SuiteCredential.NewKey();
        var joined = await HostJoinClient.JoinAsync(console, fingerprint, token, "runner-1.example.com", key, [new("runner", "eu"), new("gateway", null)], ct,
            certificateRequest: DbDataKit.Trust.SuiteCredential.Request(suiteKey));
        Assert.Equal("runner-1.example.com", joined.Machine);
        // the host is issued its suite certificate at the join, under the suite's root
        Assert.NotNull(joined.Suite);
        using (var issued = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(Convert.FromBase64String(joined.Suite!.Certificate)))
            Assert.Equal(DbDataKit.Trust.SuiteKinds.Host, DbDataKit.Trust.SuiteCertificates.NameOf(issued)!.Kind);
        Assert.Equal(["gateway", "runner"], joined.Grants.Select(g => g.Service).Order());
        Assert.Equal("runner-1.example.com", Assert.Single(Hosts.List()).Machine);
        var host = new DbDataKit.Trust.SuiteTrustFolder(Path.Combine(directory, "host-trust"), new PairableServer.MemoryKeys());
        await host.KeepIssuedAsync(suiteKey, joined.Suite!, "from the join", console, ct);

        // the token works once: the same command again is refused, naming why
        var again = await RefusedAsync(() => HostJoinClient.JoinAsync(console, fingerprint, token, "runner-1.example.com", key, [new("runner", "eu")], ct, certificateRequest: NewRequest()));
        Assert.Contains("already used", again.Message);

        // a service the token named gets a token for its scope, made by the person who made the machine's
        var runner = await HostJoinClient.TokenAsync(console, host, "runner", "eu", null, ct);
        Assert.False(runner.Listed);
        var record = app.Services.GetRequiredService<ConsoleJoins>().Tokens.All().Single(t => t.Verifier == JoinTokenText.VerifierFor(runner.Token));
        Assert.Equal(("runner", "eu", "runner-1.example.com (host service)"), (record.Product, record.Group, record.MadeByName));
        Assert.True(record.ExpiresAt <= DateTimeOffset.UtcNow + ConsoleHosts.ServiceTokenLifetime);

        // a service the console lists gets no token at the address it joined from; at another address (a further instance of its group, or one whose
        // machine moved) it gets one, so it joins from there
        const string listedId = "runner-eu-0001";
        app.Services.GetRequiredService<InstanceRegistry>().Add(new JoinedServer(listedId, "runner-1", "runner", new Uri("https://runner-1.example.com:7840"), "", [], ServerRole.Admin, "eu", "test", "test", DateTimeOffset.UtcNow) { TrustDomain = DbDataKit.Trust.LocalSuiteIssuer.TestDomain });
        Assert.True((await HostJoinClient.TokenAsync(console, host, "runner", "eu", listedId, ct, address: "https://runner-1.example.com:7840")).Listed);
        Assert.True((await HostJoinClient.TokenAsync(console, host, "runner", "eu", listedId, ct)).Listed);
        var moved = await HostJoinClient.TokenAsync(console, host, "runner", "eu", listedId, ct, address: "https://runner-2.example.com:7840");
        Assert.False(moved.Listed);
        Assert.NotNull(JoinTokenText.Normalize(moved.Token));

        // one it did not name, or a Runner of another group, gets none, and the refusal names the services the token named
        var workspace = await RefusedAsync(() => HostJoinClient.TokenAsync(console, host, "workspace", null, null, ct));
        Assert.Contains("the workspace is not among the services the token names (runner (group eu), gateway)", workspace.Message);
        var main = await RefusedAsync(() => HostJoinClient.TokenAsync(console, host, "runner", null, null, ct));
        Assert.Contains("the runner is in the group main, and the token names the group eu", main.Message);

        // a machine with no suite certificate sends nothing, and the machine that joined is refused once it is forgotten
        var none = new DbDataKit.Trust.SuiteTrustFolder(Path.Combine(directory, "no-trust"), new PairableServer.MemoryKeys());
        Assert.Contains("holds no suite certificate", (await Assert.ThrowsAsync<HostJoinException>(() => HostJoinClient.TokenAsync(console, none, "runner", "eu", null, ct))).Message);
        Assert.NotNull(await Hosts.ForgetAsync("runner-1.example.com", "ada", "person", ct));
        var forgotten = await RefusedAsync(() => HostJoinClient.TokenAsync(console, host, "runner", "eu", null, ct));
        Assert.Contains("does not know this machine", forgotten.Message);

        var audit = app.Services.GetRequiredService<AuditLog>();
        Assert.Contains(audit.Read(new AuditQuery(Verb: ConsoleHosts.JoinVerb)), r => r.Entry.Outcome == AuditEvent.Ok);
        Assert.Contains(audit.Read(new AuditQuery(Verb: ConsoleHosts.JoinVerb)), r => r.Entry.Outcome == AuditEvent.Refused);
        Assert.Contains(audit.Read(new AuditQuery(Verb: ConsoleHosts.ForgetVerb)), r => r.Entry.Outcome == AuditEvent.Ok);
    }

    [Fact]
    public async Task A_machine_that_only_holds_a_vault_node_joins_with_a_token_that_names_no_service_and_gets_its_certificate_and_no_service_token()
    {
        var made = await MakeAsync("[]", "vault-1.example.com");
        Assert.Empty(made["services"]!.AsArray());
        var ct = TestContext.Current.CancellationToken;
        using var suiteKey = DbDataKit.Trust.SuiteCredential.NewKey();
        var joined = await HostJoinClient.JoinAsync(console, fingerprint, (string)made["token"]!, "vault-1.example.com", ConsoleSigningKey.Generate(), [], ct,
            certificateRequest: DbDataKit.Trust.SuiteCredential.Request(suiteKey));
        Assert.Empty(joined.Grants);
        Assert.NotNull(joined.Suite);
        Assert.Equal("vault-1.example.com", Assert.Single(Hosts.List()).Machine);
        var host = new DbDataKit.Trust.SuiteTrustFolder(Path.Combine(directory, "vault-trust"), new PairableServer.MemoryKeys());
        await host.KeepIssuedAsync(suiteKey, joined.Suite!, "from the join", console, ct);
        var runner = await RefusedAsync(() => HostJoinClient.TokenAsync(console, host, "runner", null, null, ct));
        Assert.Contains("the runner is not among the services the token names", runner.Message);

        // its vault node's certificate: refused while the policy places no node on the machine, issued once a zone names it
        var keeper = new DbDataKit.Trust.SuiteTrustKeeper(host, () => console);
        var node = DbDataKit.Trust.SuiteName.Of(DbDataKit.Trust.LocalSuiteIssuer.TestDomain, DbDataKit.Trust.SuiteKinds.Vault, "work", "vault-1.example.com");
        using (var key = DbDataKit.Trust.SuiteCredential.NewKey())
        {
            var unplaced = await Assert.ThrowsAsync<DbDataKit.Trust.SuiteTrustException>(() => keeper.VaultCertificateAsync(key, node, ct));
            Assert.Contains("the trust policy places no zone's OpenBao node on the machine vault-1.example.com", unplaced.Message);
        }
        Assert.Contains("places no zone's OpenBao node on the machine vault-1.example.com",
            (await Assert.ThrowsAsync<DbDataKit.Trust.SuiteTrustException>(() => keeper.VaultAuditSettingsAsync(ct))).Message);
        var trust = app.Services.GetRequiredService<ConsoleSuiteTrust>();
        Assert.Null(trust.SavePolicy("""
            schema: trust-policy/1
            zones:
              - name: work
                groups: [runner/eu]
                secrets: [db/*]
                vault:
                  nodes:
                    - machine: vault-1.example.com
                    - machine: vault-2.example.com
                      voter: false
            rules:
              - caller: runner/eu
                read_secrets: [db/*]
            """));
        await trust.PublishAsync(null, ct);
        using (var key = DbDataKit.Trust.SuiteCredential.NewKey())
        using (var chain = await keeper.VaultCertificateAsync(key, node, ct))
        {
            Assert.Equal(node, DbDataKit.Trust.SuiteCertificates.NameOf(chain.Certificate));
            Assert.Equal(["vault-1.example.com"], DbDataKit.Trust.SuiteCertificates.AddressesOf(chain.Certificate));
            Assert.True(System.Security.Cryptography.X509Certificates.ECDsaCertificateExtensions.GetECDsaPublicKey(chain.Certificate)!.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(key.ExportSubjectPublicKeyInfo()));
        }

        // the audit log's settings an administrator saved: given to the host of a machine that holds a node, and to it alone
        app.Services.GetRequiredService<ConsoleVaultAudit>().Save(new DbDataKit.Trust.VaultAuditSettings(90, "tls://logs.example.com:6514"),
            new DbDataKit.Config.Git.GitAuthor("Ada", "ada@example.com"));
        Assert.Equal(new DbDataKit.Trust.VaultAuditSettings(90, "tls://logs.example.com:6514"), await keeper.VaultAuditSettingsAsync(ct));

        // the zone's reconciler on the same machine: its certificate, with which the host fetches the zone's part of the policy and no other
        var reconcilerName = DbDataKit.Trust.SuiteName.Of(DbDataKit.Trust.LocalSuiteIssuer.TestDomain, DbDataKit.Trust.SuiteKinds.Reconciler, "work", "vault-1.example.com");
        var reconcilerKey = DbDataKit.Trust.SuiteCredential.NewKey();
        using (var chain = await keeper.VaultCertificateAsync(reconcilerKey, reconcilerName, ct))
        using (var reconciler = new DbDataKit.Trust.SuiteCredential(reconcilerKey, chain.Certificate, chain.Issuing, chain.Root))
        {
            Assert.Equal(reconcilerName, reconciler.Name);
            var part = await keeper.ZonePartAsync(reconciler, ct);
            Assert.Equal("reconciler/work", part.For);
            Assert.Equal(["work"], part.Policy.Zones.Select(z => z.Name));
            Assert.Equal(["runner/eu"], part.Policy.Rules.Select(r => r.Caller.ToString()));
        }

        // the zone's seal key: the signer makes it for the first node's host, sealed for the request's key
        using var firstRequest = DbDataKit.Trust.VaultSealKey.NewRequestKey();
        var made1 = await keeper.SealKeyAsync(new DbDataKit.Trust.VaultSealRequest("work", "vault-1.example.com",
            Convert.ToBase64String(firstRequest.ExportSubjectPublicKeyInfo())), ct);
        var sealKey = DbDataKit.Trust.VaultSealKey.Unwrap(made1.Wrapped!, firstRequest, "work");
        var other = (await Assert.ThrowsAsync<DbDataKit.Trust.SuiteTrustException>(() =>
            keeper.SealKeyAsync(new DbDataKit.Trust.VaultSealRequest("eu", "vault-1.example.com", "key"), ct))).Message;
        Assert.Contains("the policy places the node of the zone 'work' on vault-1.example.com", other);

        // the second node's host waits for a host of the cluster, which gives it the key through the console
        var second = await JoinVaultAsync("vault-2.example.com", ct);
        var secondKeeper = new DbDataKit.Trust.SuiteTrustKeeper(second, () => console);
        using var secondRequest = DbDataKit.Trust.VaultSealKey.NewRequestKey();
        var asked = new DbDataKit.Trust.VaultSealRequest("work", "vault-2.example.com", Convert.ToBase64String(secondRequest.ExportSubjectPublicKeyInfo()));
        Assert.True((await secondKeeper.SealKeyAsync(asked, ct)).Waiting);
        Assert.Empty((await secondKeeper.SealWaitingAsync("work", ct)).Asked);
        var waiting = Assert.Single((await keeper.SealWaitingAsync("work", ct)).Asked);
        Assert.Equal(asked.Text(), waiting.Request);
        using (var recipient = DbDataKit.Trust.VaultSealKey.ReadRequest(asked.Key))
            await keeper.GiveSealKeyAsync(new DbDataKit.Trust.SealGiven(waiting.Id, DbDataKit.Trust.VaultSealKey.Wrap(sealKey, "work", recipient)), ct);
        var given = await secondKeeper.SealKeyAsync(asked, ct);
        Assert.Equal(sealKey, DbDataKit.Trust.VaultSealKey.Unwrap(given.Wrapped!, secondRequest, "work"));

        // the first node's host says the cluster is set up; the second node's cannot
        const string cluster = "c808c508-ed91-89e5-64f5-1211abd91324";
        Assert.Contains("places no first node of the zone 'work'", (await Assert.ThrowsAsync<DbDataKit.Trust.SuiteTrustException>(() => secondKeeper.SealSetUpAsync("work", cluster, ct))).Message);
        // either host asks whether the cluster is set up: no until the first node's host says it is, about its own zone only
        Assert.False((await secondKeeper.SealStateAsync("work", ct)).SetUp);
        Assert.Contains("it asked about 'eu'", (await Assert.ThrowsAsync<DbDataKit.Trust.SuiteTrustException>(() => secondKeeper.SealStateAsync("eu", ct))).Message);
        await keeper.SealSetUpAsync("work", cluster, ct);
        // both get the id of the cluster the first node's host set up
        Assert.Equal(new DbDataKit.Trust.SealState(true, cluster), await secondKeeper.SealStateAsync("work", ct));
        Assert.Equal(new DbDataKit.Trust.SealState(true, cluster), await keeper.SealStateAsync("work", ct));
    }

    private async Task<DbDataKit.Trust.SuiteTrustFolder> JoinVaultAsync(string machine, CancellationToken ct)
    {
        var made = await MakeAsync("[]", machine);
        using var suiteKey = DbDataKit.Trust.SuiteCredential.NewKey();
        var joined = await HostJoinClient.JoinAsync(console, fingerprint, (string)made["token"]!, machine, ConsoleSigningKey.Generate(), [], ct,
            certificateRequest: DbDataKit.Trust.SuiteCredential.Request(suiteKey));
        var host = new DbDataKit.Trust.SuiteTrustFolder(Path.Combine(directory, machine + "-trust"), new PairableServer.MemoryKeys());
        await host.KeepIssuedAsync(suiteKey, joined.Suite!, "from the join", console, ct);
        return host;
    }

    [Fact]
    public async Task A_machine_that_runs_a_service_its_token_does_not_name_is_refused_and_the_token_still_works_for_the_services_it_names()
    {
        var token = (string)(await MakeAsync("""["runner"]""", "m1.example.com"))["token"]!;
        var key = ConsoleSigningKey.Generate();
        var ct = TestContext.Current.CancellationToken;
        var refused = await RefusedAsync(() => HostJoinClient.JoinAsync(console, fingerprint, token, "m1.example.com", key, [new("runner", null), new("workspace", null)], ct, certificateRequest: NewRequest()));
        Assert.Contains("the workspace is not among the services the token names (runner)", refused.Message);
        Assert.Empty(Hosts.List());
        var joined = await HostJoinClient.JoinAsync(console, fingerprint, token, "m1.example.com", key, [new("runner", null)], ct, certificateRequest: NewRequest());
        Assert.Equal("runner", Assert.Single(joined.Grants).Service);
    }

    [Fact]
    public async Task A_machine_joins_only_as_the_machine_its_token_names_and_not_while_the_machine_holds_a_certificate()
    {
        var ct = TestContext.Current.CancellationToken;
        // a token made for runner-1 that the host spends as runner-2 is refused, naming both, and still works for runner-1
        var token = (string)(await MakeAsync("""["runner"]""", "runner-1.example.com"))["token"]!;
        var other = await RefusedAsync(() => HostJoinClient.JoinAsync(console, fingerprint, token, "runner-2.example.com", ConsoleSigningKey.Generate(), [new("runner", null)], ct, certificateRequest: NewRequest()));
        Assert.Contains("The join token was made for the machine runner-1.example.com, and this host joins as runner-2.example.com", other.Message);
        Assert.Empty(Hosts.List());
        // a host that states the machine in another letter case joins under the token's name, which its certificate carries
        var joined = await HostJoinClient.JoinAsync(console, fingerprint, token, "RUNNER-1.example.com", ConsoleSigningKey.Generate(), [new("runner", null)], ct, certificateRequest: NewRequest());
        Assert.Equal("runner-1.example.com", joined.Machine);
        using (var issued = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(Convert.FromBase64String(joined.Suite!.Certificate)))
            Assert.Equal(["runner-1.example.com"], DbDataKit.Trust.SuiteCertificates.AddressesOf(issued));

        // a second join as a machine that holds a certificate is refused by the signer, and records nothing
        var second = (string)(await MakeAsync("""["runner"]""", "runner-1.example.com"))["token"]!;
        var held = await RefusedAsync(() => HostJoinClient.JoinAsync(console, fingerprint, second, "runner-1.example.com", ConsoleSigningKey.Generate(), [new("runner", null)], ct, certificateRequest: NewRequest()));
        Assert.Contains("the machine runner-1.example.com holds a host's certificate already", held.Message);
        var first = Assert.Single(Hosts.List());
        // forgetting the machine revokes its certificate, and a new token joins it again under a new id
        Assert.NotNull(await Hosts.ForgetAsync("runner-1.example.com", "ada", "person", ct));
        var third = (string)(await MakeAsync("""["runner"]""", "runner-1.example.com"))["token"]!;
        await HostJoinClient.JoinAsync(console, fingerprint, third, "runner-1.example.com", ConsoleSigningKey.Generate(), [new("runner", null)], ct, certificateRequest: NewRequest());
        Assert.NotEqual(first.Id, Assert.Single(Hosts.List()).Id);
    }

    [Fact]
    public async Task The_host_of_the_console_s_machine_that_lost_its_certificate_is_refused_until_the_machine_is_forgotten_which_revokes_only_its_certificate()
    {
        var ct = TestContext.Current.CancellationToken;
        var trust = app.Services.GetRequiredService<ConsoleSuiteTrust>();
        // the host of the console's machine joins with a token for the machine that names no service, as it does by itself
        var joined = await HostJoinClient.JoinAsync(console, fingerprint, (string)(await MakeAsync("[]", "console.example.com"))["token"]!, "console.example.com",
            ConsoleSigningKey.Generate(), [], ct, certificateRequest: NewRequest());
        string serial;
        using (var issued = System.Security.Cryptography.X509Certificates.X509CertificateLoader.LoadCertificate(Convert.FromBase64String(joined.Suite!.Certificate)))
            serial = issued.SerialNumber;
        var before = trust.IssuedList().Select(c => c.Serial).ToHashSet();
        Assert.Contains(serial, before);

        // it lost its certificate and joins again with a new token: refused, the token spent, and the message says what to do
        var token = (string)(await MakeAsync("[]", "console.example.com"))["token"]!;
        var refused = await RefusedAsync(() => HostJoinClient.JoinAsync(console, fingerprint, token, "console.example.com", ConsoleSigningKey.Generate(), [], ct, certificateRequest: NewRequest()));
        Assert.Contains("forget the machine first (sudo dbdatakit host forget console.example.com on the console's machine), which revokes it", refused.Message);
        Assert.Contains("The token is spent: forget the machine, then make a new command and run it.", refused.Message);
        Assert.Contains("already used", (await RefusedAsync(() => HostJoinClient.JoinAsync(console, fingerprint, token, "console.example.com", ConsoleSigningKey.Generate(), [], ct,
            certificateRequest: NewRequest()))).Message);

        // forgetting the machine revokes the host's certificate and no other: the console's own and every service's stand
        Assert.NotNull(await Hosts.ForgetAsync("console.example.com", "ada", "command", ct));
        var after = trust.IssuedList().Select(c => c.Serial).ToHashSet();
        before.Remove(serial);
        Assert.Equal(before.Order(), after.Order());
        Assert.Contains(trust.RevokedList(), r => r.Serial == serial);
        // the host's next try joins with a new token
        var rejoined = await HostJoinClient.JoinAsync(console, fingerprint, (string)(await MakeAsync("[]", "console.example.com"))["token"]!, "console.example.com",
            ConsoleSigningKey.Generate(), [], ct, certificateRequest: NewRequest());
        Assert.Equal("console.example.com", rejoined.Machine);
    }

    [Fact]
    public async Task A_machine_s_token_needs_its_machine_and_one_made_before_tokens_named_it_is_refused()
    {
        var ct = TestContext.Current.CancellationToken;
        var user = TestPeople.Create(app.Services, "Ada", ConsoleRole.Admin);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/join-tokens")
        {
            Content = new StringContent("""{"product":"host","services":["runner"],"url":"https://console.example.com:7800"}""", Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={TestPeople.Session(app.Services, user)}");
        using (var unnamed = await http.SendAsync(request, ct))
            Assert.Contains("Name the machine the token joins", await unnamed.Content.ReadAsStringAsync(ct));

        // a token whose record names no machine, as one made before tokens named it: the join is refused, saying a new command is needed
        var token = (string)(await MakeAsync("""["runner"]""", "m1.example.com"))["token"]!;
        var state = app.Services.GetRequiredService<StateDatabase>();
        state.Retry(() =>
        {
            using var connection = state.OpenConnection();
            using var cmd = state.Command(HostsModule.Name, connection, "UPDATE {table:host_token} SET machine = NULL;");
            cmd.ExecuteNonQuery();
        });
        var old = await RefusedAsync(() => HostJoinClient.JoinAsync(console, fingerprint, token, "m1.example.com", ConsoleSigningKey.Generate(), [new("runner", null)], ct, certificateRequest: NewRequest()));
        Assert.Contains("The join token names no machine", old.Message);
        Assert.Empty(Hosts.List());
    }

    [Fact]
    public async Task A_join_pinned_to_another_suite_root_sends_nothing_and_says_so()
    {
        var token = (string)(await MakeAsync("""["gateway"]""", "m1.example.com"))["token"]!;
        var other = new string('a', 64);
        var wrong = await Assert.ThrowsAsync<HostJoinException>(() =>
            HostJoinClient.JoinAsync(console, other, token, "m1.example.com", ConsoleSigningKey.Generate(), [new("gateway", null)], TestContext.Current.CancellationToken, certificateRequest: NewRequest()));
        Assert.False(wrong.Refused);
        Assert.Contains($"gave the suite's root {Thumbprints.Format(fingerprint)}, which is not the root the command named ({Thumbprints.Format(other)})", wrong.Message);
        // the token was not spent: the right root joins with it
        await HostJoinClient.JoinAsync(console, fingerprint, token, "m1.example.com", ConsoleSigningKey.Generate(), [new("gateway", null)], TestContext.Current.CancellationToken, certificateRequest: NewRequest());
    }

    [Fact]
    public async Task An_expired_token_and_a_single_server_s_token_are_refused_naming_why()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-19T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var state = app.Services.GetRequiredService<StateDatabase>();
        using var issuer = new DbDataKit.Trust.LocalSuiteIssuer();
        var joins = new ConsoleJoins(state, clock: clock, suite: issuer);
        var hosts = new ConsoleHosts(state, joins, clock: clock);
        var minted = await hosts.MintAsync("m1.example.com", [new HostGrant("runner", null, ["admin"])], "ada", "Ada", TimeSpan.FromMinutes(15));
        clock.Advance(TimeSpan.FromMinutes(16));
        var suite = app.Services.GetRequiredService<ConsoleSuiteTrust>();
        var expired = await hosts.JoinAsync(Request(minted.Token, ["runner"]), suite, "console-1", "console", TestContext.Current.CancellationToken);
        Assert.Equal(403, expired.Status);
        Assert.Contains("The join token expired at 2026-12-19 10:15:00Z", expired.Told);

        var server = await joins.MintAsync(new JoinScope("runner", ServerRole.Admin), "ada", "Ada");
        var single = await hosts.JoinAsync(Request(server.Token, ["runner"]), suite, "console-1", "console", TestContext.Current.CancellationToken);
        Assert.Equal(403, single.Status);
        Assert.Contains("made for a runner, not for a machine's services", single.Told);

        // a machine that only holds a vault node names no service
        Assert.Empty(ConsoleHosts.Check([]));
        Assert.Contains("joins no group", Assert.Throws<ArgumentException>(() => ConsoleHosts.Check([new HostGrant("workspace", "eu", ["admin"])])).Message);
    }

    private static byte[] NewRequest()
    {
        using var key = DbDataKit.Trust.SuiteCredential.NewKey();
        return DbDataKit.Trust.SuiteCredential.Request(key);
    }

    // a machine's join made with the token, as the host's program makes it, pinned to the suite's root unless another is given
    private HostJoinRequest Request(string token, string[] services, string? pinned = null)
    {
        var tokenKey = JoinTokenText.KeyFor(token)!;
        var unsigned = new HostJoinRequest(Base64Url.Encode(tokenKey.PublicKey), null, "m1.example.com", Base64Url.Encode(ConsoleSigningKey.Generate().PublicKey),
            [.. services.Select(s => new HostJoinService(s, null))], Convert.ToBase64String(NewRequest()));
        return unsigned with { Proof = Base64Url.Encode(tokenKey.Sign(HostJoinProof.Join(pinned ?? fingerprint, unsigned))) };
    }
}
