using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Server;
using DbDataKit.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The MCP clients of the console: a person registers a client and is issued a token for it; the token, sent as a bearer token, signs in as that person through that client and reaches only what an agent's
/// token may; revoking the token or removing the client ends its calls at once; the install policy's rules that can hold for a call through the client are listed with it.
/// </summary>
public sealed class McpClientsTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-mcp-clients-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication app = null!;
    private HttpClient http = null!;

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "agent-policy.yml"), "agent-policy: 1\ndata-rules:\n  - { match: { agent: outside, channel: prod }, actions: { reads-data: refuse } }\n  - { match: { model-location: cloud }, actions: { reads-data: refuse } }\n  - { match: { agent: built-in }, actions: { reads-data: ask } }\n");
        app = ConsoleHost.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
        await app.StartAsync();
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        try { Directory.Delete(directory, true); }
        catch (IOException ex) { Console.Error.WriteLine($"The test folder {directory} was not removed: {ex.Message}"); }
    }

    private (string Id, string Session) SignIn(string name, UserRole role)
    {
        var user = app.Services.GetRequiredService<IUserAccounts>().CreateUser(name, null, role);
        return (user.Id, app.Services.GetRequiredService<ISessionStore>().Create(user.Id).Id);
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> Call(HttpMethod method, string path, string? session = null, object? body = null, string? bearer = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (session is not null) request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        if (bearer is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        if (body is not null) request.Content = JsonContent.Create(body);
        var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length > 0 && text[0] is '{' or '[' ? JsonNode.Parse(text) : null);
    }

    [Fact]
    public async Task A_registered_client_signs_in_with_its_token_as_its_person_and_revoking_it_ends_its_calls()
    {
        var (tess, session) = SignIn("Tess", UserRole.Viewer);

        var (status, client) = await Call(HttpMethod.Post, "/api/agents/clients", session, new McpClientBody("claude-desktop", "Claude Desktop on my laptop"));
        Assert.Equal(HttpStatusCode.OK, status);
        var id = (string)client!["id"]!;
        Assert.Equal((tess, "claude-desktop"), ((string)client["owner"]!, (string)client["name"]!));
        // the rules that can hold for a call through the client go with it; those of the built-in agent do not
        var rule = Assert.Single(client["rules"]!.AsArray())!;
        Assert.Equal(("reads-data: refuse", "{ channel: prod, agent: outside }", "prod", 1, "agent-policy.yml"),
            ((string)rule["setting"]!, (string)rule["match"]!, (string)rule["channel"]!, (int)rule["item"]!, (string)rule["where"]!));
        Assert.Equal(HttpStatusCode.Conflict, (await Call(HttpMethod.Post, "/api/agents/clients", session, new McpClientBody("Claude-Desktop"))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await Call(HttpMethod.Post, "/api/agents/clients", session, new McpClientBody(" "))).Status);

        var (_, issued) = await Call(HttpMethod.Post, $"/api/agents/clients/{id}/tokens", session, new McpClientTokenBody(30));
        var token = (string)issued!["token"]!;
        Assert.StartsWith("ddka_", token);
        Assert.DoesNotContain(token, (await Call(HttpMethod.Get, "/api/agents/clients", session)).Body!.ToJsonString());   // shown once

        // the token signs in as Tess, through the client
        var (whoStatus, who) = await Call(HttpMethod.Get, "/api/agents/whoami", bearer: token);
        Assert.Equal(HttpStatusCode.OK, whoStatus);
        Assert.Equal((tess, "Tess", "mcp-client", "claude-desktop", id), ((string)who!["person"]!, (string)who["personName"]!, (string)who["connection"]!, (string)who["client"]!, (string)who["clientId"]!));
        Assert.Equal("web", (string)(await Call(HttpMethod.Get, "/api/agents/whoami", session)).Body!["connection"]!);

        // it reaches what an agent's token may and nothing else: not the person's screens, not more clients or tokens
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(HttpMethod.Get, "/api/agents/definitions", bearer: token)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(HttpMethod.Get, "/api/agents/clients", bearer: token)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(HttpMethod.Post, $"/api/agents/clients/{id}/tokens", body: new McpClientTokenBody(), bearer: token)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Call(HttpMethod.Get, "/api/agents/outside/ask/" + Guid.NewGuid(), bearer: token)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(HttpMethod.Get, "/api/agents/whoami", bearer: token + "x")).Status);

        // revoking the token ends its calls
        var tokenId = (string)issued["record"]!["id"]!;
        Assert.Equal(HttpStatusCode.NoContent, (await Call(HttpMethod.Delete, $"/api/agents/tokens/{tokenId}", session)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(HttpMethod.Get, "/api/agents/whoami", bearer: token)).Status);
        var listed = Assert.Single((await Call(HttpMethod.Get, "/api/agents/clients", session)).Body!.AsArray())!;
        Assert.False((bool)Assert.Single(listed["tokens"]!.AsArray())!["active"]!);
    }

    [Fact]
    public async Task Removing_a_client_ends_the_calls_of_every_token_and_only_its_owner_or_an_administrator_removes_it()
    {
        var (_, owner) = SignIn("Uma", UserRole.Viewer);
        var (_, stranger) = SignIn("Sam", UserRole.Viewer);
        var (_, administrator) = SignIn("Ada", UserRole.Admin);
        var id = (string)(await Call(HttpMethod.Post, "/api/agents/clients", owner, new McpClientBody("cursor"))).Body!["id"]!;
        var first = (string)(await Call(HttpMethod.Post, $"/api/agents/clients/{id}/tokens", owner, new McpClientTokenBody())).Body!["token"]!;
        var second = (string)(await Call(HttpMethod.Post, $"/api/agents/clients/{id}/tokens", owner, new McpClientTokenBody())).Body!["token"]!;

        // another person neither sees, issues for nor removes it; an administrator sees everyone's
        Assert.Empty((await Call(HttpMethod.Get, "/api/agents/clients", stranger)).Body!.AsArray());
        Assert.Empty((await Call(HttpMethod.Get, "/api/agents/clients?all=true", stranger)).Body!.AsArray());
        Assert.Equal(HttpStatusCode.NotFound, (await Call(HttpMethod.Post, $"/api/agents/clients/{id}/tokens", stranger, new McpClientTokenBody())).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await Call(HttpMethod.Delete, $"/api/agents/clients/{id}", stranger)).Status);
        Assert.Contains((await Call(HttpMethod.Get, "/api/agents/clients?all=true", administrator)).Body!.AsArray(), c => (string)c!["id"]! == id);

        Assert.Equal(HttpStatusCode.OK, (await Call(HttpMethod.Get, "/api/agents/whoami", bearer: second)).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await Call(HttpMethod.Delete, $"/api/agents/clients/{id}", owner)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(HttpMethod.Get, "/api/agents/whoami", bearer: first)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(HttpMethod.Get, "/api/agents/whoami", bearer: second)).Status);

        var again = (string)(await Call(HttpMethod.Post, "/api/agents/clients", owner, new McpClientBody("cursor"))).Body!["id"]!;
        var third = (string)(await Call(HttpMethod.Post, $"/api/agents/clients/{again}/tokens", owner, new McpClientTokenBody())).Body!["token"]!;
        Assert.Equal(HttpStatusCode.NoContent, (await Call(HttpMethod.Delete, $"/api/agents/clients/{again}", administrator)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(HttpMethod.Get, "/api/agents/whoami", bearer: third)).Status);
        var record = (await Call(HttpMethod.Get, "/api/agents/audit", administrator)).Body!.AsArray().Select(a => (string)a!["kind"]!).ToList();
        Assert.Contains("mcp-client-registered", record);
        Assert.Contains("mcp-client-removed", record);
    }

    [Fact]
    public async Task The_outside_agents_token_from_the_agents_page_is_a_token_of_the_persons_client_and_signs_in_as_a_bearer_token_too()
    {
        var (vic, session) = SignIn("Vic", UserRole.Viewer);
        var token = (string)(await Call(HttpMethod.Post, "/api/agents/tokens", session, new TokenBody("ui mcp"))).Body!["token"]!;

        var client = Assert.Single((await Call(HttpMethod.Get, "/api/agents/clients", session)).Body!.AsArray())!;
        Assert.Equal("ui mcp", (string)client["name"]!);
        var who = (await Call(HttpMethod.Get, "/api/agents/whoami", bearer: token)).Body!;
        Assert.Equal((vic, "ui mcp"), ((string)who["person"]!, (string)who["client"]!));
    }
}
