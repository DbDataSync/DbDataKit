using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.State;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>
/// The Zones section of the Trust policy screen (<c>GET api/trust/zones</c>, the operation <c>zone list</c>): each zone with where it keeps its
/// secrets and its OpenBao nodes, the one zone of a policy that names none, and a node's machine that has not joined. A viewer reads it.
/// </summary>
public sealed class TrustZonesApiTests : IAsyncLifetime
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "ddk-zones-" + Guid.NewGuid().ToString("N")[..8]);
    private WebApplication app = null!;
    private HttpClient http = null!;

    public async ValueTask InitializeAsync()
    {
        app = TestConsole.Build(new ConsoleSettings(directory, new Uri("https://localhost:0"), PublicUrl: new Uri("https://console.example.com:7800")),
            ConsoleHost.Certificate(directory), _ => { }, webRoot: Path.Combine(directory, "none"));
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

    private async Task<JsonNode> ZonesAsync()
    {
        var user = TestPeople.Create(app.Services, "Vic", ConsoleRole.Viewer);
        var request = new HttpRequestMessage(HttpMethod.Get, "/api/trust/zones");
        request.Headers.Add("Cookie", $"{ConsoleHost.Auth.SessionCookie}={TestPeople.Session(app.Services, user)}");
        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {text}");
        return JsonNode.Parse(text)!;
    }

    [Fact]
    public async Task A_policy_with_no_zones_has_one_whose_node_is_the_machine_setup_names()
    {
        var zone = Assert.Single((await ZonesAsync())["zones"]!.AsArray())!;
        Assert.Equal("main", (string?)zone["name"]);
        Assert.Equal("openbao", (string?)zone["provider"]);
        Assert.Empty(zone["nodes"]!.AsArray());

        Assert.True(app.Services.GetRequiredService<ConsoleSuiteTrust>().NameDefaultVaultNode("console.example.com").Written);
        var node = Assert.Single((await ZonesAsync())["zones"]!.AsArray()[0]!["nodes"]!.AsArray())!;
        Assert.Equal("console.example.com", (string?)node["machine"]);
        Assert.True((bool)node["consoleMachine"]!);
        // no host has joined under that name yet
        Assert.False((bool)node["joined"]!);
    }

    [Fact]
    public async Task Each_zone_shows_its_vault_and_whether_each_nodes_machine_has_joined()
    {
        Assert.Null(app.Services.GetRequiredService<ConsoleSuiteTrust>().SavePolicy("""
            schema: trust-policy/1
            zones:
              - name: work
                groups: [runner/eu]
                vault:
                  nodes:
                    - machine: console.example.com
                    - machine: runner-2.example.com
                    - machine: runner-3.example.com
              - name: cloud
                groups: [gateway/azure]
                vault: {provider: azure-key-vault}
            """));
        var zones = (await ZonesAsync())["zones"]!.AsArray();
        Assert.Equal(["work", "cloud"], zones.Select(z => (string?)z!["name"]));
        var nodes = zones[0]!["nodes"]!.AsArray();
        Assert.Equal(["console.example.com", "runner-2.example.com", "runner-3.example.com"], nodes.Select(n => (string?)n!["machine"]));
        Assert.Equal([false, false, false], nodes.Select(n => (bool)n!["joined"]!));
        Assert.Equal([true, false, false], nodes.Select(n => (bool)n!["consoleMachine"]!));
        Assert.Equal("azure-key-vault", (string?)zones[1]!["provider"]);
        Assert.Empty(zones[1]!["nodes"]!.AsArray());
    }
}
