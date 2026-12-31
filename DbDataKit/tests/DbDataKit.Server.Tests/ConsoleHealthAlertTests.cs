using DbDataKit.Delivery;
using DbDataKit.Monitoring;
using DbDataKit.State;
using DbDataKit.Web.Trust;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace DbDataKit.Server.Tests;

/// <summary>The console's checks of the servers it manages, told through its alert rules: a server that stops answering, a group with no partner, certificates, backups and links.</summary>
public sealed class ConsoleHealthAlertTests : IAsyncLifetime
{
    private readonly ConsoleRunnerRelay rig = new();

    public ValueTask InitializeAsync() => rig.InitializeAsync();

    public ValueTask DisposeAsync() => rig.DisposeAsync();

    private T Service<T>() where T : notnull => rig.App.Services.GetRequiredService<T>();

    private (ConsoleDelivery Delivery, AlertService Alerts, StateTestClock Clock) Build(params string[] kinds)
    {
        var delivery = Service<ConsoleDelivery>();
        foreach (var kind in kinds) Assert.True(delivery.AlertRules.Set(new AlertRule(kind, true, null, [], 60, null), 0));
        return Start(delivery);
    }

    // a check source of its own over the rules and the state there are, as a console that started again has
    private (ConsoleDelivery Delivery, AlertService Alerts, StateTestClock Clock) Start(ConsoleDelivery delivery)
    {
        var clock = new StateTestClock(DateTimeOffset.UtcNow);
        var source = new ConsoleHealthAlertSource(Service<ConsoleInstances>(), Service<ConsoleRelay>(), Service<ConsoleGroupLinks>(), Service<LinkBook>(), delivery.AlertRules, delivery.Alerts,
            () => null, _ => Task.FromResult<DbDataKit.Recovery.RecoveryState?>(null), clock);
        return (delivery, new AlertService(delivery.AlertRules, delivery.Alerts, delivery.Service, [source], time: clock), clock);
    }

    private static List<AlertStateRow> Failing(ConsoleDelivery delivery) => [.. delivery.Alerts.States().Where(s => s.Status == AlertStateRow.Failing)];

    [Fact]
    public async Task A_joined_runner_that_stops_answering_is_told_once_and_its_return_once()
    {
        var (delivery, alerts, clock) = Build(AlertKinds.ServerDown);
        Assert.Equal(0, (await alerts.RunOnceAsync()).FeedOnly);

        var port = rig.Runner.Url.Port;
        await rig.Runner.StopAsync();
        Assert.Equal(0, (await alerts.RunOnceAsync()).FeedOnly);                              // a restart takes less than the grace
        clock.Advance(ConsoleHealthAlertSource.Grace);
        Assert.Equal(1, (await alerts.RunOnceAsync()).FeedOnly);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal((0, 1), await alerts.RunOnceAsync() is var again ? (again.FeedOnly, again.Quiet) : default);
        var down = Assert.Single(Failing(delivery));
        Assert.StartsWith("Runner does not answer the console", down.LastMessage);

        await using var back = await PairableServer.StartAsync(port, rig.Runner.Directory, rig.Runner.Product, ConsoleRunnerRelay.Id, kept: rig.Runner.Trust);
        Assert.Equal(1, (await alerts.RunOnceAsync()).Recovered);
        Assert.Equal(0, (await alerts.RunOnceAsync()).Recovered);
        Assert.Empty(Failing(delivery));
    }

    [Fact]
    public async Task A_group_with_no_partner_is_told_and_a_kind_that_is_off_is_not_asked_about()
    {
        var (delivery, alerts, _) = Build(AlertKinds.UnlinkedGroup);
        await alerts.RunOnceAsync();
        var told = Assert.Single(Failing(delivery));
        Assert.Equal((AlertKinds.UnlinkedGroup, "unlinked:" + ConsoleRunnerRelay.Id), (told.Kind, told.Source));
    }

