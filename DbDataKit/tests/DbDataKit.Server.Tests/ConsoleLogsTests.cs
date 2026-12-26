using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using DbDataKit.Failures;
using DbDataKit.Server;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Server.Tests;

/// <summary>The Logs screen's routes: the console's own log through its operations, a managed server's through the relay as the person.</summary>
public sealed class ConsoleLogsTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-console-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<(string Path, string? Token, string Body)> serverCalls = [];
    private WebApplication app = null!;
    private HttpClient http = null!;
    private PairableServer server = null!;
    private string admin = null!;
    private string viewer = null!;

    public async ValueTask InitializeAsync()
    {
        server = await PairableServer.StartAsync(product: ServerProducts.Runner, instanceId: "runner-logs", map: a =>
            a.MapPost("/api/v1/operations/{noun}/{verb}", async (string noun, string verb, HttpContext context) =>
            {
                var body = await new StreamReader(context.Request.Body).ReadToEndAsync();
                lock (serverCalls) serverCalls.Add(($"{noun} {verb}", context.Request.Headers[ManagementAuthentication.TokenHeader].ToString(), body));
                return Results.Json(new { entries = Array.Empty<object>(), total = 0, counts = Array.Empty<object>() });
            }));
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0")), ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
        await app.StartAsync();
        http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(app.Urls.First()) };
        admin = TestPeople.Session(app.Services, "Omar", ConsoleRole.Admin);
        viewer = TestPeople.Session(app.Services, "Ana", ConsoleRole.Viewer);
        await server.JoinAsync(app, ServerRole.Admin, "Runner logs");
    }

    public async ValueTask DisposeAsync()
    {
        http.Dispose();
        await app.StopAsync();
        await app.DisposeAsync();
        await server.DisposeAsync();
        TestFolders.Delete(directory);
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> Call(HttpMethod method, string path, string session, object? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        if (body is not null) request.Content = JsonContent.Create(body);
        using var response = await http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length > 0 ? JsonNode.Parse(text) : null);
    }

    [Fact]
    public async Task An_administrator_finds_a_failure_of_the_console_by_its_id_and_raises_its_level_for_a_time()
    {
        var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("DbDataKit.Server.Sweep");
        var id = log.Fail(new InvalidOperationException("column \"regoin\" does not exist"), "a pass of the sweep", app.Services.GetRequiredService<IFailureDetails>()).Id;

        var found = await Call(HttpMethod.Post, "/api/logs/console/search", admin, new { failure = $"  {id}" });
        Assert.Equal(HttpStatusCode.OK, found.Status);
        var entry = Assert.Single(found.Body!["entries"]!.AsArray())!;
        Assert.Equal(id, (string)entry["failure"]!);
        Assert.Contains("regoin", (string)entry["exception"]!, StringComparison.Ordinal);
        Assert.Equal(id, (string)(await Call(HttpMethod.Get, $"/api/logs/console/failures/{id}", admin)).Body!["id"]!);

        var raised = await Call(HttpMethod.Post, "/api/logs/console/levels", admin, new { level = "debug", @for = "10m", category = "DbDataKit.Server" });
        Assert.Equal(HttpStatusCode.OK, raised.Status);
        var level = Assert.Single(raised.Body!["set"]!.AsArray())!;
        Assert.Equal(("DbDataKit.Server", "debug"), ((string)level["category"]!, (string)level["level"]!));
        Assert.True(log.IsEnabled(LogLevel.Debug));
        Assert.Single((await Call(HttpMethod.Get, "/api/logs/console/levels", admin)).Body!["set"]!.AsArray());
        Assert.Empty((await Call(HttpMethod.Delete, "/api/logs/console/levels?category=DbDataKit.Server", admin)).Body!["set"]!.AsArray());
        Assert.False(log.IsEnabled(LogLevel.Debug));

        // a viewer is told the id and gives it to an administrator: the log, the detail and the level are not theirs
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(HttpMethod.Post, "/api/logs/console/search", viewer, new { failure = id })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(HttpMethod.Post, "/api/logs/console/levels", viewer, new { level = "debug", @for = "10m" })).Status);
    }

    [Fact]
    public async Task A_servers_log_is_searched_through_its_own_operation_as_the_person()
    {
        var found = await Call(HttpMethod.Post, "/api/logs/runner-logs/search", admin, new { failure = "7f3a2c" });
        Assert.Equal(HttpStatusCode.OK, found.Status);
        var call = Assert.Single(serverCalls);
        Assert.Equal("log search", call.Path);
        Assert.Contains("7f3a2c", call.Body, StringComparison.Ordinal);
        Assert.False(string.IsNullOrEmpty(call.Token));
        Assert.Equal(HttpStatusCode.NotFound, (await Call(HttpMethod.Post, "/api/logs/no-such-server/search", admin, new { })).Status);
    }

    [Fact]
    public async Task An_administrator_keeps_the_consoles_level_in_logs_yml_and_the_console_takes_it_without_a_restart()
    {
        var book = app.Services.GetRequiredService<DbDataKit.Logs.LogBook>();
        var read = await Call(HttpMethod.Get, "/api/logs/console/settings", admin);
        Assert.Equal(HttpStatusCode.OK, read.Status);
        Assert.Equal(("logs.yml", "information", 14), ((string)read.Body!["file"]!, (string)read.Body!["level"]!, (int)read.Body!["keepDays"]!));

        var kept = await Call(HttpMethod.Put, "/api/logs/console/settings", admin, new { level = "warning", keep_days = 30 });
        Assert.Equal(HttpStatusCode.OK, kept.Status);
        Assert.Equal(("warning", 30), ((string)kept.Body!["level"]!, (int)kept.Body!["keepDays"]!));
        Assert.Contains("level: warning", File.ReadAllText(Path.Combine(directory, "logs.yml")), StringComparison.Ordinal);
        var commit = Assert.Single(app.Services.GetRequiredService<ConsoleConfigRepository>().History("logs.yml", 10));
        Assert.Equal("Omar", commit.AuthorName);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, book.Levels.Start);
        Assert.Equal(30, book.Settings.KeepDays);

        Assert.Equal(HttpStatusCode.BadRequest, (await Call(HttpMethod.Put, "/api/logs/console/settings", admin, new { level = "loud" })).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await Call(HttpMethod.Put, "/api/logs/console/settings", viewer, new { level = "debug" })).Status);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, book.Levels.Start);
    }

    [Fact]
    public async Task An_administrator_keeps_a_runner_groups_level_in_its_runner_yaml_in_their_name()
    {
        var kept = await Call(HttpMethod.Put, "/api/logs/runner-logs/settings", admin, new { level = "warning" });
        Assert.Equal(HttpStatusCode.OK, kept.Status);
        Assert.Equal(("servers/runner-logs/runner.yaml", "warning", 14), ((string)kept.Body!["file"]!, (string)kept.Body!["level"]!, (int)kept.Body!["keepDays"]!));
        var text = File.ReadAllText(Path.Combine(directory, "servers", "runner-logs", "runner.yaml"));
        Assert.Null(DbDataKit.Runner.Api.RunnerGroupConfig.Check(text, "runner.yaml"));
        Assert.Contains("level: warning", text, StringComparison.Ordinal);
        Assert.DoesNotContain("keep_days", text, StringComparison.Ordinal);
        var commit = app.Services.GetRequiredService<ConsoleConfigRepository>().History("servers/runner-logs/runner.yaml", 1)[0];
        Assert.Equal(("Omar", "Keep Runner logs's log at warning for 14 days"), (commit.AuthorName, commit.Message.Trim()));
        Assert.Equal("warning", (string)(await Call(HttpMethod.Get, "/api/logs/runner-logs/settings", viewer)).Body!["level"]!);
        Assert.Equal(HttpStatusCode.BadRequest, (await Call(HttpMethod.Get, "/api/logs/no-such-server/settings", admin)).Status);
    }

    [Fact]
    public void A_logs_section_left_in_settings_yaml_stops_the_start_naming_logs_yml()
    {
        var other = Path.Combine(Path.GetTempPath(), "ddk-console-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(other);
        try
        {
            var settings = new ConsoleSettings(other, new Uri("https://localhost:0"));
            File.WriteAllText(settings.SettingsPath, "logs:\n  level: warning\n");
            var refused = Assert.Throws<DbDataKit.Logs.LogSettingsException>(() => TestConsole.Build(settings, ConsoleHost.Certificate(other), _ => { }, webRoot: Path.Combine(other, "none")));
            Assert.StartsWith("settings.yaml: the `logs:` section", refused.Message, StringComparison.Ordinal);
            Assert.Contains(ConsoleLogsFile.LogsKept, refused.Message, StringComparison.Ordinal);
        }
        finally { TestFolders.Delete(other); }
    }
}
