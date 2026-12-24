using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Failures;
using DbDataKit.Server;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The console's own failures: a request that ends in an exception is kept with an id (the hosting library), and an administrator of the console reads it whole by that id, on the route the screens
/// read and as the operation failure show; a viewer is refused.
/// </summary>
public sealed class ConsoleFailureTests : IAsyncLifetime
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

    private Task<HttpResponseMessage> Get(string path, ConsoleRole role)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={TestPeople.Session(app.Services, role + " person", role)}");
        return http.SendAsync(request);
    }

    [Fact]
    public async Task An_administrator_reads_a_failure_of_the_console_by_its_id_and_a_viewer_is_refused()
    {
        // what the hosting library keeps of a request that failed
        var failed = FailureDetail.From(new InvalidOperationException("the console broke on orders"), "GET /api/example");
        app.Services.GetRequiredService<IFailureDetails>().Keep(failed);

        var answer = await Get($"/api/v1/failures/{failed.Id}", ConsoleRole.Admin);
        Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
        var detail = JsonNode.Parse(await answer.Content.ReadAsStringAsync())!;
        Assert.Equal("GET /api/example", (string)detail["where"]!);
        Assert.Equal("the console broke on orders", (string)detail["exceptions"]![0]!["message"]!);

        Assert.Equal(HttpStatusCode.Forbidden, (await Get($"/api/v1/failures/{failed.Id}", ConsoleRole.Viewer)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Get("/api/v1/failures/0123456789abcdef", ConsoleRole.Admin)).StatusCode);
        Assert.Contains(ConsoleOperations.All(app.Services), o => o.ToolName == "failure_show");
    }

    [Fact]
    public void The_console_writes_the_same_failure_entry_as_every_service()
    {
        var (detail, entry) = DbDataKit.Testing.Suite.SameFailure.Write(app.Services);

        Assert.Equal(DbDataKit.Testing.Suite.SameFailure.Expected, entry);
        Assert.Equal(detail.Id, app.Services.GetRequiredService<IFailureDetails>().Find(detail.Id)?.Id);
    }
}
