using System.Text.Json.Nodes;
using DbDataKit.Operations;
using DbDataKit.State;
using DbDataKit.Web.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace DbDataKit.Server;

/// <summary>A test message: where it goes (the signed-in person's address when empty; a webhook channel ignores it) and through which release channel's connection (default <c>prod</c>).</summary>
public sealed record TestSendBody(string? Recipient = null, string? Channel = null);

/// <summary>
/// Delivery in the console (plan 22a GP18, folded into connections; the mapping is a binding, plan 27a IX23: <c>/api/bindings</c>): the channels with, per release channel, the connection each uses and whether it can be used, and a test send through a chosen release channel's connection; the outbox with its tries and what failed; the alert rules; and subscriptions.
/// Each route runs one of <see cref="DeliveryOperations"/> as the signed-in person, which decides who may and records the call. An administrator's page shows everyone's messages and subscriptions and acts on
/// anyone's (the operations ending in <c>-all</c> and <c>-any</c>); a person's page shows and acts on their own. <b>Nobody reads a message's words but who it is for or an administrator.</b>
/// </summary>
[ApiController]
[Route("api/delivery")]
[Authorize(Policies.Viewer)]
public sealed class DeliveryController(DeliveryOperations operations, OperationPipeline pipeline, CurrentUser currentUser) : ControllerBase
{
    // which of a person's or everyone's operations the page calls; the decision point decides whether the person may
    private bool IsAdmin => currentUser.Role == UserRole.Admin;

    private async Task<IActionResult> RunAsync(Operation operation, JsonObject input, Func<object?, IActionResult> answer, CancellationToken cancellation)
    {
        var result = await OperationActions.RunAsync(pipeline, operation, currentUser, input, cancellation);
        return result.Error is { } error ? OperationActions.Refused(error) : answer(result.Value);
    }

    private static JsonObject Id(Guid id) => OperationActions.Input(("id", id.ToString()));

    /// <summary>A subscription as the Delivery page reads it: its parameters as an object, its schedule and who it is for.</summary>
    private static object Screen(DeliverySubscriptionView s) => new
    {
        id = s.Id, name = s.Name, kind = s.Kind, view = s.View, parameters = s.Parameters is null ? null : JsonNode.Parse(s.Parameters), layout = s.Layout, format = s.Format, widget = s.Widget, channel = s.Channel, channelKind = s.ChannelKind,
        recipient = s.Recipient, inlinePreview = s.InlinePreview, schedule = new { cron = s.Schedule.Cron, timeZone = s.Schedule.TimeZone }, person = s.Person, personName = s.PersonName, owner = s.Owner,
        status = s.Status, statusDetail = s.StatusDetail, nextRunAt = s.NextRunAt, lastRunAt = s.LastRunAt, lastOutcome = s.LastOutcome, lastDetail = s.LastDetail, version = s.Version, channelProblem = s.ChannelProblem,
    };

    private IActionResult One(object? value) => Ok(new { subscription = Screen(((DeliverySubscriptionOne)value!).Subscription) });

    /// <summary>What the install has: the channels with their readiness, the outbox counts, the retry policy, and whether this console can draw a subscription's document.</summary>
    [HttpGet]
    public Task<IActionResult> Overview(CancellationToken ct) => RunAsync(operations.Show, OperationActions.Input(), v =>
    {
        var o = (DeliveryOverview)v!;
        return Ok(new
        {
            problem = o.Problem, canRender = o.CanRender, renderNote = o.RenderNote, isAdmin = IsAdmin, policy = o.Policy, releaseChannels = o.ReleaseChannels, connections = o.Connections,
            connectionKinds = o.ConnectionKinds, channels = o.Channels, outbox = o.Outbox,
        });
    }, ct);

    /// <summary>
    /// Sends a clearly marked test message through the connection a channel is bound to in a release channel (<c>channel</c>, default <c>prod</c>) and works the outbox once, so the answer says what the far side said. A release channel the name is not bound in is refused
    /// naming where it is bound: a test never falls back to another release channel's connection.
    /// </summary>
    [HttpPost("channels/{name}/test")]
    public Task<IActionResult> Test(string name, [FromBody] TestSendBody? body, CancellationToken ct) =>
        RunAsync(operations.ChannelTest, OperationActions.Input(("name", name), ("recipient", body?.Recipient), ("channel", body?.Channel)), Ok, ct);

    /// <summary>The outbox, newest first: an administrator sees every message, a person their own. The words of a message are never in the list.</summary>
    [HttpGet("messages")]
    public Task<IActionResult> Messages([FromQuery] string? status, [FromQuery] string? channel, [FromQuery] string? source, CancellationToken ct, [FromQuery] int limit = 100) =>
        RunAsync(IsAdmin ? operations.MessageListAll : operations.MessageList, OperationActions.Input(("status", status), ("channel", channel), ("source", source), ("limit", limit)), Ok, ct);

    /// <summary>The tries of a message: what the far side said each time.</summary>
    [HttpGet("messages/{id:guid}")]
    public Task<IActionResult> Message(Guid id, CancellationToken ct) => RunAsync(IsAdmin ? operations.MessageShowAny : operations.MessageShow, Id(id), Ok, ct);

    /// <summary>Sends a parked message again (an administrator's act).</summary>
    [HttpPost("messages/{id:guid}/requeue")]
    public Task<IActionResult> Requeue(Guid id, CancellationToken ct) => RunAsync(operations.MessageRequeue, Id(id), Ok, ct);

