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
/// TLS pinned to the console's certificate, and then asks, signed with its own key, for a join token for each service the token named. A token that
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
        console = new Uri(app.Urls.First());
        fingerprint = PairingProof.CertificateFingerprint(ConsoleHost.Certificate(directory));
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

    private async Task<JsonNode> MakeAsync(string services)
    {
        var user = TestPeople.Create(app.Services, "Ada", ConsoleRole.Admin);
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/join-tokens")
        {
            Content = new StringContent($$"""{"product":"host","services":{{services}},"url":"https://console.example.com:7800"}""", Encoding.UTF8, "application/json"),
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
    public async Task A_machine_joins_once_with_its_token_and_then_gets_a_token_for_each_service_the_token_names_and_no_other()
    {
        var made = await MakeAsync("""["runner:eu","gateway"]""");
        var token = (string)made["token"]!;
        Assert.Equal($"sudo dbdatakit join --console https://console.example.com:7800 --token {token} --console-thumbprint {Thumbprints.Format(fingerprint)}", (string)made["command"]!);
        Assert.NotNull(JoinTokenText.Normalize(token));
        Assert.Equal(["runner:eu", "gateway"], made["services"]!.AsArray().Select(s => (string)s!));
        Assert.Equal("host", (string)made["product"]!);

        var key = ConsoleSigningKey.Generate();
        var ct = TestContext.Current.CancellationToken;
        var joined = await HostJoinClient.JoinAsync(console, fingerprint, token, "runner-1.example.com", key, [new("runner", "eu"), new("gateway", null)], ct);
        Assert.Equal("runner-1.example.com", joined.Machine);
        Assert.Equal(["gateway", "runner"], joined.Grants.Select(g => g.Service).Order());
        Assert.Equal("runner-1.example.com", Assert.Single(Hosts.List()).Machine);

        // the token works once: the same command again is refused, naming why
        var again = await RefusedAsync(() => HostJoinClient.JoinAsync(console, fingerprint, token, "runner-1.example.com", key, [new("runner", "eu")], ct));
        Assert.Contains("already used", again.Message);

        // a service the token named gets a token for its scope, made by the person who made the machine's
        var runner = await HostJoinClient.TokenAsync(console, fingerprint, key, "runner", "eu", null, ct);
        Assert.False(runner.Listed);
        var record = app.Services.GetRequiredService<ConsoleJoins>().Tokens.All().Single(t => t.Verifier == JoinTokenText.VerifierFor(runner.Token));
        Assert.Equal(("runner", "eu", "runner-1.example.com (host service)"), (record.Product, record.Group, record.MadeByName));
        Assert.True(record.ExpiresAt <= DateTimeOffset.UtcNow + ConsoleHosts.ServiceTokenLifetime);

        // one it did not name, or a Runner of another group, gets none, and the refusal names the services the token named
        var workspace = await RefusedAsync(() => HostJoinClient.TokenAsync(console, fingerprint, key, "workspace", null, null, ct));
        Assert.Contains("the workspace is not among the services the token names (runner (group eu), gateway)", workspace.Message);
        var main = await RefusedAsync(() => HostJoinClient.TokenAsync(console, fingerprint, key, "runner", null, null, ct));
        Assert.Contains("the runner is in the group main, and the token names the group eu", main.Message);

        // a key the console does not know is refused, and so is the machine once it is forgotten
        await RefusedAsync(() => HostJoinClient.TokenAsync(console, fingerprint, ConsoleSigningKey.Generate(), "runner", "eu", null, ct));
        Assert.NotNull(Hosts.Forget("runner-1.example.com", "ada", "person"));
        var forgotten = await RefusedAsync(() => HostJoinClient.TokenAsync(console, fingerprint, key, "runner", "eu", null, ct));
        Assert.Contains("does not know this machine", forgotten.Message);

        var audit = app.Services.GetRequiredService<AuditLog>();
        Assert.Contains(audit.Read(new AuditQuery(Verb: ConsoleHosts.JoinVerb)), r => r.Entry.Outcome == AuditEvent.Ok);
        Assert.Contains(audit.Read(new AuditQuery(Verb: ConsoleHosts.JoinVerb)), r => r.Entry.Outcome == AuditEvent.Refused);
        Assert.Contains(audit.Read(new AuditQuery(Verb: ConsoleHosts.ForgetVerb)), r => r.Entry.Outcome == AuditEvent.Ok);
    }

    [Fact]
    public async Task A_machine_that_runs_a_service_its_token_does_not_name_is_refused_and_the_token_still_works_for_the_services_it_names()
    {
        var token = (string)(await MakeAsync("""["runner"]"""))["token"]!;
        var key = ConsoleSigningKey.Generate();
        var ct = TestContext.Current.CancellationToken;
        var refused = await RefusedAsync(() => HostJoinClient.JoinAsync(console, fingerprint, token, "m1.example.com", key, [new("runner", null), new("workspace", null)], ct));
        Assert.Contains("the workspace is not among the services the token names (runner)", refused.Message);
        Assert.Empty(Hosts.List());
        var joined = await HostJoinClient.JoinAsync(console, fingerprint, token, "m1.example.com", key, [new("runner", null)], ct);
        Assert.Equal("runner", Assert.Single(joined.Grants).Service);
    }

    [Fact]
    public async Task A_join_pinned_to_another_certificate_sends_nothing_and_says_so()
    {
        var token = (string)(await MakeAsync("""["gateway"]"""))["token"]!;
        var other = new string('a', 64);
        var wrong = await Assert.ThrowsAsync<HostJoinException>(() =>
            HostJoinClient.JoinAsync(console, other, token, "m1.example.com", ConsoleSigningKey.Generate(), [new("gateway", null)], TestContext.Current.CancellationToken));
        Assert.False(wrong.Refused);
        Assert.Contains($"not {Thumbprints.Format(other)}", wrong.Message);
        // the token was not spent: the right certificate joins with it
        await HostJoinClient.JoinAsync(console, fingerprint, token, "m1.example.com", ConsoleSigningKey.Generate(), [new("gateway", null)], TestContext.Current.CancellationToken);
    }

    [Fact]
    public void An_expired_token_and_a_single_server_s_token_are_refused_naming_why()
    {
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-19T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        var state = app.Services.GetRequiredService<StateDatabase>();
        var joins = new ConsoleJoins(state, clock: clock);
        var hosts = new ConsoleHosts(state, joins, clock: clock);
        var minted = hosts.Mint([new HostGrant("runner", null, ["admin"])], "ada", "Ada", TimeSpan.FromMinutes(15));
        clock.Advance(TimeSpan.FromMinutes(16));
        var expired = hosts.Join(Request(minted.Token, ["runner"]), fingerprint, "console-1", "console");
        Assert.Equal(403, expired.Status);
        Assert.Contains("The join token expired at 2026-12-19 10:15:00Z", expired.Told);

        var server = joins.Mint(new JoinScope("runner", ServerRole.Admin), "ada", "Ada");
        var single = hosts.Join(Request(server.Token, ["runner"]), fingerprint, "console-1", "console");
        Assert.Equal(403, single.Status);
        Assert.Contains("made for a runner, not for a machine's services", single.Told);

        var noServices = Assert.Throws<ArgumentException>(() => ConsoleHosts.Check([]));
        Assert.Contains("gateway, runner or workspace", noServices.Message);
        Assert.Contains("joins no group", Assert.Throws<ArgumentException>(() => ConsoleHosts.Check([new HostGrant("workspace", "eu", ["admin"])])).Message);
    }

    [Fact]
    public void A_join_pinned_to_the_certificate_the_front_of_the_consoles_machine_serves_is_accepted_when_the_front_serves_it()
    {
        var state = app.Services.GetRequiredService<StateDatabase>();
        var hosts = new ConsoleHosts(state, new ConsoleJoins(state));
        var front = new string('f', 64);
        var minted = hosts.Mint([new HostGrant("runner", null, ["admin"])], "ada", "Ada", TimeSpan.FromMinutes(15));
        var request = Request(minted.Token, ["runner"], front);

        // a console without that front does not take a proof made over another certificate, and the token stays unspent
        Assert.Equal(403, hosts.Join(request, fingerprint, "console-1", "console").Status);
        Assert.Equal(403, hosts.Join(request, fingerprint, "console-1", "console", [new string('e', 64)]).Status);
        var joined = hosts.Join(request, fingerprint, "console-1", "console", [front]);
        Assert.True(joined.Status == 200, joined.Told);
    }

    [Fact]
    public void A_pair_command_for_an_address_the_front_serves_names_the_front_s_certificate_and_one_for_another_console_the_console_s_own()
    {
        var state = app.Services.GetRequiredService<StateDatabase>();
        var front = new string('f', 64);
        var report = JsonNode.Parse("""{"machine":{"front":[{"name":"suite.example.com","thumbprint":"sha256:F"}]}}""".Replace("sha256:F", "sha256:" + front, StringComparison.Ordinal))!.AsObject();
        var joins = new ConsoleJoins(state, certificateFingerprint: () => fingerprint, front: new ConsoleFront(() => report));

        var (_, command) = joins.Invite(new JoinScope("runner", ServerRole.Admin), new Uri("https://suite.example.com:7800"), "ada", "Ada");
        Assert.EndsWith($"--console-thumbprint {Thumbprints.Format(front)}", command);
        var (_, own) = new ConsoleJoins(state, certificateFingerprint: () => fingerprint).Invite(new JoinScope("runner", ServerRole.Admin), new Uri("https://suite.example.com:7800"), "ada", "Ada");
        Assert.EndsWith($"--console-thumbprint {Thumbprints.Format(fingerprint)}", own);
    }

    [Fact]
    public void The_front_names_the_certificate_it_serves_for_the_address_and_its_first_for_any_other_and_a_console_without_one_names_none()
    {
        var a = new string('a', 64);
        var b = new string('b', 64);
        var report = JsonNode.Parse("""{"machine":{"front":[{"name":"suite.example.com","thumbprint":"sha256:A"},{"name":"other.example.com","thumbprint":"sha256:B"},{"name":"bad"}]}}"""
            .Replace("sha256:A", "sha256:" + a, StringComparison.Ordinal).Replace("sha256:B", "sha256:" + b, StringComparison.Ordinal))!.AsObject();
        var asked = 0;
        var front = new ConsoleFront(() => { asked++; return report; });

        Assert.Equal(b, front.FingerprintFor("OTHER.example.com"));
        Assert.Equal(a, front.FingerprintFor("10.0.0.5"));
        Assert.Equal([new FrontServed("suite.example.com", a), new FrontServed("other.example.com", b)], front.Served());
        Assert.Equal(1, asked);
        Assert.Null(new ConsoleFront(null).FingerprintFor("suite.example.com"));
        Assert.Null(new ConsoleFront(() => throw new IOException("no host")).FingerprintFor("suite.example.com"));
        Assert.Empty(ConsoleFront.Read(JsonNode.Parse("""{"machine":{"front":[]}}""")!.AsObject()));
    }

    // a machine's join made with the token, as the host's program makes it, pinned to the console's certificate unless another is given
    private HostJoinRequest Request(string token, string[] services, string? pinned = null)
    {
        var tokenKey = JoinTokenText.KeyFor(token)!;
        var unsigned = new HostJoinRequest(Base64Url.Encode(tokenKey.PublicKey), null, "m1.example.com", Base64Url.Encode(ConsoleSigningKey.Generate().PublicKey),
            [.. services.Select(s => new HostJoinService(s, null))]);
        return unsigned with { Proof = Base64Url.Encode(tokenKey.Sign(HostJoinProof.Join(pinned ?? fingerprint, unsigned))) };
    }
}
