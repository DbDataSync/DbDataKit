using System.Net;
using System.Text.Json.Nodes;
using DbDataKit.Web.Trust;
using EngineNames = DbDataKit.Dialect.EngineNames;

namespace DbDataGateway.Tests.Config;

/// <summary>The group's host-name list through the management API, and the overview that names every listener with its addresses and the list.</summary>
public sealed partial class ManagementTests
{
    [Fact]
    public async Task An_administrator_saves_the_host_name_list_and_reads_it_back_with_a_warning_for_a_name_that_does_not_reach_this_gateway()
    {
        await StartAsync();
        var server = await PairAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await CallAsync(server, HttpMethod.Get, "/api/v1/host-names", ServerRole.Viewer)).StatusCode);

        var empty = await GetJson(server, "/api/v1/host-names");
        Assert.Empty(empty["names"]!.AsArray());
        Assert.Null(empty["signInHost"]);

        var refused = await CallAsync(server, HttpMethod.Put, "/api/v1/host-names", ServerRole.Admin, """{"names": [{"name": "data.example.invalid"}], "signInHost": "other.example.invalid"}""");
        Assert.Equal(HttpStatusCode.BadRequest, refused.StatusCode);
        Assert.Contains("not on the list", await refused.Content.ReadAsStringAsync());

        var saved = await CallAsync(server, HttpMethod.Put, "/api/v1/host-names", ServerRole.Admin,
            """{"names": [{"name": "data.example.invalid"}, {"name": "*.apps.example.invalid"}], "signInHost": "data.example.invalid", "defaultAppHost": "data.example.invalid"}""");
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        var answer = JsonNode.Parse(await saved.Content.ReadAsStringAsync())!;
        Assert.Equal(["data.example.invalid", "*.apps.example.invalid"], answer["names"]!.AsArray().Select(n => (string)n!["name"]!));
        // `.invalid` never resolves: the name is saved, with a warning that says so
        Assert.Contains(answer["warnings"]!.AsArray(), w => (string?)w!["name"] == "data.example.invalid" && ((string)w["problem"]!).Contains("does not resolve", StringComparison.Ordinal));

        var read = await GetJson(server, "/api/v1/host-names");
        Assert.Equal("data.example.invalid", (string)read["signInHost"]!);
        Assert.Equal("data.example.invalid", (string)read["defaultAppHost"]!);
        Assert.Contains(DbDataKit.State.Api.StateAuditLog.Management(app.Services.GetRequiredService<DbDataKit.State.StateDatabase>(), DbDataGateway.Server.State.GatewayState.ServiceId).Read(50), e => e.Command == "host-names set");
    }

    [Fact]
    public async Task A_default_app_host_an_instance_is_bound_to_is_saved_with_a_warning_and_another_name_has_none()
    {
        await StartAsync(extra: ["--Gateway:Modules:0=apps", $"--Gateway:Apps:Listen=https://127.0.0.1:{FreePort()}", "--Gateway:Apps:Home:Authority=https://home.example.invalid", "--Gateway:Apps:Home:ClientId=apps"]);
        var server = await PairAsync();
        const string Names = """{"names": [{"name": "portal.example.invalid"}, {"name": "apps.example.invalid"}], "defaultAppHost": "portal.example.invalid"}""";
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(server, HttpMethod.Put, "/api/v1/host-names", ServerRole.Admin, Names)).StatusCode);
        File.WriteAllText(Path.Combine(ConfigDirectory, DbDataKit.Apps.HostBindings.FileName),
            DbDataKit.Apps.HostBindings.ToFile(new DbDataKit.Apps.HostBindingList([new DbDataKit.Apps.HostBinding("portal.example.invalid", "hub")])));

        static bool Warned(JsonNode answer) => answer["warnings"]!.AsArray().Any(w => ((string)w!["problem"]!).Contains("'hub' is bound to it", StringComparison.Ordinal));
        var saved = await CallAsync(server, HttpMethod.Put, "/api/v1/host-names", ServerRole.Admin, Names);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.True(Warned(JsonNode.Parse(await saved.Content.ReadAsStringAsync())!));
        Assert.True(Warned(await GetJson(server, "/api/v1/host-names")));

        var moved = await CallAsync(server, HttpMethod.Put, "/api/v1/host-names", ServerRole.Admin, Names.Replace("\"defaultAppHost\": \"portal", "\"defaultAppHost\": \"apps"));
        Assert.False(Warned(JsonNode.Parse(await moved.Content.ReadAsStringAsync())!));
    }

    [Fact]
    public async Task The_overview_names_every_listener_with_its_addresses_and_the_host_name_list()
    {
        var publicPort = FreePort();
        var storePort = FreePort();
        await StartAsync(extra: [$"--Gateway:Public:Listen=https://127.0.0.1:{publicPort}", "--Gateway:Modules:0=flightsql", "--Gateway:Modules:1=store", $"--Gateway:Store:Listen=https://127.0.0.1:{storePort}"]);
        var server = await PairAsync();
        Assert.Equal(HttpStatusCode.OK, (await CallAsync(server, HttpMethod.Put, "/api/v1/host-names", ServerRole.Admin,
            """{"names": [{"name": "data.example.invalid"}], "signInHost": "data.example.invalid", "publicPort": 443}""")).StatusCode);

        var overview = JsonNode.Parse(await (await CallAsync(server, HttpMethod.Get, "/api/v1/overview", ServerRole.Viewer)).Content.ReadAsStringAsync())!;
        Assert.Equal([$"https://127.0.0.1:{publicPort}"], overview["public"]!["listen"]!.AsArray().Select(a => (string)a!));
        Assert.Equal([$"https://127.0.0.1:{managementPort}"], overview["management"]!["listen"]!.AsArray().Select(a => (string)a!));
        Assert.Single(overview[EngineNames.FlightSql]!["listen"]!.AsArray());
        Assert.Equal([$"https://127.0.0.1:{storePort}"], overview["store"]!["listen"]!.AsArray().Select(a => (string)a!));
        Assert.Null(overview["views"]);                                                  // a module that is off, or on the public listener, has no line of its own
        var names = overview["public"]!["hostNames"]!;
        Assert.Equal("data.example.invalid", (string)names["names"]![0]!["name"]!);
        Assert.Equal("data.example.invalid", (string)names["signInHost"]!);
        Assert.Equal(443, (int)names["publicPort"]!);
    }
}
