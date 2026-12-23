using Microsoft.Extensions.DependencyInjection;
using DbDataKit.Testing.State;
using System.Net;
using DbDataKit.Telemetry;
using DbDataKit.Web.Trust;
using DbDataWorkspace.Server;
using Microsoft.AspNetCore.Builder;

namespace DbDataWorkspace.Tests;

/// <summary>Plan 22a GP28: the Workspace server with <c>telemetry: enabled</c> makes a span for a request and counts it; the token the call carries is in no attribute; off, nothing is made.</summary>
public sealed class WorkspaceTelemetryTests : IAsyncLifetime
{
    private readonly string directory = Directory.CreateTempSubdirectory("ddw-telemetry-").FullName;
    private readonly TestStateDatabase state = TestStateDatabase.Create();
    private readonly DbDataKit.Testing.Suite.TestSuiteConsole console = new();

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync()
    {
        state.Dispose();
        console.Dispose();
        try { Directory.Delete(directory, true); } catch (IOException) { }
        return ValueTask.CompletedTask;
    }

    private async Task<(WebApplication App, HttpClient Http, string Token)> StartAsync(bool telemetry)
    {
        if (telemetry) File.WriteAllText(Path.Combine(directory, "server.yaml"), "telemetry:\n  enabled: true\n  endpoint: http://127.0.0.1:1\n");
        var settings = new WorkspaceSettings(directory, new Uri("https://127.0.0.1:0")) { State = state.ResolvedSettings };
        var app = WorkspaceServer.Build(settings, WorkspaceServer.Certificate(directory), _ => { });
        var instance = WorkspaceServer.InstanceId(directory, state.ResolvedSettings);
        await console.AdmitAsync(app.Services.GetRequiredService<SuiteTrustService>().Folder, DbDataKit.Trust.SuiteKinds.Workspace, null, instance, ServerRole.Viewer);
        await app.StartAsync();
        var http = new HttpClient(await console.HandlerAsync(DbDataKit.Trust.SuiteKinds.Workspace, null)) { BaseAddress = new Uri(app.Urls.First()) };
        return (app, http, console.Token(instance, "ada", ServerRole.Viewer, "Ada"));
    }

    [Fact]
    public async Task On_a_request_is_a_span_and_a_counter_and_the_token_is_nowhere()
    {
        using var capture = TelemetryCapture.Start();
        var (app, http, token) = await StartAsync(telemetry: true);
        await using var _ = app;
        using var __ = http;
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/info?q=QUERY-SENTINEL-77");
        request.Headers.TryAddWithoutValidation(ManagementAuthentication.TokenHeader, token);
        using var response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        capture.Flush(app.Services);

        var span = Assert.Single(capture.Spans, s => (string?)s.GetTagItem("http.route") == "/api/v1/info");
        Assert.Equal("dbdatakit-workspace", span.GetTagItem(HostTelemetry.ProductTag));
        Assert.True(capture.Sum("dbdatakit.http.server.requests", (HostTelemetry.ProductTag, "dbdatakit-workspace"), ("http.route", "/api/v1/info")) >= 1);
        var everything = string.Join('\n', capture.AllAttributes());
        Assert.DoesNotContain(token, everything);
        Assert.DoesNotContain("QUERY-SENTINEL", everything);
        await app.StopAsync();
    }

    [Fact]
    public async Task Off_makes_no_span()
    {
        using var capture = TelemetryCapture.Start();
        var (app, http, token) = await StartAsync(telemetry: false);
        await using var _ = app;
        using var __ = http;
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/info");
        request.Headers.TryAddWithoutValidation(ManagementAuthentication.TokenHeader, token);
        using var response = await http.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(app.Services.GetService(typeof(OpenTelemetry.Trace.TracerProvider)));
        Assert.Empty(capture.Spans);
        await app.StopAsync();
    }
}
