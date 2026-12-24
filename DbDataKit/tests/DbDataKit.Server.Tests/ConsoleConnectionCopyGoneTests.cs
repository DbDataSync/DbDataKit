using System.Net;
using System.Net.Http.Json;
using DbDataKit.Server;
using Microsoft.AspNetCore.Builder;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The console copies no connection between servers: a console connection reaches a Runner only through a slot's binding, which hands the Runner its copy
/// (<c>ConsoleRunnerBindingsTests</c>). The route the old copy used answers 404, for an administrator too.
/// Design: docs/channel-bindings.md#the-runner-what-it-keeps-and-how-the-console-hands-it-a-connection
/// </summary>
public sealed class ConsoleConnectionCopyGoneTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication app = null!;
    private HttpClient http = null!;

    public async ValueTask InitializeAsync()
    {
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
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

    [Fact]
    public async Task The_copy_of_a_connection_between_servers_is_gone_and_answers_404()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/connections/copy") { Content = JsonContent.Create(new { from = "gateway-src", name = "erp", to = "gateway-1" }) };
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={TestPeople.Session(app.Services, "Ana", ConsoleRole.Admin)}");
        using var response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
