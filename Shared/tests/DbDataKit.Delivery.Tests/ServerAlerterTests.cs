using DbDataKit.Testing.State;
using DbDataKit.Connections.Bindings;
using DbDataKit.Monitoring;
using DbDataKit.State;

namespace DbDataKit.Delivery.Tests;

/// <summary>A Runner's and a Gateway's own alerts: from their links and run history, through their outbox and the channels of their <c>alerting/</c> folder.</summary>
public sealed class ServerAlerterTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "dbk-alerting-" + Guid.NewGuid().ToString("N"));

    public static TheoryData<string> Engines => [.. TestEngines.ServerIds];

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private const string Hook = "schema: connection/2\nkind: http\nname: ops-hook\nendpoint: \"http://127.0.0.1:1/in\"\nwebhook: { format: signed, allow_private: [ 127.0.0.1 ] }\nsign_in: { method: signed_webhook, key_secret: \"secret:hooks/signing\", name: X-Signature }\n";

    private static BindingSet Bound() => BindingsLoader.Load("bindings: 1\ndelivery:\n  ops: ops-hook\n  people: people-mail\n", "bindings.yml").Bindings!;

    private static AlertRule Rule(string kind, int cooldown = 60, bool enabled = true) =>
        new(kind, enabled, "ops", [], cooldown, null) { Written = true };

    private void Write(IReadOnlyList<AlertRule> rules, IReadOnlyList<string> kinds)
    {
        var text = rules.Aggregate((string?)null, (held, rule) => AlertRulesFile.With(held, rule, AlertRulesFile.FileName));
        var listed = AlertRulesFile.Load(text, AlertRulesFile.FileName).Rules!;
        foreach (var (path, content) in ServerAlertFolder.Copy(listed, Bound(), name => name == "ops-hook" ? Hook : null, kinds))
        {
            var file = Path.Combine(_folder, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, content);
        }
    }

    private ServerAlerter Alerter(DeliveryHarness h, LinkBook links, IReadOnlyList<string> kinds, IAlertSource? runs = null, Func<bool>? leads = null, RecordingFeed? feed = null) =>
        new(_folder, h.Database, "runner", "one", kinds, links, new MapResolver(new()), runs, leads, feed, time: h.Clock);

    [Fact]
    public void The_copy_holds_only_what_the_rules_that_are_on_name_and_nothing_while_none_is()
    {
        var bindings = Bound();
        Assert.Empty(ServerAlertFolder.Copy([Rule(AlertKinds.FailedRun, enabled: false)], bindings, _ => Hook, ServerAlertFolder.RunnerKinds));
        Write([Rule(AlertKinds.FailedRun), Rule(AlertKinds.StaleLink)], ServerAlertFolder.GatewayKinds);

        var files = Directory.GetFiles(_folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(_folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal);
        Assert.Equal(["alerting/alerts.yml", "alerting/bindings.yml", "alerting/connections/ops-hook.yml"], files);
        Assert.DoesNotContain("failed-run", File.ReadAllText(Path.Combine(_folder, "alerting", "alerts.yml")));
        Assert.DoesNotContain("people-mail", File.ReadAllText(Path.Combine(_folder, "alerting", "bindings.yml")));
        foreach (var file in Directory.GetFiles(_folder, "*", SearchOption.AllDirectories))
            Assert.Null(ServerAlertFolder.Check(Path.GetRelativePath(_folder, file).Replace('\\', '/'), File.ReadAllText(file)));
        Assert.Contains("alerting/alerts.yml", ServerAlertFolder.Check(ServerAlertFolder.AlertsFile, "alerts: 1\nnothing: true\n"));
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task A_stale_link_writes_one_notification_and_one_outbox_row_and_a_fresh_policy_clears_it(string engine)
    {
        using var h = new DeliveryHarness(engine);
        Write([Rule(AlertKinds.StaleLink, cooldown: 24 * 60)], ServerAlertFolder.GatewayKinds);
        var links = new LinkBook(h.Clock);
        var feed = new RecordingFeed();
        var alerter = Alerter(h, links, ServerAlertFolder.GatewayKinds, feed: feed);
        links.Succeeded(LinkNames.Policy, "console");
        links.Failed(LinkNames.Policy, "console", LinkFailure.Network, "the console did not answer");
        Assert.Equal(0, (await alerter.RaiseAsync()).Sum(r => r.Sent));                          // not yet stale

        h.Clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(1, (await alerter.RaiseAsync()).Sum(r => r.Sent));
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(0, (await alerter.RaiseAsync()).Sum(r => r.Sent));
        Assert.Single(h.Store.List(source: AlertService.ServerMessageSource + AlertKinds.StaleLink));
        Assert.Single(feed!.Raised);

        links.Succeeded(LinkNames.Policy, "console");
        Assert.Equal(1, (await alerter.RaiseAsync()).Sum(r => r.Recovered));
        Assert.Equal(2, h.Store.List(source: AlertService.ServerMessageSource + AlertKinds.StaleLink).Count);
    }

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task A_failed_task_sends_once_again_after_the_cooldown_and_one_recovered_from_the_leading_instance_only(string engine)
    {
        using var h = new DeliveryHarness(engine);
        Write([Rule(AlertKinds.FailedRun)], ServerAlertFolder.RunnerKinds);
        var runs = new RunStore(h.Database, "runner");
        var source = new RunHistoryAlertSource(runs, h.Clock);
        var leads = false;
        var alerter = Alerter(h, new LinkBook(h.Clock), ServerAlertFolder.RunnerKinds, source, () => leads);
        var run = runs.Start("sales/load", at: h.Clock.GetUtcNow());
        runs.Finish(run, RunOutcome.Failed, at: h.Clock.GetUtcNow());

        Assert.Equal(0, (await alerter.RaiseAsync()).Sum(r => r.Sent));                          // another instance leads
        leads = true;
        Assert.Equal(1, (await alerter.RaiseAsync()).Sum(r => r.Sent));
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        var retry = runs.Start("sales/load", at: h.Clock.GetUtcNow());
        var during = await alerter.RaiseAsync();
        Assert.Equal((0, 0), (during.Sum(r => r.Sent), during.Sum(r => r.Recovered)));            // a run under way says nothing yet
        runs.Finish(retry, RunOutcome.Failed, at: h.Clock.GetUtcNow());

        h.Clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(1, (await alerter.RaiseAsync()).Sum(r => r.Sent));
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        var passing = runs.Start("sales/load", at: h.Clock.GetUtcNow());
        runs.Finish(passing, RunOutcome.Succeeded, at: h.Clock.GetUtcNow());
        Assert.Equal(1, (await alerter.RaiseAsync()).Sum(r => r.Recovered));
        Assert.Equal(0, (await alerter.RaiseAsync()).Sum(r => r.Recovered));
        Assert.Equal(3, h.Store.List(source: AlertService.ServerMessageSource + AlertKinds.FailedRun).Count);
    }

    [Fact]
    public async Task The_sender_leaves_the_outbox_messages_that_are_not_alerts()
    {
        using var h = new DeliveryHarness();
        var channel = new ScriptedChannel("ops", _ => DeliveryResult.Sent());
        await h.Service(new ChannelSet(channel), "other").SendAsync(new DeliveryRequest("ops", "A report", Text: "body", Source: "subscription:1"));

        Assert.Equal(0, await Alerter(h, new LinkBook(h.Clock), ServerAlertFolder.GatewayKinds).Delivery.RunOnceAsync());
        Assert.Equal("pending", Assert.Single(h.Store.List()).Status);
    }
}