    // ---- alerts (plan 22a GP16) ----

    /// <summary>The body of an alert rule edit: whether the kind is on, the delivery channel and recipients (no channel: the notification feed only), the cool-down in minutes, the release channel, and the version the editor read (0 for a rule nobody wrote yet).</summary>
    public sealed record AlertRuleBody(bool Enabled, string? Channel, IReadOnlyList<string>? Recipients, int? CooldownMinutes, string? ReleaseChannel, long Version);

    /// <summary>The alert rules (every kind of the fixed set, off until set), what is failing now and has been told, and the channels a rule may name. Nobody reads the recipients but an administrator.</summary>
    [HttpGet("alerts")]
    public Task<IActionResult> Alerts(CancellationToken ct) => RunAsync(operations.AlertList, OperationActions.Input(), Ok, ct);

    /// <summary>Sets one rule. A channel that is not configured, an address that is not one and a stale version are refused with the reason.</summary>
    [HttpPut("alerts/{kind}")]
    public Task<IActionResult> SetAlert(string kind, [FromBody] AlertRuleBody body, CancellationToken ct) =>
        RunAsync(operations.AlertSet, OperationActions.Input(("kind", kind), ("enabled", body.Enabled), ("version", body.Version), ("channel", body.Channel),
            ("recipients", body.Recipients is null ? null : new JsonArray([.. body.Recipients.Select(r => (JsonNode?)JsonValue.Create(r))])), ("cooldown_minutes", body.CooldownMinutes), ("release_channel", body.ReleaseChannel)), Ok, ct);

    // ---- subscriptions ----

    /// <summary>The subscriptions: a person's own, or with <c>all=true</c> (an administrator) everyone's.</summary>
    [HttpGet("subscriptions")]
    public Task<IActionResult> Subscriptions(CancellationToken ct, [FromQuery] bool all = false) => RunAsync(all ? operations.SubscriptionListAll : operations.SubscriptionList, OperationActions.Input(), v =>
    {
        var list = (DeliverySubscriptionList)v!;
        return Ok(new { subscriptions = list.Subscriptions.Select(Screen), channels = list.Channels, canRender = list.CanRender });
    }, ct);

    /// <summary>Subscribes the signed-in person (or, for an administrator, another with <c>for</c>) to a dashboard or a report.</summary>
    [HttpPost("subscriptions")]
    public Task<IActionResult> Create([FromBody] JsonObject body, CancellationToken ct, [FromQuery(Name = "for")] string? person = null)
    {
        IActionResult Created(object? v)
        {
            var made = ((DeliverySubscriptionOne)v!).Subscription;
            return base.Created($"/api/delivery/subscriptions/{made.Id}", new { subscription = Screen(made) });
        }
        // the name goes beside the request too, so the audit entry names the subscription
        var name = body["name"] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
        return person is not null && person != currentUser.Id
            ? RunAsync(operations.SubscriptionCreateFor, OperationActions.Input(("person", person), ("request", body.DeepClone()), ("name", name)), Created, ct)
            : RunAsync(operations.SubscriptionCreate, OperationActions.Input(("request", body.DeepClone()), ("name", name)), Created, ct);
    }

    /// <summary>Changes what a subscription asks for (it is active again; a stale <c>version</c> is refused with the current one).</summary>
    [HttpPut("subscriptions/{id:guid}")]
    public Task<IActionResult> Update(Guid id, [FromBody] JsonObject body, CancellationToken ct, [FromQuery] long? version = null) =>
        RunAsync(IsAdmin ? operations.SubscriptionUpdateAny : operations.SubscriptionUpdate, OperationActions.Input(("id", id.ToString()), ("request", body.DeepClone()), ("version", version)), One, ct);

    [HttpDelete("subscriptions/{id:guid}")]
    public Task<IActionResult> Delete(Guid id, CancellationToken ct) => RunAsync(IsAdmin ? operations.SubscriptionRemoveAny : operations.SubscriptionRemove, Id(id), _ => NoContent(), ct);

    [HttpPost("subscriptions/{id:guid}/pause")]
    public Task<IActionResult> Pause(Guid id, CancellationToken ct) => RunAsync(IsAdmin ? operations.SubscriptionPauseAny : operations.SubscriptionPause, Id(id), One, ct);

    /// <summary>Sets a paused or stopped subscription going again at its next time.</summary>
    [HttpPost("subscriptions/{id:guid}/resume")]
    public Task<IActionResult> Resume(Guid id, CancellationToken ct) => RunAsync(IsAdmin ? operations.SubscriptionResumeAny : operations.SubscriptionResume, Id(id), One, ct);

    /// <summary>Renders and sends a subscription now, whatever its schedule says. This needs a process that can draw the document; a console that cannot says so (409).</summary>
    [HttpPost("subscriptions/{id:guid}/run")]
    public Task<IActionResult> RunNow(Guid id, CancellationToken ct) => RunAsync(IsAdmin ? operations.SubscriptionRunAny : operations.SubscriptionRun, Id(id), v =>
    {
        var ran = (DeliverySubscriptionRan)v!;
        return Ok(new { result = ran.Result, subscription = Screen(ran.Subscription) });
    }, ct);

    [HttpGet("subscriptions/{id:guid}/runs")]
    public Task<IActionResult> Runs(Guid id, CancellationToken ct) => RunAsync(IsAdmin ? operations.SubscriptionRunsAny : operations.SubscriptionRuns, Id(id), Ok, ct);
}
