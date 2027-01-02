using DbDataKit.Testing.State;
using DbDataKit.Connections;
using DbDataKit.Dialect;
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

    private const string Hook = "schema: connection/2\nkind: http\nname: ops-hook\nendpoint: \"http://127.0.0.1:1/in\"\nwebhook: { format: signed, allow_private: [ 127.0.0.1 ] }\nsign_in: { method: signed_webhook, key_secret: \"vault:team/hooks#signing\", name: X-Signature }\n";

    private static BindingSet Bound() => BindingsLoader.Load("bindings: 1\ndelivery:\n  ops: { dev: ops-hook, prod: ops-hook }\n  people: people-mail\n", "bindings.yml").Bindings!;

    private static AlertRule Rule(string kind, int cooldown = 60, bool enabled = true) =>
        new(kind, enabled, "ops", [], cooldown, null) { Written = true };

    private static ConnectionDefinition Definition(string text) => ConnectionDefinitionLoader.LoadConnectionOfAnyKind(text, "ops-hook").Definition!;

    // the console's channels: both names are bound in every release channel the test asks about
    private static ChannelResolution Resolved(string channel, string release) => new(new ScriptedChannel(channel, _ => DeliveryResult.Sent()), Bound().OfKind(SlotKind.Delivery).First(s => s.Name == channel).Resolve(release).Primary!.Connection, release, null);

    private static ServerAlertPlan Plan(IReadOnlyList<AlertRule> rules, IReadOnlyList<string> kinds, string connection = Hook, IReadOnlyCollection<string>? served = null) =>
        ServerAlertFolder.Plan(rules, Bound(), kinds, served ?? ReleaseChannelList.Default.Names.ToList(), ReleaseChannelList.Default, Resolved, name => name == "ops-hook" ? Definition(connection) : null);

    private void Write(IReadOnlyList<AlertRule> rules, IReadOnlyList<string> kinds)
    {
        var text = rules.Aggregate((string?)null, (held, rule) => AlertRulesFile.With(held, rule, AlertRulesFile.FileName));
        var listed = AlertRulesFile.Load(text, AlertRulesFile.FileName).Rules!;
        foreach (var (path, content) in Plan(listed, kinds).Files)
        {
            var file = Path.Combine(_folder, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, content);
        }
    }

    private ServerAlerter Alerter(DeliveryHarness h, LinkBook links, IReadOnlyList<string> kinds, IAlertSource? runs = null, Func<bool>? leads = null, RecordingFeed? feed = null, string connection = Hook) =>
        new(_folder, h.Database, "runner", "one", kinds, links, new MapResolver(new()), name => name == "ops-hook" ? connection : null, runs, leads, feed, time: h.Clock);

    [Fact]
    public void The_copy_holds_only_what_the_rules_that_are_on_name_and_nothing_while_none_is()
    {
        var off = Plan([Rule(AlertKinds.FailedRun, enabled: false)], ServerAlertFolder.RunnerKinds);
        Assert.Empty(off.Files);
        Assert.Empty(off.Connections);
        Write([Rule(AlertKinds.FailedRun), Rule(AlertKinds.StaleLink)], ServerAlertFolder.GatewayKinds);

        var files = Directory.GetFiles(_folder, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(_folder, f).Replace('\\', '/')).Order(StringComparer.Ordinal);
        Assert.Equal(["alerting/alerts.yml", "alerting/bindings.yml"], files);
        Assert.DoesNotContain("failed-run", File.ReadAllText(Path.Combine(_folder, "alerting", "alerts.yml")));
        Assert.DoesNotContain("people-mail", File.ReadAllText(Path.Combine(_folder, "alerting", "bindings.yml")));
        foreach (var file in Directory.GetFiles(_folder, "*", SearchOption.AllDirectories))
            Assert.Null(ServerAlertFolder.Check(Path.GetRelativePath(_folder, file).Replace('\\', '/'), File.ReadAllText(file)));
        Assert.Contains("alerting/alerts.yml", ServerAlertFolder.Check(ServerAlertFolder.AlertsFile, "alerts: 1\nnothing: true\n"));
        Assert.Equal(["ops-hook"], Plan([Rule(AlertKinds.StaleLink)], ServerAlertFolder.GatewayKinds).Connections);
    }

    [Fact]
    public void A_rule_a_server_cannot_send_is_left_out_with_the_reason()
    {
        var own = Plan([Rule(AlertKinds.StaleLink)], ServerAlertFolder.GatewayKinds, Hook.Replace("vault:team/hooks#signing", "secret:hooks/signing"));
        Assert.Empty(own.Files);
        Assert.Empty(own.Connections);
        Assert.Contains("holds `vault:` references only, in a zone those servers can read.", Assert.Single(own.Problems));

        var unserved = Plan([Rule(AlertKinds.StaleLink)], ServerAlertFolder.GatewayKinds, served: ["dev"]);
        Assert.Empty(unserved.Files);
        Assert.Contains("does not serve the release channel 'prod'", Assert.Single(unserved.Problems));

        var one = Plan([Rule(AlertKinds.StaleLink) with { ReleaseChannel = "dev" }], ServerAlertFolder.GatewayKinds);
        var bindings = BindingsLoader.Load(one.Files[ServerAlertFolder.BindingsFile], "bindings.yml").Bindings!;
        var slot = Assert.Single(bindings.OfKind(SlotKind.Delivery));
        Assert.Equal("ops-hook", slot.Resolve("dev").Primary?.Connection);
        Assert.Null(slot.Resolve("prod").Primary);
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

    [Theory]
    [MemberData(nameof(Engines))]
    public async Task Two_named_deployments_of_one_channel_fail_and_recover_as_two_alerts(string engine)
    {
        using var h = new DeliveryHarness(engine);
        Write([Rule(AlertKinds.FailedRun)], ServerAlertFolder.RunnerKinds);
        var runs = new RunStore(h.Database, "runner");
        var source = new RunHistoryAlertSource(runs, h.Clock);
        var alerter = Alerter(h, new LinkBook(h.Clock), ServerAlertFolder.RunnerKinds, source, () => true);
        var eu = new DbDataKit.Runner.TaskRef("sales", "prod", "load") { Deployment = "sales-eu" };
        var us = new DbDataKit.Runner.TaskRef("sales", "prod", "load") { Deployment = "sales-us" };
        void Ran(DbDataKit.Runner.TaskRef task, RunOutcome outcome)
        {
            var run = DbDataKit.Runner.TaskDeployments.StartRun(runs, h.Database, task, null, packageVersion: "1", attempt: 1);
            runs.Finish(run, outcome, at: h.Clock.GetUtcNow());
        }

        // a run recorded before the Runner kept its runs by deployment names no deployment, and is not read
        runs.Finish(runs.Start("sales/prod/load", package: "sales", packageVersion: "1", channel: "prod"), RunOutcome.Failed, at: h.Clock.GetUtcNow());
        Ran(eu, RunOutcome.Failed);
        Ran(us, RunOutcome.Failed);

        var readings = (await source.ReadAsync(default)).OrderBy(r => r.Source, StringComparer.Ordinal).ToList();
        Assert.Equal(["failed:sales/sales-eu/load", "failed:sales/sales-us/load"], readings.Select(r => r.Source));
        Assert.StartsWith("The last run of sales/prod/load in deployment sales-eu failed", readings[0].Message, StringComparison.Ordinal);
        Assert.StartsWith("The last run of sales/prod/load in deployment sales-us failed", readings[1].Message, StringComparison.Ordinal);
        Assert.Equal(2, (await alerter.RaiseAsync()).Sum(r => r.Sent));

        // one deployment's good run recovers its own alert; the other still fails and stays quiet in its cool-down
        h.Clock.Advance(TimeSpan.FromMinutes(1));
        Ran(us, RunOutcome.Succeeded);
        var next = await alerter.RaiseAsync();
        Assert.Equal((0, 1), (next.Sum(r => r.Sent), next.Sum(r => r.Recovered)));
        Assert.Equal("failed:sales/sales-eu/load", Assert.Single(await source.ReadAsync(default)).Source);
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
