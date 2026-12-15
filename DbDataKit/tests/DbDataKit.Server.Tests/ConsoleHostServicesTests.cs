using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using DbDataKit.Host;
using DbDataKit.Secrets.Store;
using DbDataKit.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The posture page's list of what the host service runs: a real console host asks a fake host API, served on a socket of the test's own as the relay
/// in the console's container serves it, for the health of every service, and lists each with its image's digest and why the host did not start it.
/// </summary>
public sealed class ConsoleHostServicesTests : IAsyncDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "ddk-host-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly CancellationTokenSource _stop = new();
    private WebApplication? _app;
    private HttpClient? _http;

    private const string RefusedFolder = "The gateway's host folder /var/lib/dbdatakit/services/gateway has mode 0777, which lets other accounts write in it";

    private static HostApi FakeHost() => new(_ => new byte[32])
    {
        Statuses = _ => Task.FromResult<IReadOnlyList<ServiceStatus>>(
        [
            new ServiceStatus("console", "c1", ServiceContainerState.Running, "healthy", null) { Image = "ghcr.io/example/dbdatakit-console@sha256:11aa" },
            new ServiceStatus("gateway", null, null, null, RefusedFolder) { Image = "ghcr.io/example/dbdatakit-gateway@sha256:22bb" },
            new ServiceStatus("runner", "c3", ServiceContainerState.Running, "unhealthy", null) { Image = "ghcr.io/example/dbdatakit-runner@sha256:33cc" },
            new ServiceStatus("workspace", "c4", ServiceContainerState.Exited, null, null) { Image = "ghcr.io/example/dbdatakit-workspace@sha256:44dd" },
        ]),
    };

    private async Task<string> StartConsoleAsync(string? endpoint)
    {
        Directory.CreateDirectory(_directory);
        var settings = new ConsoleSettings(_directory, new Uri("https://localhost:0"));
        _app = TestConsole.Build(settings, ConsoleHost.Certificate(_directory), _ => { }, webRoot: _directory,
            configure: s => s.AddSingleton(new ConsoleHostServices(endpoint, TimeSpan.FromSeconds(5))));
        await _app.StartAsync();
        _http = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true, UseCookies = false }) { BaseAddress = new Uri(_app.Urls.First()) };
        var user = _app.Services.GetRequiredService<IUserAccounts>().CreateUser("Viewer person", null, UserRole.Viewer);
        return _app.Services.GetRequiredService<ISessionStore>().Create(user.Id).Id;
    }

    private async Task<(HttpStatusCode Status, JsonNode? Body)> GetAsync(string? session)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/host/services");
        if (session is not null) request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={session}");
        using var response = await _http!.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, text.Length > 0 && response.StatusCode == HttpStatusCode.OK ? JsonNode.Parse(text) : null);
    }

    [Fact]
    public async Task The_console_lists_the_services_its_host_runs_with_their_digests_and_a_refused_folder()
    {
        if (OperatingSystem.IsWindows()) return;   // the host's endpoint is a Unix socket in a Linux container
        var session = await StartConsoleAsync(Serve(FakeHost(), "console"));

        var (status, view) = await GetAsync(session);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(view!["underHost"]!.GetValue<bool>());
        Assert.Null(view["problem"]);
        var rows = view["services"]!.AsArray().Select(r => r!.AsObject()).ToDictionary(r => (string)r["service"]!);
        Assert.Equal(["console", "gateway", "runner", "workspace"], rows.Keys.Order());
        Assert.Equal("sha256:11aa", (string?)rows["console"]["digest"]);
        Assert.Equal("running", (string?)rows["console"]["status"]);
        Assert.Equal("ghcr.io/example/dbdatakit-gateway@sha256:22bb", (string?)rows["gateway"]["image"]);
        Assert.Equal("sha256:22bb", (string?)rows["gateway"]["digest"]);
        Assert.Equal("refused", (string?)rows["gateway"]["status"]);
        Assert.Equal(RefusedFolder, (string?)rows["gateway"]["problem"]);
        Assert.Equal("unhealthy", (string?)rows["runner"]["status"]);
        Assert.Equal("stopped", (string?)rows["workspace"]["status"]);
        Assert.Equal("exited", (string?)rows["workspace"]["containerState"]);
        // a person must be signed in to read it
        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(null)).Status);
    }

    [Fact]
    public async Task A_console_outside_a_host_says_so()
    {
        var session = await StartConsoleAsync(null);

        var (status, view) = await GetAsync(session);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.False(view!["underHost"]!.GetValue<bool>());
        Assert.Empty(view["services"]!.AsArray());
    }

    [Fact]
    public async Task A_host_that_reports_no_health_gives_its_reason_instead_of_an_error()
    {
        if (OperatingSystem.IsWindows()) return;
        var session = await StartConsoleAsync(Serve(new HostApi(_ => new byte[32]), "console"));

        var (status, view) = await GetAsync(session);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.True(view!["underHost"]!.GetValue<bool>());
        Assert.Contains("lists no services", (string?)view["problem"]);
        Assert.Empty(view["services"]!.AsArray());
    }

    [Fact]
    public void A_row_takes_its_digest_from_the_image_and_one_word_from_its_state()
    {
        Assert.Equal(new HostServiceRow("state", "postgres@sha256:ab", "sha256:ab", "starting", "running", "starting", null),
            ConsoleHostServices.Row(new HostServiceHealth("state", "postgres@sha256:ab", "running", "starting", null)));
        Assert.Equal(new HostServiceRow("runner", "runner:latest", null, "not started", null, null, null),
            ConsoleHostServices.Row(new HostServiceHealth("runner", "runner:latest", null, null, null)));
    }

    // serves the host API on a socket of the test's own as the relay of the container of service does, and returns its endpoint
    private string Serve(HostApi api, string service)
    {
        Directory.CreateDirectory(_directory);
        var path = Path.Combine(_directory, "host.sock");
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(path));
        listener.Listen();
        var cancel = _stop.Token;
        _ = Task.Run(async () =>
        {
            using (listener)
                while (true)
                {
                    Socket accepted;
                    try
                    {
                        accepted = await listener.AcceptAsync(cancel);
                    }
                    catch (Exception e) when (e is OperationCanceledException or SocketException or ObjectDisposedException)
                    {
                        return;
                    }
                    _ = Task.Run(async () =>
                    {
                        using var _ = accepted;
                        await using var socket = new NetworkStream(accepted, ownsSocket: false);
                        await using var host = api.Accept(service);
                        try
                        {
                            await Task.WhenAny(socket.CopyToAsync(host, cancel), host.CopyToAsync(socket, cancel));
                        }
                        catch (Exception e) when (e is IOException or OperationCanceledException)
                        {
                            // the client closed its end
                        }
                    });
                }
        });
        return "unix:" + path;
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _http?.Dispose();
        if (_app is not null)
        {
            try { await _app.StopAsync(); } catch (ObjectDisposedException) { }
            await _app.DisposeAsync();
        }
        _stop.Dispose();
        TestFolders.Delete(_directory);
    }
}
