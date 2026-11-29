using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Hosting.Startup;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The development flag (<c>server run --development</c>): on a loopback listener a request without a session is the development administrator, made at
/// the first start with the role admin, and the status the web app reads says the console is in development mode; a listener that is not loopback
/// refuses the start, naming the flag; without the flag nothing changes.
/// </summary>
public sealed class ConsoleDevelopmentModeTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("dbdk-dev-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_directory, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp */ }
    }

    private async Task<(WebApplication App, HttpClient Http)> StartAsync(bool development)
    {
        var app = ConsoleHost.Build(new ConsoleSettings(_directory, new Uri("https://localhost:0")) { Development = development }, ConsoleHost.Certificate(_directory), _ => { },
            webRoot: Path.Combine(_directory, "none"));
        await app.StartAsync();
        return (app, new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { BaseAddress = new Uri(app.Urls.First()) });
    }

    [Fact]
    public async Task With_the_flag_a_request_without_a_session_is_the_development_administrator()
    {
        var (app, http) = await StartAsync(development: true);
        await using (app)
        using (http)
        {
            var status = JsonNode.Parse(await http.GetStringAsync("/api/auth/status"))!;
            Assert.True((bool)status["authenticated"]!);
            Assert.Equal((DevelopmentAdministrator.Id, DevelopmentAdministrator.Name, "Admin"), ((string)status["userId"]!, (string)status["displayName"]!, (string)status["role"]!));
            Assert.True((bool)status["development"]!);

            // an administrator's page answers, and the person is the console's own user
            var users = await http.GetAsync("/api/users");
            Assert.Equal(HttpStatusCode.OK, users.StatusCode);
            Assert.Contains(DevelopmentAdministrator.Name, await users.Content.ReadAsStringAsync());
            // a session that does not resolve is the same person, not a refusal
            using var forged = new HttpRequestMessage(HttpMethod.Get, "/api/users");
            forged.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}=forged");
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(forged)).StatusCode);
            // nobody redeems a first-run invitation
            Assert.False(File.Exists(Path.Combine(_directory, "FIRST-RUN.txt")));
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task Without_the_flag_nothing_changes()
    {
        var (app, http) = await StartAsync(development: false);
        await using (app)
        using (http)
        {
            var status = JsonNode.Parse(await http.GetStringAsync("/api/auth/status"))!;
            Assert.False((bool)status["authenticated"]!);
            Assert.False((bool)status["development"]!);
            Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync("/api/users")).StatusCode);
            await app.StopAsync();
        }
    }

    [Fact]
    public async Task With_the_flag_a_listener_that_is_not_loopback_refuses_the_start_naming_the_flag()
    {
        var (output, error) = (new StringWriter(), new StringWriter());

        var exit = await ConsoleCli.Router(_ => null).RunAsync(["server", "run", "--repo", _directory, "--listen", "https://0.0.0.0:0", DevelopmentFlag.Flag],
            new CliContext(output, error, TextReader.Null));

        Assert.NotEqual(0, exit);
        var text = File.ReadAllText(SuiteServices.Console.FailureFileIn(SuiteServices.LogsRootFor(SuiteServices.Console, _directory)));
        Assert.Contains("failed at the folder step", text);
        Assert.Contains("https://0.0.0.0:0, which is not a loopback address", text);
        Assert.Contains("Flag: --development", text);
        Assert.Contains("--development", error.ToString());
        Assert.DoesNotContain("The console is on", output.ToString());
    }
}
