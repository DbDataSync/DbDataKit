using DbDataKit.Delivery;
using DbDataKit.Monitoring;
using DbDataKit.State;
using DbDataKit.Web.Trust;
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
}
