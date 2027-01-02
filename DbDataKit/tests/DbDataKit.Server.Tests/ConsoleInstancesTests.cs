using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Server;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>The servers a console manages: joined with a suite certificate the console issued, listed with how each answers and its certificates, forgotten (which revokes them).</summary>
public sealed class ConsoleInstancesTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication app = null!;
    private HttpClient http = null!;
    private PairableServer server = null!;

    public async ValueTask InitializeAsync()
    {
        server = await PairableServer.StartAsync();
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
        await app.StartAsync();
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        await server.DisposeAsync();
        TestFolders.Delete(directory);
    }

    [Fact]
    public void A_server_outside_N_and_N_minus_1_of_the_console_is_marked_with_the_words_and_one_inside_is_not()
    {
        // plan 24a UC05: what the Servers page and `instance list` say about a pair (the console is generation SuiteCompatibility.Generation)
        var entry = new RegisteredInstance("srv-1", "build", new Uri("https://build.example:8470/"), DbDataKit.Trust.SuiteKinds.Workspace, null, 1, null);
        var inside = new DbDataKit.Server.InstanceStatus(entry, true, true, "dbdatabuild", "2026.11.7.1200", 1, null, SuiteCompatibility.Generation);
        Assert.Null(inside.OutsideSupport);
        Assert.Equal(SuiteCompatibility.Generation, inside.KnownGeneration);

        var far = SuiteCompatibility.Generation + 3;
        var behind = new DbDataKit.Server.InstanceStatus(entry with { Generation = far }, false, null, null, null, 1, "refused", null);
        Assert.Equal(far, behind.KnownGeneration);      // the registry remembers the generation last reported
        Assert.Contains("generation " + far, behind.OutsideSupport);
        Assert.EndsWith("Upgrade this console.", behind.OutsideSupport);

        var refused = new DbDataKit.Server.InstanceStatus(entry, false, null, null, null, 1, "The server (version 2030.1.1.0900, compatibility generation 9) and this console (...) are far apart. Upgrade this console.", far);
        Assert.StartsWith("The server (version 2030.1.1.0900", refused.OutsideSupport);

        var unknown = new DbDataKit.Server.InstanceStatus(entry, true, true, "dbdatabuild", "2026.1.1.0900", 1, null);
        Assert.Null(unknown.OutsideSupport);
        Assert.Null(unknown.KnownGeneration);
    }

    private string SessionFor(ConsoleRole role) =>
        TestPeople.Session(app.Services, role + " person", role);

    private HttpRequestMessage Request(HttpMethod method, string path, string session, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        if (body is not null) request.Content = JsonContent.Create(body);
        return request;
    }

    [Fact]
    public async Task An_administrator_sees_a_joined_server_how_it_answers_and_the_suite_certificate_the_console_issued_it()
    {
        var admin = SessionFor(ConsoleRole.Admin);
        await server.JoinAsync(app, ServerRole.Viewer, "Test server");
        var summary = Assert.Single(JsonNode.Parse(await http.GetStringAsync("/api/instances", admin))!.AsArray())!;
        Assert.Equal("Test server", (string)summary["name"]!);
        Assert.Equal(PairableServer.InstanceId, (string)summary["id"]!);
        Assert.Equal("fake-server", (string)summary["product"]!);
        Assert.Equal("9.9.9", (string)summary["version"]!);
        Assert.True((bool)summary["reachable"]!, summary.ToJsonString());
        Assert.True((bool)summary["ready"]!);
        var issued = Assert.Single(summary["certificate"]!["issued"]!.AsArray())!;
        Assert.Equal($"spiffe://{app.Services.GetRequiredService<ConsoleSuiteTrust>().TrustDomain}/workspace/{PairableServer.InstanceId}", (string)issued["peer"]!);
        Assert.False((bool)issued["revoked"]!);
        Assert.Null(summary["certificate"]!["warning"]);
    }

    [Fact]
    public async Task A_server_that_presents_no_suite_certificate_of_this_console_is_unreachable_and_says_why_and_pairing_is_gone()
    {
        var admin = SessionFor(ConsoleRole.Admin);
        // listed, but never issued a certificate: it serves the certificate it made itself, which the console does not take
        app.Services.GetRequiredService<InstanceRegistry>().Add(new JoinedServer(PairableServer.InstanceId, "Unknown", "workspace", server.Url, "", [], ServerRole.Viewer, "main", "test", "test", DateTimeOffset.UtcNow) { TrustDomain = DbDataKit.Trust.LocalSuiteIssuer.TestDomain });
        var row = Assert.Single(JsonNode.Parse(await http.GetStringAsync("/api/instances", admin))!.AsArray())!;
        Assert.False((bool)row["reachable"]!);
        Assert.Contains($"is not a suite certificate of spiffe://{DbDataKit.Trust.LocalSuiteIssuer.TestDomain}/workspace/fake-instance-1", (string)row["problem"]!);

        // a server joins with a join token; the console takes no pairing code
        var pair = await http.SendAsync(Request(HttpMethod.Post, "/api/instances", admin, new { url = server.Url.AbsoluteUri, code = "AAAAA-BBBBB-CCCCC-DDDDD" }));
        Assert.Equal(HttpStatusCode.NotFound, pair.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.SendAsync(Request(HttpMethod.Get, "/api/instances/pending", admin))).StatusCode);
    }

    [Fact]
    public async Task Only_an_administrator_may_see_or_forget_a_server()
    {
        var viewer = SessionFor(ConsoleRole.Viewer);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Request(HttpMethod.Get, "/api/instances", viewer))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Request(HttpMethod.Delete, "/api/instances/x", viewer))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/instances")).StatusCode);
    }

    [Fact]
    public async Task A_server_that_stops_answering_is_listed_as_unreachable_and_can_be_forgotten()
    {
        var admin = SessionFor(ConsoleRole.Admin);
        await server.JoinAsync(app);
        await server.StopAsync();

        var listed = JsonNode.Parse(await http.GetStringAsync("/api/instances", admin))!.AsArray();
        var row = Assert.Single(listed)!;
        Assert.False((bool)row["reachable"]!);
        Assert.Equal("did not answer", (string)row["problem"]!);

        Assert.Equal(HttpStatusCode.NoContent, (await http.SendAsync(Request(HttpMethod.Delete, $"/api/instances/{PairableServer.InstanceId}", admin))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await http.SendAsync(Request(HttpMethod.Delete, $"/api/instances/{PairableServer.InstanceId}", admin))).StatusCode);
        Assert.Empty(JsonNode.Parse(await http.GetStringAsync("/api/instances", admin))!.AsArray());
        // forgetting revokes what the console issued it, so its certificate is refused by every peer that holds the next policy
        Assert.All(app.Services.GetRequiredService<ConsoleSuiteTrust>().CertificatesOf(PairableServer.InstanceId), c => Assert.True(c.Revoked));
    }
}

internal static class HttpClientExtensions
{
    public static async Task<string> GetStringAsync(this HttpClient http, string path, string session)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        using var response = await http.SendAsync(request);
        return await response.Content.ReadAsStringAsync();
    }
}
