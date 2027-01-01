using DbDataGateway.Server.Serving;
using DbDataGateway.Server.State;
using DbDataKit.RunRequests;
using DbDataKit.Serving;
using DbDataKit.Testing.State;
using DbDataKit.Views;
using DbDataKit.Views.Hosting;

namespace DbDataGateway.Tests.Serving;

/// <summary>A view's task action becomes a request in the Gateway's outbox of run requests, in the person's name, and its answer is the module's.</summary>
public sealed class GatewayTaskActionsTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "dbgateway-taskactions-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly TestStateDatabases databases = new();

    public void Dispose()
    {
        databases.Dispose();
        DbDataGateway.Tests.Config.TestFolder.Delete(directory);
    }

    private static readonly ServingCaller Ada = new("user-7", "Ada Lovelace");
    private static readonly ServingCaller Bob = new("user-8", "Bob");

    private static ActionCall Call(ServingCaller who, string key, bool inApp = true)
    {
        var action = new ResolvedAction("resend", "task", "run", "Run billing.resend-invoice", "Run", false, "billing.resend-invoice", [], [new ActionLine("invoice", "4711")], [], null, [], [])
        { Package = "billing", Task = "resend-invoice" };
        var app = inApp ? new ViewsAppScope("portal", [], null, "billing-portal 2", ["billing/resend-invoice"]) : null;
        return new ActionCall(new ViewsPrincipal(who, app), action, "billing-portal 2, widget invoices, link resend", key, "views/invoices.yaml", 0);
    }

    [Theory]
    [MemberData(nameof(TestEngines.ServerNames), MemberType = typeof(TestEngines))]
    public async Task A_task_action_waits_in_the_outbox_in_the_persons_name_and_only_that_person_reads_it(string engine)
    {
        var state = GatewayState.Open(directory, databases.Add(engine, engine).ResolvedSettings);
        using var outbox = new RunRequestOutbox(state, GatewayState.ServiceId, () => "edge", () => null, (_, _) => throw new InvalidOperationException("no Runner group is linked"));
        var tasks = new GatewayTaskActions(outbox, TimeSpan.FromMilliseconds(300));

        var first = await tasks.RunAsync(Call(Ada, "k-1"), CancellationToken.None);
        Assert.Equal(ActionStatus.Started, first.Status);
        Assert.Equal(RunRequestProtocol.IdOf("edge", "user-7", "k-1").ToString("D"), first.RunId);
        Assert.Contains("linked with no Runner group", first.Message);
        Assert.Contains("If it has not started within an hour, it is not run.", first.Message);

        // the same click sent again is the same request
        Assert.Equal(first.RunId, (await tasks.RunAsync(Call(Ada, "k-1"), CancellationToken.None)).RunId);
        var held = await outbox.StatusAsync(Guid.Parse(first.RunId!));
        Assert.Equal(("billing/prod/resend-invoice", "user-7", RunRequestState.Waiting), (held!.Task, held.Requester, held.State));

        var who = new ViewsPrincipal(Ada);
        Assert.Equal(ActionStatus.Started, (await tasks.StatusAsync(who, first.RunId!, CancellationToken.None))!.Status);
        Assert.Null(await tasks.StatusAsync(new ViewsPrincipal(Bob), first.RunId!, CancellationToken.None));
        Assert.Null(await tasks.StatusAsync(who, "not-a-run", CancellationToken.None));

        // a document published outside an app starts no task, and nothing is queued for it
        var outside = await tasks.RunAsync(Call(Ada, "k-2", inApp: false), CancellationToken.None);
        Assert.Equal((ActionStatus.Denied, GatewayTaskActions.OutsideAnApp), (outside.Status, outside.Message));
        Assert.Null(await outbox.StatusAsync(RunRequestProtocol.IdOf("edge", "user-7", "k-2")));
    }

    [Theory]
    [MemberData(nameof(TestEngines.ServerNames), MemberType = typeof(TestEngines))]
    public async Task A_request_the_Runner_group_does_not_take_in_time_expires_is_never_sent_and_is_audited(string engine)
    {
        var state = GatewayState.Open(directory, databases.Add(engine, engine).ResolvedSettings);
        var expired = new List<RunRequestStatus>();
        var calls = 0;
        var link = new RunnerLink("eu", [new Uri("https://runner-a.internal:7443")]);
        // the outbox's clock runs with the machine's and is moved past the expiry by the test, so a slow database never makes the request expire early
        var clock = new AheadClock();
        var expiry = TimeSpan.FromMinutes(5);
        using var outbox = new RunRequestOutbox(state, GatewayState.ServiceId, () => "edge", () => link,
            (_, _) => { calls++; throw new HttpRequestException("no instance answered"); },
            new RunRequestOutboxOptions { Expiry = expiry, FirstRetry = TimeSpan.FromMilliseconds(10), LongestRetry = TimeSpan.FromMilliseconds(10) },
            time: clock, expired: expired.Add);
        var tasks = new GatewayTaskActions(outbox, TimeSpan.FromMilliseconds(100));

        var first = await tasks.RunAsync(Call(Ada, "k-1"), CancellationToken.None);
        Assert.Equal(ActionStatus.Started, first.Status);
        Assert.StartsWith("The Runner group eu cannot be reached now; the task billing/prod/resend-invoice runs when it is back.", first.Message);
        Assert.True(calls > 0);

        // past the expiry the request reads as expired at once, and the sender's next pass takes it out without sending it
        clock.Ahead = expiry + TimeSpan.FromSeconds(1);
        var late = await tasks.StatusAsync(new ViewsPrincipal(Ada), first.RunId!, CancellationToken.None);
        Assert.Equal(ActionStatus.Failed, late!.Status);
        Assert.Contains("did not take it", late.Message);
        var sent = calls;
        // the last retry was put off by 10 milliseconds: a pass takes the request out once it is due, without sending it
        var until = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (expired.Count == 0 && DateTime.UtcNow < until)
        {
            await outbox.SendOnceAsync();
            if (expired.Count == 0) await Task.Delay(10);
        }
        Assert.Equal(sent, calls);
        var gone = Assert.Single(expired);
        Assert.Equal((RunRequestState.Expired, "Ada Lovelace (through billing-portal 2, widget invoices, link resend)"), (gone.State, gone.OnBehalfOf));
        var entry = GatewayRunRequests.Expired(gone, DateTimeOffset.UtcNow);
        Assert.Equal((GatewayRunRequests.ExpiredCommand, "billing/prod/resend-invoice", "expired"), (entry.Command, entry.Target, entry.Outcome));
        Assert.Contains("Ada Lovelace", entry.Detail);
        Assert.Equal(RunRequestState.Expired, (await outbox.StatusAsync(Guid.Parse(first.RunId!)))!.State);

        // nothing more happens to it: a later pass neither sends it nor audits it again
        await outbox.SendOnceAsync();
        Assert.Equal(sent, calls);
        Assert.Single(expired);
    }

    // the machine's time, moved ahead by the test
    private sealed class AheadClock : TimeProvider
    {
        public TimeSpan Ahead { get; set; }

        public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + Ahead;
    }

    [Fact]
    public void A_waiting_request_says_why_it_waits()
    {
        var id = Guid.NewGuid();
        string Why(RunRequestWait? waits, string? runner = "the Runner group eu") =>
            GatewayTaskActions.Answer(new RunRequestStatus(id, "billing/prod/resend-invoice", "user-7", RunRequestState.Waiting, Waits: waits, Runner: runner)).Message!;
        Assert.StartsWith("This Gateway group is linked with no Runner group;", Why(RunRequestWait.NotLinked, null));
        Assert.StartsWith("The Runner group eu cannot be reached now;", Why(RunRequestWait.Unreachable));
        Assert.StartsWith("The trust policy does not let this Gateway group ask the Runner group eu for runs;", Why(RunRequestWait.Policy));
        Assert.StartsWith("A run of the task billing/prod/resend-invoice is queued or running", Why(RunRequestWait.Busy));
        Assert.StartsWith("The Runner group eu could not take the task", Why(RunRequestWait.Other));
        Assert.StartsWith("The task billing/prod/resend-invoice waits to be sent to the Runner group eu.", Why(RunRequestWait.NotSent));
        var expired = GatewayTaskActions.Answer(new RunRequestStatus(id, "billing/prod/resend-invoice", "user-7", RunRequestState.Expired, Message: "The request waited 1 hour and the Runner group did not take it; the task was not run."));
        Assert.Equal(ActionStatus.Failed, expired.Status);
    }

    [Fact]
    public void The_outbox_status_becomes_the_modules_answer()
    {
        var id = Guid.NewGuid();
        RunRequestStatus Status(RunRequestState state, bool? ok = null, string? message = null) => new(id, "billing/prod/resend-invoice", "user-7", state, ok is null ? null : ok.Value ? "succeeded" : "failed", ok, message);
        Assert.Equal(ActionStatus.Applied, GatewayTaskActions.Answer(Status(RunRequestState.Finished, true)).Status);
        var failed = GatewayTaskActions.Answer(Status(RunRequestState.Finished, false, "the mail server refused"));
        Assert.Equal(ActionStatus.Failed, failed.Status);
        Assert.Contains("the mail server refused", failed.Message);
        Assert.Equal(ActionStatus.Refused, GatewayTaskActions.Answer(Status(RunRequestState.Refused, message: "no such task")).Status);
        foreach (var running in new[] { RunRequestState.Waiting, RunRequestState.Delivered, RunRequestState.Queued, RunRequestState.Running })
        {
            var answer = GatewayTaskActions.Answer(Status(running));
            Assert.Equal((ActionStatus.Started, id.ToString("D")), (answer.Status, answer.RunId));
        }
    }

    [Theory]
    [MemberData(nameof(TestEngines.ServerNames), MemberType = typeof(TestEngines))]
    public async Task In_an_install_whose_production_channels_are_live_eu_and_live_us_a_task_runs_in_the_production_channel_of_the_instance(string engine)
    {
        var state = GatewayState.Open(directory, databases.Add(engine, engine).ResolvedSettings);
        using var outbox = new RunRequestOutbox(state, GatewayState.ServiceId, () => "edge", () => null, (_, _) => throw new InvalidOperationException("no Runner group is linked"));
        var list = DbDataKit.Dialect.ReleaseChannelList.Create([("live-eu", DbDataKit.Dialect.ChannelKinds.Production, null), ("live-us", DbDataKit.Dialect.ChannelKinds.Production, null), ("test-us", DbDataKit.Dialect.ChannelKinds.Test, ["live-us"])]);
        var channelOf = new Dictionary<string, string> { ["portal"] = "test-us", ["portal-eu"] = "live-eu" };
        var tasks = new GatewayTaskActions(outbox, TimeSpan.FromMilliseconds(300), () => list, name => channelOf.GetValueOrDefault(name));

        // an instance on test-us starts its task in live-us, the production channel test-us reads from
        var run = await tasks.RunAsync(Call(Ada, "k-live"), CancellationToken.None);
        Assert.Equal("billing/live-us/resend-invoice", (await outbox.StatusAsync(Guid.Parse(run.RunId!)))!.Task);
        Assert.Equal("live-eu", tasks.ChannelFor("portal-eu"));
        // an instance whose channel left the list starts no task, and its refusal names the channel
        channelOf["portal"] = "test";
        var refused = await tasks.RunAsync(Call(Ada, "k-off"), CancellationToken.None);
        Assert.Equal((ActionStatus.Refused, GatewayTaskActions.OffTheList("portal", "test")), (refused.Status, refused.Message));
        Assert.Null(await outbox.StatusAsync(RunRequestProtocol.IdOf("edge", "user-7", "k-off")));
        // an instance the Gateway does not know: the list's first production channel, as this list has no prod
        Assert.Equal("live-eu", tasks.ChannelFor("gone"));
        // with no list given, a new install's list: prod
        Assert.Equal("prod", new GatewayTaskActions(outbox).ChannelFor("portal"));
    }
}
