using System.Net;
using System.Text.Json.Nodes;
using DbDataGateway.Server.Management;
using DbDataKit.Outbound;
using DbDataKit.Web.Trust;

namespace DbDataGateway.Tests.Config;

/// <summary>The Gateway's outbound list through the management API: stored in gateway/outbound.yaml, used by its gate at once, a refusal written to its management audit.</summary>
public sealed partial class ManagementTests
{
    [Fact]
    public async Task An_administrator_stores_the_outbound_list_which_the_gate_uses_at_once_and_a_refusal_is_audited()
    {
        await StartAsync();
        var server = await PairAsync();
        var gate = app.Services.GetRequiredService<GatewayOutboundParts>().Gate;
        gate.Check("source.connect", "db.example.invalid", 5432);                                          // no list: every destination

        var empty = await GetJson(server, "/api/v1/outbound");
        Assert.False((bool)empty["restricted"]!);
        Assert.Null(empty["entries"]);

        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(server, HttpMethod.Put, "/api/v1/outbound", ServerRole.Viewer, """{"entries": ["https://login.example.invalid"]}""")).StatusCode);
        var wrong = await CallAsync(server, HttpMethod.Put, "/api/v1/outbound", ServerRole.Admin, """{"entries": ["ftp://files.example.invalid"]}""");
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Contains("ftp://files.example.invalid", await wrong.Content.ReadAsStringAsync());
        Assert.False(File.Exists(Path.Combine(ConfigDirectory, "gateway", "outbound.yaml")));

        var saved = await CallAsync(server, HttpMethod.Put, "/api/v1/outbound", ServerRole.Admin, """{"entries": ["https://login.example.invalid"]}""");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var answer = JsonNode.Parse(await saved.Content.ReadAsStringAsync())!;
        Assert.True((bool)answer["restricted"]!);
        Assert.Equal(["https://login.example.invalid"], answer["entries"]!.AsArray().Select(e => (string)e!));
        Assert.StartsWith("schema: gateway-outbound/1", File.ReadAllText(Path.Combine(ConfigDirectory, "gateway", "outbound.yaml")));

        gate.Check("identity.sign-in", "login.example.invalid", 443);
        Assert.Throws<OutboundRefusedException>(() => gate.Check("source.connect", "db.example.invalid", 5432));
        var audit = DbDataKit.State.Api.StateAuditLog.Management(app.Services.GetRequiredService<DbDataKit.State.StateDatabase>(), DbDataGateway.Server.State.GatewayState.ServiceId).Read(50);
        Assert.Contains(audit, e => e.Command == "outbound.set" && e.Outcome == "ok");
        var refused = Assert.Single(audit, e => e.Command == DbDataKit.State.Api.ManagementOutboundAudit.Command);
        Assert.Contains("db.example.invalid:5432", refused.Target);
        Assert.Contains("source.connect", refused.Outcome);

        var check = await CallAsync(server, HttpMethod.Post, "/api/v1/outbound/check", ServerRole.Admin, """{"entries": []}""");
        Assert.Equal(HttpStatusCode.OK, check.StatusCode);
        Assert.Empty(JsonNode.Parse(await check.Content.ReadAsStringAsync())!["cut_off"]!.AsArray());
    }

    [Fact]
    public async Task An_outbound_line_left_in_server_yaml_stops_the_start_naming_where_the_list_lives()
    {
        Write("server.yaml", "schemaVersion: 2\ntls: { mode: selfSigned }\noutbound:\n  - https://login.example.invalid\n");
        var refused = Assert.ThrowsAny<Exception>(() => TestGateway.Build([$"--Gateway:DataDirectory={dataDirectory}", "--Gateway:FlightSql:Listen=https://127.0.0.1:0", "--Gateway:Management:Enabled=false"]));
        Assert.Contains("gateway/outbound.yaml", refused.Message);
        Assert.Contains("server.yaml", refused.Message);
        await Task.CompletedTask;
    }

    [Fact]
    public void A_list_file_that_does_not_read_is_refused_by_the_part_check_naming_the_file()
    {
        Assert.Null(GatewayOutbound.Check("schema: gateway-outbound/1\noutbound: []\n", "gateway/outbound.yaml"));
        Assert.Contains("gateway/outbound.yaml", GatewayOutbound.Check("schema: gateway-outbound/1\noutbound:\n  - ftp://x.invalid\n", "gateway/outbound.yaml"));
    }
}
