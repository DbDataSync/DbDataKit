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
        Assert.Contains("runs when it is back", first.Message);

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

    [Fact]
    public void The_linked_Runner_groups_instances_pass_a_limited_outbound_list_and_leave_it_with_the_link()
    {
        var gate = new DbDataKit.Outbound.OutboundGate(DbDataKit.Outbound.OutboundList.Parse(["tcp://sql01.internal:1433"], "gateway/outbound.yaml"), "gateway");
        var eu = new RunnerLink("eu", [new Uri("https://runner-a.internal:7443"), new Uri("https://runner-b.internal:7443")]);

        Assert.Same(eu, GatewayRunRequests.Followed(gate, eu));
        Assert.True(gate.IsAllowed(new DbDataKit.Outbound.OutboundDestination("runner-a.internal", 7443)));
        Assert.True(gate.IsAllowed(new DbDataKit.Outbound.OutboundDestination("runner-b.internal", 7443)));

        GatewayRunRequests.Followed(gate, new RunnerLink("us", [new Uri("https://runner-c.internal:7443")]));
        Assert.False(gate.IsAllowed(new DbDataKit.Outbound.OutboundDestination("runner-a.internal", 7443)));
        Assert.True(gate.IsAllowed(new DbDataKit.Outbound.OutboundDestination("runner-c.internal", 7443)));

        Assert.Null(GatewayRunRequests.Followed(gate, null));
        Assert.False(gate.IsAllowed(new DbDataKit.Outbound.OutboundDestination("runner-c.internal", 7443)));
        Assert.True(gate.IsAllowed(new DbDataKit.Outbound.OutboundDestination("sql01.internal", 1433)));
    }
}
