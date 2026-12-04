using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using DbDataKit.Hosting.Startup;
using DbDataKit.Identity;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using DbDataGateway.Server.Configuration;
using DbDataGateway.Server.Hosting;
using DbDataGateway.Tests.Support;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataGateway.Tests.Config;

/// <summary>
/// The development flag (<c>Gateway:Development</c>, which <c>server run --development</c> sets): on loopback listeners a request to the <c>mcp</c> module
/// without credentials is the development administrator, made in the identity home at the start with every role on this server, and their personal access
/// token is in <c>development-token</c> in the data folder; a listener that is not loopback refuses the start, naming the flag; without the flag a request
/// without credentials is refused.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed class DevelopmentModeTests : IAsyncLifetime
{
    private readonly string dataDirectory = Path.Combine(Path.GetTempPath(), "dbgateway-dev-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication? app;

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var p = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return p;
    }

    public ValueTask InitializeAsync()
    {
        var config = GatewayConfigFile.DirectoryIn(dataDirectory);
        Directory.CreateDirectory(config);
        File.WriteAllText(Path.Combine(config, "server.yaml"), "schemaVersion: 2\ntls: { mode: selfSigned }\n");
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (app is not null) { await app.StopAsync(); await app.DisposeAsync(); }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        TestFolder.Delete(dataDirectory);
    }

    private Dictionary<string, string?> Settings(bool development, int port, string flight = "https://127.0.0.1:0") => new()
    {
        ["Gateway:DataDirectory"] = dataDirectory, ["Gateway:Management:Enabled"] = "false", ["Gateway:Modules:0"] = "mcp", ["Gateway:FlightSql:Listen"] = flight,
        ["Gateway:Mcp:Listen"] = $"https://127.0.0.1:{port}", ["Gateway:Development"] = development ? "true" : "false",
    };

    private async Task<HttpClient> StartAsync(bool development)
    {
        var port = FreePort();
        var settings = Settings(development, port);
        app = GatewayHost.Build([], b => b.Configuration.AddInMemoryCollection(settings));
        await app.StartAsync();
        return new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true }) { BaseAddress = new Uri($"https://127.0.0.1:{port}") };
    }

    private static async Task<HttpStatusCode> ApprovalsAsync(HttpClient http, string? token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/mcp/approvals");
        if (token is not null) request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
        return (await http.SendAsync(request)).StatusCode;
    }

    private static async Task<(HttpStatusCode Status, JsonNode? Body)> ToolsAsync(HttpClient http)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", Encoding.UTF8, "application/json"),
        };
        var response = await http.SendAsync(request);
        return (response.StatusCode, JsonNode.Parse(await response.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task With_the_flag_a_request_without_credentials_is_the_development_administrator_and_their_token_is_in_the_data_folder()
    {
        using var http = await StartAsync(development: true);

        var (status, tools) = await ToolsAsync(http);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.NotNull(tools!["result"]!["tools"]);
        // listing approval requests needs the approver or admin role: the person holds every role on this server
        Assert.Equal(HttpStatusCode.OK, await ApprovalsAsync(http, null));

        var state = app!.Services.GetRequiredService<StateDatabase>();
        var user = Assert.IsType<UserRecord>(new IdentityUserStore(state).Get(DevelopmentAdministrator.Id));
        Assert.Equal(DevelopmentAdministrator.Name, user.DisplayName);
        var file = Path.Combine(dataDirectory, GatewayDevelopment.TokenFile);
        var token = File.ReadAllText(file).Trim();
        Assert.Equal(DevelopmentAdministrator.Id, new AccessTokens(state, new IdentityUserStore(state)).VerifyBearer(token)?.Id);
        Assert.Equal(HttpStatusCode.OK, await ApprovalsAsync(http, token));
        Assert.Equal(HttpStatusCode.Unauthorized, await ApprovalsAsync(http, "ddk_0000000000000000_wrong"));
        if (!OperatingSystem.IsWindows()) Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(file));

        // a second start keeps the token that still signs the person in
        await app.StopAsync();
        await app.DisposeAsync();
        app = null;
        using var again = await StartAsync(development: true);
        Assert.Equal(token, File.ReadAllText(file).Trim());
    }

    [Fact]
    public async Task Without_the_flag_a_request_without_credentials_is_refused()
    {
        using var http = await StartAsync(development: false);

        Assert.Equal(HttpStatusCode.Unauthorized, (await ToolsAsync(http)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, await ApprovalsAsync(http, null));
        Assert.False(File.Exists(Path.Combine(dataDirectory, GatewayDevelopment.TokenFile)));
        Assert.Null(new IdentityUserStore(app!.Services.GetRequiredService<StateDatabase>()).Get(DevelopmentAdministrator.Id));
    }

    [Fact]
    public void With_the_flag_a_listener_that_is_not_loopback_refuses_the_start_naming_the_flag()
    {
        var settings = Settings(development: true, FreePort(), flight: "https://0.0.0.0:0");

        var refused = Assert.Throws<StartupStepException>(() => GatewayHost.Build([], b => b.Configuration.AddInMemoryCollection(settings)));

        Assert.Equal(StartupStep.Folder, refused.Step);
        Assert.Contains("https://0.0.0.0:0, which is not a loopback address", refused.Message);
        Assert.Contains("--development", refused.Message);
    }

    [Fact]
    public void With_the_flag_the_listeners_nobody_gave_an_address_take_loopback_addresses()
    {
        var options = new GatewayOptions { Development = true };

        var choice = GatewayListeners.Choose(options, [], canBind: (_, _) => true);

        Assert.NotEmpty(choice.Chosen);
        Assert.All(choice.Chosen, c => Assert.True(DevelopmentFlag.IsLoopback(c.Url.ToUri()), c.Url.ToString()));
    }
}
