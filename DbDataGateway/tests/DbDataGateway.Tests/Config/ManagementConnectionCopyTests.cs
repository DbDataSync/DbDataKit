using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Web.Trust;

namespace DbDataGateway.Tests.Config;

/// <summary>The console's connections handed to the Gateway through the management API, kept in the group's state for its alerts.</summary>
public sealed partial class ManagementTests
{
    [Fact]
    public async Task An_administrator_hands_the_gateway_a_connection_which_it_keeps_checks_and_removes()
    {
        Write(DbDataGateway.Server.Management.GatewayOutbound.FileName, "schema: gateway-outbound/1\noutbound:\n  - tcp://s:1433\n");
        await StartAsync();
        var server = await PairAsync();
        const string path = "/api/v1/connection-copies/ops-hook";
        var definition = "schema: connection/2\nkind: http\nname: ops-hook\nendpoint: \"https://hooks.example.invalid/in\"\nwebhook: { format: signed }\nsign_in: { method: signed_webhook, key_secret: \"vault:team/hooks#signing\", name: X-Signature }\n";
        var body = new JsonObject { ["definition"] = definition }.ToJsonString();

        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(server, HttpMethod.Put, path, ServerRole.Viewer, body)).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await CallAsync(server, HttpMethod.Put, path, ServerRole.Admin, new JsonObject { ["definition"] = "nothing: true\n" }.ToJsonString())).StatusCode);
        var put = await CallAsync(server, HttpMethod.Put, path, ServerRole.Admin, body);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        var copy = Assert.Single((await GetJson(server, "/api/v1/connection-copies"))["copies"]!.AsArray())!;
        Assert.Equal(definition, (string)copy["definition"]!);
        var secret = Assert.Single(copy["secrets"]!.AsArray())!;
        Assert.False((bool)secret["resolves"]!);                                                          // no vault connection `team` is here
        Assert.Contains("hooks.example.invalid:443", (string)copy["refused"]!);

        Assert.Equal(HttpStatusCode.OK, (await CallAsync(server, HttpMethod.Delete, path, ServerRole.Admin, null)).StatusCode);
        Assert.Empty((await GetJson(server, "/api/v1/connection-copies"))["copies"]!.AsArray());
    }
}
