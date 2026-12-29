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
}