    [Fact]
    public async Task A_servers_certificate_backup_and_other_links_are_told_and_kept_while_it_cannot_be_asked()
    {
        var ends = DateTimeOffset.UtcNow.AddDays(3);
        await using var server = await PairableServer.StartAsync(instanceId: "workspace-1", map: app =>
        {
            app.MapGet("/api/v1/certificate", () => Results.Json(new { not_after = ends }));
            app.MapGet("/api/v1/recovery", () => Results.Json(new { state = new { backup = new { directory = "/data/backups", last = DateTimeOffset.UtcNow.AddDays(-5), last_outcome = "succeeded" } } }));
            app.MapGet("/api/v1/links", () => Results.Json(new { links = new[] { new { link = LinkNames.Policy, peer = "console", severity = "error", finding = "The policy is old." } } }));
        });
        await server.JoinAsync(rig.App, name: "Workshop");
        var (delivery, alerts, _) = Build(AlertKinds.CertificateExpiry, AlertKinds.OldBackup, AlertKinds.StaleLink);
        await alerts.RunOnceAsync();

        var told = Failing(delivery).Where(s => s.Source.Contains("workspace-1", StringComparison.Ordinal)).Select(s => s.Kind).Order(StringComparer.Ordinal);
        Assert.Equal([AlertKinds.CertificateExpiry, AlertKinds.OldBackup, AlertKinds.StaleLink], told);

        await server.StopAsync();
        Assert.Equal(0, (await alerts.RunOnceAsync()).Recovered);
    }

