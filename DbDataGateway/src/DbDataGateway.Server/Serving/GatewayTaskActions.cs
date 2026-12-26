using DbDataKit.RunRequests;
using DbDataKit.State;
using DbDataKit.Views.Hosting;

namespace DbDataGateway.Server.Serving;

/// <summary>
/// A view's <c>task</c> action, sent to the linked Runner group through the Gateway's outbox of run requests: the task the app's manifest lists, in the channel the Gateway serves its views from, with the inputs the
/// document derived from the row. The request's id is made from the Gateway's group, the person and the popup's idempotency key, so a click sent again is the same run. The person is named on the run (<c>on_behalf_of</c>)
/// and given no role on the Runner. The answer comes within the outbox's wait: the run's outcome, or where the run is with its id, which the person reads again later (<see cref="StatusAsync"/>).
/// Design: docs/apps.md#tasks-an-app-may-start
/// </summary>
public sealed class GatewayTaskActions(RunRequestOutbox outbox, TimeSpan? wait = null)
{
    /// <summary>The Runner channel a view's task runs in: the channel the Gateway serves its dashboards and reports from.</summary>
    public const string Channel = DefinitionStore.Production;

    public async Task<ActionResult> RunAsync(ActionCall call, CancellationToken cancellationToken)
    {
        var action = call.Action;
        // the app's manifest is what lets a view start a task; the views module refused a task the app does not list before this is called
        if (call.Who.App is null)
            return new ActionResult(ActionStatus.Denied, OutsideAnApp);
        var id = RunRequestProtocol.IdOf(outbox.Group, call.Who.Caller.Id, call.IdempotencyKey);
        var inputs = action.Writes.ToDictionary(w => w.Name, w => w.Value, StringComparer.Ordinal);
        var person = $"{call.Who.Caller.Name} (through {call.Via})";
        if (person.Length > RunRequestProtocol.MaxOnBehalfOf) person = person[..RunRequestProtocol.MaxOnBehalfOf];
        var request = new RunRequest(id, $"{action.Package}/{Channel}/{action.Task}", inputs, person, call.Who.Caller.Id);
        var status = await outbox.RequestAsync(request, wait, cancellationToken).ConfigureAwait(false);
        return Answer(status);
    }

    /// <summary>Where the run is now, for the person who asked for it; null for another person's request or an id the outbox does not hold.</summary>
    public async Task<ActionResult?> StatusAsync(ViewsPrincipal who, string runId, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(runId, out var id)) return null;
        var status = await outbox.StatusAsync(id, cancellationToken).ConfigureAwait(false);
        return status is null || status.Requester != who.Caller.Id ? null : Answer(status);
    }

    /// <summary>The refusal of a task action in a document published outside an app.</summary>
    public const string OutsideAnApp = "A task starts only from an app whose manifest lists it under `runner`: this dashboard or report is not part of an app.";

    /// <summary>What the forecast says of a task action, before the person confirms.</summary>
    public static string Forecast(ViewsPrincipal who) => who.App is null ? OutsideAnApp
        : $"The task runs now on the linked Runner group, in your name. The answer comes within {RunRequestProtocol.Wait.TotalSeconds:0} seconds, or this says where the run is.";

    /// <summary>Why a request waits, in the person's words, with what makes it go on.</summary>
    internal static string Waiting(RunRequestStatus status)
    {
        var runner = status.Runner is { } name ? char.ToUpperInvariant(name[0]) + name[1..] : "The Runner group";
        var expires = $"If it has not started within {Hours(RunRequestProtocol.Expiry)}, it is not run.";
        var why = status.Waits switch
        {
            RunRequestWait.NotLinked => $"This Gateway group is linked with no Runner group; the task {status.Task} runs once an administrator links it with one.",
            RunRequestWait.Unreachable => $"{runner} cannot be reached now; the task {status.Task} runs when it is back.",
            RunRequestWait.Policy => $"The trust policy does not let this Gateway group ask {status.Runner ?? "its Runner group"} for runs; the task {status.Task} runs once an administrator adds the rule for the pair of groups.",
            RunRequestWait.Busy => $"A run of the task {status.Task} is queued or running, and the task takes one at a time; this one runs after it.",
            RunRequestWait.Other => $"{runner} could not take the task {status.Task} now; the request is sent again.",
            _ => $"The task {status.Task} waits to be sent to {status.Runner ?? "the Runner group"}.",
        };
        return status.Waits is RunRequestWait.NotSent or null || status.Message is null ? $"{why} {expires}" : $"{why} ({status.Message}) {expires}";
    }

    private static string Hours(TimeSpan span) => span.TotalHours == 1 ? "an hour" : span.TotalHours >= 1 ? $"{span.TotalHours:0} hours" : $"{span.TotalMinutes:0} minutes";

    /// <summary>The outbox's status as the action's answer.</summary>
    internal static ActionResult Answer(RunRequestStatus status)
    {
        var run = status.Id.ToString("D");
        return status.State switch
        {
            RunRequestState.Finished when status.Succeeded == true => new ActionResult(ActionStatus.Applied, $"The task {status.Task} finished: {status.Outcome ?? "succeeded"}.", RunId: run),
            RunRequestState.Finished => new ActionResult(ActionStatus.Failed, $"The task {status.Task} {status.Outcome ?? "failed"}{(status.Message is { } m ? $": {m}" : ".")}", RunId: run),
            RunRequestState.Refused => new ActionResult(ActionStatus.Refused, $"The Runner group refused the task {status.Task}: {status.Message ?? "no reason given"}.", RunId: run),
            RunRequestState.Expired => new ActionResult(ActionStatus.Failed, $"The task {status.Task} was not run: {status.Message ?? "the request expired before the Runner group took it."}", RunId: run),
            RunRequestState.Waiting => new ActionResult(ActionStatus.Started, Waiting(status), RunId: run),
            RunRequestState.Delivered => new ActionResult(ActionStatus.Started, $"The Runner group took the task {status.Task}.", RunId: run),
            RunRequestState.Running => new ActionResult(ActionStatus.Started, $"The task {status.Task} is running.", RunId: run),
            _ => new ActionResult(ActionStatus.Started, $"The task {status.Task} is queued on the Runner group.", RunId: run),
        };
    }
}
