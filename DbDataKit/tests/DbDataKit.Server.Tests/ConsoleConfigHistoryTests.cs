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
/// The console's configuration history through its API: a connection changed on the connections screen is a commit in the person's name, the console's own removal of a connection whose file was
/// deleted by hand is a commit in the console's name, a hand edit is listed as uncommitted until an administrator commits it, and undoing a commit writes the file back.
/// </summary>
public sealed class ConsoleConfigHistoryTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-config-history-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication app = null!;
    private HttpClient http = null!;

    private const string Crm = "schema: connection/2\nkind: http\nname: crm\nendpoint: https://api.example.com/v1\n";

    public async ValueTask InitializeAsync()
    {
        Directory.CreateDirectory(Path.Combine(directory, "connections"));
        File.WriteAllText(Path.Combine(directory, "connections", "outside-agents.yml"), McpClientsTests.OutsideAgents);
        app = ConsoleHost.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
        await app.StartAsync();
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);   // git's objects are read-only
            Directory.Delete(directory, true);
        }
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

    private async Task<JsonArray> History(string session) => (await Call(HttpMethod.Get, "/api/config/history", session)).Body!.AsArray();

    [Fact]
    public async Task A_connection_saved_on_the_screen_is_a_commit_in_the_persons_name_and_undoing_it_writes_the_file_back()
    {
        var (anaId, ana) = SignIn("Ana", UserRole.Admin);
        var (boId, bo) = SignIn("Bo", UserRole.Admin);

        Assert.Equal(HttpStatusCode.OK, (await Call(HttpMethod.Put, "/api/outside-connections/crm", ana, new YamlBody(Crm))).Status);
        Assert.Equal(HttpStatusCode.OK, (await Call(HttpMethod.Put, "/api/outside-connections/crm", bo, new YamlBody(Crm.Replace("/v1", "/v2")))).Status);

        var history = await History(ana);
        Assert.Equal(
            [("Change the connection 'crm'", "Bo", boId), ("Add the connection 'crm'", "Ana", anaId)],
            history.Take(2).Select(c => ((string)c!["message"]!, (string)c["author"]!, (string)c["authorId"]!)));
        Assert.Empty((await Call(HttpMethod.Get, "/api/config/uncommitted", ana)).Body!.AsArray());

        // what Bo's commit changed, and undoing it as Ana
        var change = (string)history[0]!["sha"]!;
        Assert.Contains("/v2", (await Call(HttpMethod.Get, $"/api/config/commits/{change}", ana)).Body!.ToJsonString());
        Assert.Equal(HttpStatusCode.OK, (await Call(HttpMethod.Post, $"/api/config/commits/{change}/revert", ana)).Status);
        Assert.Contains("/v1", File.ReadAllText(Path.Combine(directory, "connections", "crm.yml")));
        Assert.Equal("Ana", (string)(await History(ana))[0]!["author"]!);
    }

    [Fact]
    public async Task The_consoles_removal_of_a_connection_deleted_by_hand_is_a_commit_in_the_consoles_name()
    {
        var (_, tess) = SignIn("Tess", UserRole.Admin);
        var id = (string)(await Call(HttpMethod.Post, "/api/agents/clients", tess, new McpClientBody("claude-desktop", Connection: "outside-agents"))).Body!["id"]!;
        var token = (string)(await Call(HttpMethod.Post, $"/api/agents/clients/{id}/tokens", tess, new McpClientTokenBody())).Body!["token"]!;

        File.Delete(Path.Combine(directory, "connections", "outside-agents.yml"));
        Assert.Equal("connections/outside-agents.yml", (string)Assert.Single((await Call(HttpMethod.Get, "/api/config/uncommitted", tess)).Body!.AsArray())!["path"]!);

        // the client's next call finds the file gone: the console removes the client and commits the deletion as itself
        Assert.Equal(HttpStatusCode.Unauthorized, (await Call(HttpMethod.Get, "/api/agents/whoami", bearer: token)).Status);
        var last = (await History(tess))[0]!;
        Assert.Equal(("the console", "console"), ((string)last["author"]!, (string)last["authorId"]!));
        Assert.Contains("outside-agents", (string)last["message"]!);
        Assert.Empty((await Call(HttpMethod.Get, "/api/config/uncommitted", tess)).Body!.AsArray());
    }

    [Fact]
    public async Task A_hand_edit_is_uncommitted_until_an_administrator_commits_it_and_a_commit_cannot_be_undone_while_it_waits()
    {
        var (_, ana) = SignIn("Ana", UserRole.Admin);
        var (_, vic) = SignIn("Vic", UserRole.Viewer);
        Assert.Equal(HttpStatusCode.OK, (await Call(HttpMethod.Put, "/api/outside-connections/crm", ana, new YamlBody(Crm))).Status);
        var added = (string)(await History(ana))[0]!["sha"]!;

        File.AppendAllText(Path.Combine(directory, "connections", "crm.yml"), "# by hand\n");
        var waiting = Assert.Single((await Call(HttpMethod.Get, "/api/config/uncommitted", ana)).Body!.AsArray())!;
        Assert.Equal(("connections/crm.yml", "modified"), ((string)waiting["path"]!, (string)waiting["kind"]!));
        Assert.Equal(HttpStatusCode.Conflict, (await Call(HttpMethod.Post, $"/api/config/commits/{added}/revert", ana)).Status);

        Assert.Equal(HttpStatusCode.Forbidden, (await Call(HttpMethod.Post, "/api/config/uncommitted/commit", vic, new ConfigCommitBody())).Status);
        Assert.Equal(HttpStatusCode.OK, (await Call(HttpMethod.Post, "/api/config/uncommitted/commit", ana, new ConfigCommitBody("a comment added on the machine"))).Status);
        Assert.Empty((await Call(HttpMethod.Get, "/api/config/uncommitted", ana)).Body!.AsArray());
        Assert.Equal(("a comment added on the machine", "Ana"), ((string)(await History(ana))[0]!["message"]!, (string)(await History(ana))[0]!["author"]!));
    }

    [Fact]
    public async Task The_consoles_directory_keeps_only_its_configuration_in_git()
    {
        var (_, ana) = SignIn("Ana", UserRole.Admin);
        Assert.Equal(HttpStatusCode.OK, (await Call(HttpMethod.Put, "/api/outside-connections/crm", ana, new YamlBody(Crm))).Status);

        // the state database, the certificate and the secrets are in the directory and never listed as changes
        Assert.Empty((await Call(HttpMethod.Get, "/api/config/uncommitted", ana)).Body!.AsArray());
        Assert.Equal(ConsoleConfigRepository.IgnoreText(), File.ReadAllText(Path.Combine(directory, ".gitignore")));
    }
}