    [Fact]
    public void The_rules_that_are_on_are_copied_into_a_runner_s_configuration_folder_and_taken_out_when_they_are_off()
    {
        var delivery = Service<ConsoleDelivery>();
        var file = Path.Combine(rig.Directory, ConsoleConfigRepository.ServersFolder.TrimEnd('/'), ConsoleRunnerRelay.Id, "alerting", "alerts.yml");
        Assert.True(delivery.AlertRules.Set(new AlertRule(AlertKinds.StaleLink, true, null, [], 60, null), 0));
        Service<ConsoleServerAlerts>().KeepCopies();
        Assert.Contains("stale-link", File.ReadAllText(file));
        Assert.Null(DbDataKit.Runner.Api.RunnerConfigCopyApi.Check(new Dictionary<string, string> { [ServerAlertFolder.AlertsFile] = File.ReadAllText(file) }));

        var on = delivery.AlertRules.Rules().Single(r => r.Kind == AlertKinds.StaleLink);
        Assert.True(delivery.AlertRules.Set(on with { Enabled = false }, on.Version));
        Service<ConsoleServerAlerts>().KeepCopies();
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task A_backup_is_old_after_twice_the_servers_backup_interval_and_a_kept_alert_stays_as_severe()
    {
        var last = DateTimeOffset.UtcNow.AddHours(-30);
        await using var hourly = await PairableServer.StartAsync(instanceId: "workspace-hourly", map: app =>
            app.MapGet("/api/v1/recovery", () => Results.Json(new { state = new { backup = new { directory = "/data/backups", last, last_outcome = "succeeded", every_hours = 6 } } })));
        await using var daily = await PairableServer.StartAsync(instanceId: "workspace-daily", map: app =>
            app.MapGet("/api/v1/recovery", () => Results.Json(new { state = new { backup = new { directory = "/data/backups", last, last_outcome = "succeeded", every_hours = 24 } } })));
        await hourly.JoinAsync(rig.App, name: "Hourly");
        await daily.JoinAsync(rig.App, name: "Daily");
        var (delivery, alerts, _) = Build(AlertKinds.OldBackup);
        await alerts.RunOnceAsync();

        var told = Assert.Single(Failing(delivery));
        Assert.Contains("Hourly's state is from", told.LastMessage);
        Assert.Contains("more than 12 h ago", told.LastMessage);
    }

    [Fact]
    public async Task A_server_that_answers_in_a_form_the_console_cannot_read_is_told_for_that_server_and_the_others_are_still_checked()
    {
        var ends = DateTimeOffset.UtcNow.AddDays(3);
        var last = DateTimeOffset.UtcNow.AddDays(-5);
        await using var bad = await PairableServer.StartAsync(instanceId: "workspace-bad", map: app =>
        {
            app.MapGet("/api/v1/certificate", () => Results.Json(new { not_after = "soon" }));
            app.MapGet("/api/v1/recovery", () => Results.Json(new { state = new { backup = new { directory = "/data/backups", last, every_hours = "often" } } }));
            app.MapGet("/api/v1/links", () => Results.Text("{ not json", "application/json"));
        });
        await using var good = await PairableServer.StartAsync(instanceId: "workspace-good", map: app =>
            app.MapGet("/api/v1/certificate", () => Results.Json(new { not_after = ends })));
        await bad.JoinAsync(rig.App, name: "Broken");
        await good.JoinAsync(rig.App, name: "Fine");
        var (delivery, alerts, _) = Build(AlertKinds.CertificateExpiry, AlertKinds.OldBackup, AlertKinds.StaleLink);
        var run = await alerts.RunOnceAsync();

        Assert.Empty(run.Problems);
        var told = Failing(delivery);
        Assert.Equal(["backup:workspace-bad:unreadable", "certificate:workspace-bad:unreadable", "certificate:workspace-good", "link:workspace-bad:unreadable"],
            told.Select(s => s.Source).Where(s => s.Contains("workspace-", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.Contains("Broken answered about its certificate", told.Single(s => s.Source == "certificate:workspace-bad:unreadable").LastMessage);
    }

    [Fact]
    public async Task An_alert_kept_while_its_server_is_silent_is_as_severe_after_the_console_restarts()
    {
        var ended = DateTimeOffset.UtcNow.AddDays(-1);
        await using var server = await PairableServer.StartAsync(instanceId: "workspace-ended", map: app =>
            app.MapGet("/api/v1/certificate", () => Results.Json(new { not_after = ended })));
        await server.JoinAsync(rig.App, name: "Ended");
        var (delivery, alerts, _) = Build(AlertKinds.CertificateExpiry);
        await alerts.RunOnceAsync();
        Assert.Equal("Error", Failing(delivery).Single(s => s.Source == "certificate:workspace-ended").Severity);

        await server.StopAsync();
        // a source of its own, as a console that started again has: it remembers nothing but the state
        var (_, restarted, clock) = Start(delivery);
        clock.Advance(TimeSpan.FromHours(2));
        await restarted.RunOnceAsync();
        var kept = Failing(delivery).Single(s => s.Source == "certificate:workspace-ended");
        Assert.Equal("Error", kept.Severity);
    }

    [Fact]
    public async Task A_gateway_gets_its_alert_connection_through_the_hand_over_and_the_alerts_status_says_what_it_lacks()
    {
        var held = new System.Collections.Concurrent.ConcurrentDictionary<string, string>();
        var resolves = false;
        await using var gateway = await PairableServer.StartAsync(product: ServerProducts.Gateway, instanceId: "gateway-1", map: app =>
        {
            app.MapGet("/api/v1/connection-copies", () => Results.Json(new
            {
                copies = held.Select(c => new
                {
                    name = c.Key, version = ConnectionCopyVersion.Of(c.Value), definition = c.Value, used_by = Array.Empty<object>(), shadowed_by_file = false,
                    secrets = new[] { new { reference = "vault:team/hooks#signing", resolves, problem = resolves ? null : "The vault does not answer." } },
                }),
            }));
            app.MapPut("/api/v1/connection-copies/{name}", async (string name, HttpContext context) =>
            {
                held[name] = (string)(await System.Text.Json.Nodes.JsonNode.ParseAsync(context.Request.Body))!["definition"]!;
                return Results.Json(new { name });
            });
        });
        await gateway.JoinAsync(rig.App, ServerRole.Admin, name: "Gate");
        var connections = Service<ConsoleConnections>();
        Directory.CreateDirectory(connections.Folder);
        var definition = "schema: connection/2\nkind: http\nname: ops-hook\nendpoint: \"https://hooks.example.com/in\"\nwebhook: { format: signed }\nsign_in: { method: signed_webhook, key_secret: \"vault:team/hooks#signing\", name: X-Signature }\n";
        File.WriteAllText(connections.FileOf("ops-hook"), definition);
        File.WriteAllText(Service<ConsoleBindings>().File, "bindings: 1\ndelivery:\n  ops: ops-hook\n");
        var delivery = Service<ConsoleDelivery>();
        Assert.True(delivery.AlertRules.Set(new AlertRule(AlertKinds.StaleLink, true, "ops", [], 60, null), 0));
        var servers = Service<ConsoleServerAlerts>();
        var instance = Service<ConsoleInstances>().All().Single(i => i.InstanceId == "gateway-1");
        async Task<ServerAlertState> Status() => (await servers.StatusAsync([], default)).Single(s => s.Server == "gateway-1");

        Assert.Contains("holds no copy of the connection 'ops-hook'", string.Join(" ", (await Status()).Problems));
        await servers.HandOverAsync(instance, default);
        Assert.Equal(definition, held["ops-hook"]);
        Assert.Contains("cannot read `vault:team/hooks#signing`", string.Join(" ", (await Status()).Problems));
        resolves = true;
        Assert.True((await Status()).Ready);

        File.WriteAllText(connections.FileOf("ops-hook"), definition.Replace("/in", "/v2"));
        Assert.Contains("holds an older copy", string.Join(" ", (await Status()).Problems));
        await servers.HandOverAsync(instance, default);
        Assert.Contains("/v2", held["ops-hook"]);
    }
}
