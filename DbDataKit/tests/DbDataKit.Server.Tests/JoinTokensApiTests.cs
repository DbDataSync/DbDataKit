using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Hosting.Startup;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The routes of the Add a server screen: an administrator makes a token and gets the command once, lists the waiting tokens (never a value) and cancels
/// one, audited; a viewer can do none of it. The console's own state, on the run's test engine.
/// </summary>
public sealed class JoinTokensApiTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-join-tokens-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication app = null!;
    private HttpClient http = null!;

    public async ValueTask InitializeAsync()
    {
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0"), PublicUrl: new Uri("https://console.example.com:7800")),
            ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
        await app.StartAsync();
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        TestFolders.Delete(directory);
    }

    private (string Session, string UserId) Session(ConsoleRole role, string name)
    {
        var user = TestPeople.Create(app.Services, name, role);
        return (TestPeople.Session(app.Services, user), user.Id);
    }

    private Task<HttpResponseMessage> Send(HttpMethod method, string path, string session, string? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        return http.SendAsync(request);
    }

    private async Task<JsonNode> Json(HttpResponseMessage response, HttpStatusCode expected)
    {
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"{response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    private IReadOnlyList<AuditRecord> Audit(string verb) =>
        app.Services.GetRequiredService<AuditLog>().Read(new AuditQuery(Verb: verb));

    [Fact]
    public async Task An_administrator_makes_a_token_and_sees_its_command_once_and_the_waiting_list_never_shows_a_value()
    {
        var (admin, adminId) = Session(ConsoleRole.Admin, "Ada");
        using var made = await Send(HttpMethod.Post, "/api/join-tokens", admin, """{"product":"runner","roles":["viewer","operator"],"group":"night","minutes":30,"url":"https://console.example.com:7800/"}""");
        var answer = await Json(made, HttpStatusCode.OK);
        Assert.Equal("no-store", made.Headers.CacheControl?.ToString());
        var command = (string)answer["command"]!;
        // the command names the console's listener for peers on the host the person gave, and pins the suite's root
        var root = (await app.Services.GetRequiredService<ConsoleSuiteTrust>().StatusAsync(TestContext.Current.CancellationToken)).Root;
        Assert.StartsWith($"dbdatakit-runner pair --host https://console.example.com:{app.Services.GetRequiredService<ConsolePeersListener>().Port} --token ", command);
        Assert.EndsWith($"--suite-root {Thumbprints.Format(root)}", command);
        var token = command.Split(' ')[5];
        Assert.NotNull(JoinTokens.Normalize(token));
        Assert.Equal(("runner", "night", false), ((string)answer["product"]!, (string?)answer["group"], (bool)answer["loopback"]!));
        Assert.Equal(["operator", "viewer"], answer["roles"]!.AsArray().Select(r => (string)r!).Order());

        // the console keeps the verifier, who made it and the scope; the token itself is nowhere in the state
        var record = app.Services.GetRequiredService<ConsoleJoins>().Tokens.All().Single();
        Assert.Equal(((string)answer["tokenId"]!, adminId, "Ada", JoinTokens.VerifierFor(token)), (record.Id, record.MadeBy, record.MadeByName, record.Verifier));
        Assert.InRange(record.ExpiresAt - record.MadeAt, TimeSpan.FromMinutes(29), TimeSpan.FromMinutes(31));

        using var listed = await Send(HttpMethod.Get, "/api/join-tokens", admin);
        var listText = await listed.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        Assert.DoesNotContain(token, listText);
        Assert.DoesNotContain(record.Verifier, listText);
        var waiting = Assert.Single(JsonNode.Parse(listText)!.AsArray())!;
        Assert.Equal((record.Id, "runner", "night", "Ada"), ((string)waiting["id"]!, (string)waiting["product"]!, (string?)waiting["group"], (string)waiting["madeBy"]!));

        // one entry for the click, written by the operation with the product as its target; the joins write none of their own, and the list is not recorded
        var entry = Assert.Single(Audit("join_token.create"));
        Assert.Equal((adminId, "runner", "ok"), (entry.Entry.ActorId, entry.Entry.TargetId, entry.Entry.Outcome));
        Assert.DoesNotContain(token, entry.Entry.Detail);
        Assert.Empty(Audit(ConsoleJoins.InviteVerb));
        Assert.Empty(Audit("join_token.list"));
        Assert.Empty(Audit("console.write"));
    }

    [Fact]
    public async Task The_form_s_choices_are_the_console_s_own_lists_and_need_a_signed_in_person()
    {
        var (viewer, _) = Session(ConsoleRole.Viewer, "Vic");
        var choices = await Json(await Send(HttpMethod.Get, "/api/join-tokens/choices", viewer), HttpStatusCode.OK);

        var products = choices["products"]!.AsArray().Select(p => new JoinProduct((string)p!["id"]!, (string)p["label"]!, (string)p["noun"]!, (string)p["program"]!));
        Assert.Equal(ConsoleJoins.Joinable, products);
        Assert.Contains(products, p => p.Id == SuiteServices.OdbcProxy32.DataFolder && p.Program == SuiteServices.OdbcProxy32.Program);
        Assert.Equal(ServerRoles.Names(ServerRoles.All), choices["roles"]!.AsArray().Select(r => (string)r!));
        Assert.Equal(ServerRoles.Names(JoinTokens.DefaultCeiling), choices["defaultRoles"]!.AsArray().Select(r => (string)r!));
        Assert.Equal(JoinTokens.DefaultLifetime.TotalMinutes, (int)choices["defaultMinutes"]!);
        Assert.Equal(JoinTokens.MaxLifetime.TotalMinutes, (int)choices["maxMinutes"]!);
        var machine = choices["machine"]!;
        Assert.Equal(ConsoleHosts.Product, (string)machine["id"]!);
        Assert.Equal(ConsoleHosts.Services.Select(s => s.ShortName), machine["services"]!.AsArray().Select(s => (string)s!));
        Assert.Equal(ConsoleHosts.GroupServices.Select(s => s.ShortName), machine["groupServices"]!.AsArray().Select(s => (string)s!));

        using var anonymous = await http.GetAsync("/api/join-tokens/choices");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task Without_an_address_the_command_names_the_console_s_public_address_and_a_loopback_address_is_flagged()
    {
        var (admin, _) = Session(ConsoleRole.Admin, "Ada");
        var plain = await Json(await Send(HttpMethod.Post, "/api/join-tokens", admin, """{"product":"gateway"}"""), HttpStatusCode.OK);
        var peers = app.Services.GetRequiredService<ConsolePeersListener>().Port;
        Assert.StartsWith($"dbdatakit-gateway pair --host https://console.example.com:{peers} --token ", (string)plain["command"]!);
        Assert.Equal(["admin"], plain["roles"]!.AsArray().Select(r => (string)r!));
        Assert.False((bool)plain["loopback"]!);

        var local = await Json(await Send(HttpMethod.Post, "/api/join-tokens", admin, """{"product":"workspace","url":"https://localhost:7800"}"""), HttpStatusCode.OK);
        Assert.StartsWith($"dbdatakit-workspace pair --host https://localhost:{peers} ", (string)local["command"]!);
        Assert.True((bool)local["loopback"]!);
    }

    [Theory]
    // {products}: the list the console names, from ConsoleJoins.ProductList (an attribute takes constants only)
    [InlineData("""{"product":"store"}""", "Choose what joins: host (a machine's host service), or one server: {products}.")]
    [InlineData("""{"product":"host","services":["runner","store"],"machine":"m1.example.com"}""", "'store' is not a service a machine's host joins")]
    [InlineData("""{"product":"host","services":["workspace:eu"],"machine":"m1.example.com"}""", "The workspace joins no group")]
    [InlineData("""{"product":"host","services":["runner"],"group":"eu"}""", "names a group with its service, such as runner:eu")]
    [InlineData("""{"product":"runner","services":["runner"]}""", "Services are named for a machine's token (host) only.")]
    [InlineData("""{"product":"host","services":["runner"]}""", "Name the machine the token joins")]
    [InlineData("""{"product":"host","services":["runner"],"machine":"m1 example"}""", "'m1 example' is not a machine's name")]
    [InlineData("""{"product":"runner","machine":"m1.example.com"}""", "A machine is named for a machine's token (host) only.")]
    [InlineData("""{"product":"runner","roles":["chief"]}""", "is not a role ceiling")]
    [InlineData("""{"product":"runner","minutes":2000}""", "from 1 to 1440 minutes")]
    [InlineData("""{"product":"runner","group":"no spaces"}""", "the group is letters")]
    [InlineData("""{"product":"runner","url":"http://console:7800"}""", "it is https://, a host and a port")]
    [InlineData("""{"product":"runner","url":"https://console:7800/console"}""", "it is https://, a host and a port")]
    public async Task What_cannot_be_made_is_refused_in_words_and_makes_no_token(string body, string words)
    {
        var (admin, _) = Session(ConsoleRole.Admin, "Ada");
        var refused = await Json(await Send(HttpMethod.Post, "/api/join-tokens", admin, body), HttpStatusCode.BadRequest);
        Assert.Contains(words.Replace("{products}", ConsoleJoins.ProductList), (string)refused["error"]!);
        Assert.Empty(app.Services.GetRequiredService<ConsoleJoins>().Tokens.All());
    }

    [Fact]
    public async Task Cancel_ends_a_waiting_token_and_is_audited_and_a_spent_or_unknown_token_is_not_cancelled()
    {
        var (admin, adminId) = Session(ConsoleRole.Admin, "Ada");
        var joins = app.Services.GetRequiredService<ConsoleJoins>();
        var first = (string)(await Json(await Send(HttpMethod.Post, "/api/join-tokens", admin, """{"product":"runner"}"""), HttpStatusCode.OK))["tokenId"]!;
        var second = (string)(await Json(await Send(HttpMethod.Post, "/api/join-tokens", admin, """{"product":"gateway"}"""), HttpStatusCode.OK))["tokenId"]!;

        using (var cancelled = await Send(HttpMethod.Delete, $"/api/join-tokens/{first}", admin)) Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        Assert.Equal(JoinTokenState.Cancelled, joins.Tokens.Find(first)!.StateAt(DateTimeOffset.UtcNow));
        var line = Assert.Single(Audit("join_token.cancel"));
        Assert.Equal((adminId, first, "ok"), (line.Entry.ActorId, line.Entry.TargetId, line.Entry.Outcome));
        Assert.Equal([second], (await Json(await Send(HttpMethod.Get, "/api/join-tokens", admin), HttpStatusCode.OK)).AsArray().Select(t => (string)t!["id"]!));

        // cancelling again changes nothing, and the call is an entry of its own
        var cancelledAt = joins.Tokens.Find(first)!.CancelledAt;
        using (var again = await Send(HttpMethod.Delete, $"/api/join-tokens/{first}", admin)) Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.Equal(cancelledAt, joins.Tokens.Find(first)!.CancelledAt);
        Assert.Equal(2, Audit("join_token.cancel").Count);

        // a spent token and an unknown one are not cancelled; each call is recorded as failed, with the id given
        joins.Tokens.Update(second, t => t with { SpentAt = DateTimeOffset.UtcNow });
        Assert.Contains("already used", (string)(await Json(await Send(HttpMethod.Delete, $"/api/join-tokens/{second}", admin), HttpStatusCode.Conflict))["error"]!);
        Assert.Null(joins.Tokens.Find(second)!.CancelledAt);
        await Json(await Send(HttpMethod.Delete, "/api/join-tokens/jt-0000000000000000", admin), HttpStatusCode.NotFound);
        Assert.Equal([("failed", "jt-0000000000000000"), ("failed", second)],
            Audit("join_token.cancel").Where(a => a.Entry.Outcome != "ok").Select(a => (a.Entry.Outcome, a.Entry.TargetId)));
    }

    [Fact]
    public async Task A_viewer_can_neither_make_list_nor_cancel_a_token()
    {
        var (admin, _) = Session(ConsoleRole.Admin, "Ada");
        var (viewer, _) = Session(ConsoleRole.Viewer, "Vic");
        var id = (string)(await Json(await Send(HttpMethod.Post, "/api/join-tokens", admin, """{"product":"runner"}"""), HttpStatusCode.OK))["tokenId"]!;

        using (var make = await Send(HttpMethod.Post, "/api/join-tokens", viewer, """{"product":"runner"}""")) Assert.Equal(HttpStatusCode.Forbidden, make.StatusCode);
        using (var list = await Send(HttpMethod.Get, "/api/join-tokens", viewer)) Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        using (var cancel = await Send(HttpMethod.Delete, $"/api/join-tokens/{id}", viewer)) Assert.Equal(HttpStatusCode.Forbidden, cancel.StatusCode);
        var joins = app.Services.GetRequiredService<ConsoleJoins>();
        Assert.Single(joins.Tokens.All());
        Assert.Equal(JoinTokenState.Waiting, joins.Tokens.Find(id)!.StateAt(DateTimeOffset.UtcNow));
    }
}
