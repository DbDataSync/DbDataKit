using System.Net;
using System.Text.Json.Nodes;
using DbDataGateway.Server.Management;
using DbDataKit.Outbound;
using DbDataKit.Web.Trust;
using EngineNames = DbDataKit.Dialect.EngineNames;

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

        // the list keeps the data source erp (Server=s, 1433), so it cuts nothing off
        var saved = await CallAsync(server, HttpMethod.Put, "/api/v1/outbound", ServerRole.Admin, """{"entries": ["https://login.example.invalid", "tcp://s:1433"]}""");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var answer = JsonNode.Parse(await saved.Content.ReadAsStringAsync())!;
        Assert.True((bool)answer["restricted"]!);
        Assert.Equal(["https://login.example.invalid", "tcp://s:1433"], answer["entries"]!.AsArray().Select(e => (string)e!));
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
        Assert.Equal("erp", (string)JsonNode.Parse(await check.Content.ReadAsStringAsync())!["cut_off"]![0]!["connection"]!);
    }

    /// <summary>
    /// The data sources against the list at the four points: a write on an unlisted host is refused naming it (an administrator is offered the entry to add, a publishing client is not), a
    /// connection string's host and port are stored in <c>address:</c>, a data source whose string names another address is flagged at the start (on the card, in health, in the audit) and
    /// refused when a query opens it, and a list that cuts one off is refused until it is confirmed.
    /// </summary>
    [Fact]
    public async Task The_data_sources_are_checked_against_the_list_when_written_loaded_listed_and_opened()
    {
        Write(GatewayOutbound.FileName, "schema: gateway-outbound/1\noutbound:\n  - tcp://s:1433\n  - tcp://pg01.example.invalid:5432\n  - tcp://pg09.example.invalid:5432\n");
        Write("connections/moved.yaml", "schema: connection/2\nname: moved\nengine: postgres\naddress: { host: pg01.example.invalid, port: 5432 }\nconnection_string: 'Host=pg09.example.invalid;Database=d'\n");
        await StartAsync();
        var server = await PairAsync();
        var audit = () => DbDataKit.State.Api.StateAuditLog.Management(app.Services.GetRequiredService<DbDataKit.State.StateDatabase>(), DbDataGateway.Server.State.GatewayState.ServiceId).Read(100);

        // loaded: the data source whose string names another address is flagged on the card, in health and in the audit, naming both
        var shown = await GetJson(server, "/api/v1/outbound");
        var moved = Assert.Single(shown["connections"]!.AsArray(), c => (string)c!["connection"]! == "moved")!;
        Assert.Equal("pg09.example.invalid:5432", (string)moved["destination"]!);
        Assert.Contains("pg01.example.invalid:5432", (string)moved["problem"]!);
        var health = await app.Services.GetServices<DbDataKit.Hosting.IReadinessProbe>().Single(p => p.Name == "outbound-data-sources").CheckAsync(CancellationToken.None);
        Assert.Equal(DbDataKit.Hosting.HealthStatus.Degraded, health.Status);
        Assert.Contains("moved", health.Detail);
        Assert.Contains(audit(), e => e.Command == GatewayOutbound.ConnectionCheckCommand && e.Target == "data-source moved");

        // opened: refused before it connects, naming both, and audited with the operation
        var principal = new DbDataGateway.Server.Auth.GatewayPrincipal("management", "management", ["*"]);
        var opened = Assert.Throws<Grpc.Core.RpcException>(() => app.Services.GetRequiredService<DbDataGateway.Server.Data.DataSourceCatalog>().Resolve(principal, "moved"));
        Assert.Equal(Grpc.Core.StatusCode.PermissionDenied, opened.StatusCode);
        Assert.Contains("pg09.example.invalid:5432", opened.Status.Detail);
        Assert.Contains(audit(), e => e.Command == DbDataKit.State.Api.ManagementOutboundAudit.Command && e.Outcome.Contains(GatewayOutbound.ConnectOperation, StringComparison.Ordinal) && e.Detail == "stored pg01.example.invalid:5432");

        // written: an unlisted host is refused naming it, the administrator is given the entry to add; nothing is written
        var unlisted = await CallAsync(server, HttpMethod.Put, "/api/v1/data-sources/sales", ServerRole.Admin, Put(Conn.Yaml("sales", EngineNames.Postgres, "Host=pg77.example.invalid;Database=d"), null));
        Assert.Equal(HttpStatusCode.Conflict, unlisted.StatusCode);
        var offer = JsonNode.Parse(await unlisted.Content.ReadAsStringAsync())!;
        Assert.Contains("pg77.example.invalid:5432", (string)offer["error"]!);
        Assert.Equal("tcp://pg77.example.invalid:5432", (string)offer["outbound"]!["entry"]!);
        Assert.False(File.Exists(Path.Combine(ConfigDirectory, "connections", "sales.yaml")));
        Assert.Contains(audit(), e => e.Command == DbDataKit.State.Api.ManagementOutboundAudit.Command && e.Target == "pg77.example.invalid:5432" && e.Outcome.Contains(GatewayOutbound.WriteOperation, StringComparison.Ordinal));
        var publisher = await PairPublisherAsync(build1);
        var published = await CallAsAsync(build1, publisher, HttpMethod.Put, "/api/v1/data-sources/sales", ServerRole.Publisher, Put(Conn.Yaml("sales", EngineNames.Postgres, "Host=pg77.example.invalid;Database=d"), null));
        Assert.Equal(HttpStatusCode.Forbidden, published.StatusCode);
        Assert.DoesNotContain("\"outbound\"", await published.Content.ReadAsStringAsync());

        // a listed host: saved, with the host and port the string names in its address
        var listed = await CallAsync(server, HttpMethod.Put, "/api/v1/data-sources/sales", ServerRole.Admin, Put(Conn.Yaml("sales", EngineNames.Postgres, "Host=pg01.example.invalid;Database=d"), null));
        Assert.Equal(HttpStatusCode.OK, listed.StatusCode);
        var stored = DbDataKit.Connections.ConnectionDefinitionLoader.LoadDatabaseFile(Path.Combine(ConfigDirectory, "connections", "sales.yaml")).Definition!;
        Assert.Equal(("pg01.example.invalid", 5432), (stored.Address!.Host, stored.Address.Port));

        // listed: a list without pg01 would cut off sales (and moved, which stores it) and is refused until confirmed
        var cut = await CallAsync(server, HttpMethod.Put, "/api/v1/outbound", ServerRole.Admin, """{"entries": ["tcp://s:1433", "tcp://pg09.example.invalid:5432"]}""");
        Assert.Equal(HttpStatusCode.Conflict, cut.StatusCode);
        Assert.Contains("sales", await cut.Content.ReadAsStringAsync());
        var confirmed = await CallAsync(server, HttpMethod.Put, "/api/v1/outbound", ServerRole.Admin, """{"entries": ["tcp://s:1433", "tcp://pg09.example.invalid:5432"], "confirm": true}""");
        Assert.Equal(HttpStatusCode.OK, confirmed.StatusCode);
        Assert.Contains(JsonNode.Parse(await confirmed.Content.ReadAsStringAsync())!["connections"]!.AsArray(), c => (string)c!["connection"]! == "sales");
        Assert.Contains(audit(), e => e.Command == GatewayOutbound.ConnectionCheckCommand && e.Target == "data-source sales");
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
