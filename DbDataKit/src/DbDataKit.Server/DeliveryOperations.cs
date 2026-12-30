using System.ComponentModel;
using System.Text.Json.Nodes;
using DbDataKit.Cli;
using DbDataKit.Delivery;
using DbDataKit.Operations;
using DbDataKit.State;

namespace DbDataKit.Server;

/// <summary>The input of an operation of the delivery area that takes nothing.</summary>
public sealed record DeliveryNoInput;

/// <summary>How the outbox tries a message again: how many tries, the waits between them and how long a sender holds a message.</summary>
public sealed record DeliveryPolicyView(int MaxAttempts, IReadOnlyList<int> BackoffSeconds, int LeaseSeconds);

/// <summary>A connection a channel can be bound to: its name, kind and where it sends.</summary>
public sealed record DeliveryConnectionView(string Name, string Kind, string? Target);

/// <summary>A kind of connection a channel sends through, in words.</summary>
public sealed record DeliveryConnectionKindView(string Kind, string Description);

/// <summary>
/// What the install's delivery has: the channels with the connection each release channel binds and whether it can be used, the outbox's counts, the retry policy, and whether this console can draw a
/// subscription's document.
/// </summary>
public sealed record DeliveryOverview(string? Problem, bool CanRender, string? RenderNote, DeliveryPolicyView Policy, IReadOnlyList<string> ReleaseChannels, IReadOnlyList<DeliveryConnectionView> Connections,
    IReadOnlyList<DeliveryConnectionKindView> ConnectionKinds, IReadOnlyList<ChannelView> Channels, IReadOnlyDictionary<string, int> Outbox);

/// <summary>An attachment of a message: its name, type and size; never its bytes.</summary>
public sealed record DeliveryAttachmentView(string Name, string MediaType, long Size);

/// <summary>A message of the outbox, without its words: where it goes, its status and its tries.</summary>
public sealed record DeliveryMessageView(Guid Id, string Channel, string ReleaseChannel, string Subject, IReadOnlyList<string> Recipients, string? Source, string? OwnerPerson, string Status, int Attempts,
    DateTimeOffset NextAttemptAt, string? LastOutcome, string? LastDetail, DateTimeOffset CreatedAt, DateTimeOffset? SettledAt, IReadOnlyList<DeliveryAttachmentView> Attachments);

/// <summary>One try of a message: which sender, how it ended and what the far side said.</summary>
public sealed record DeliveryAttemptView(int Number, string Sender, string Outcome, string? Detail, DateTimeOffset StartedAt, DateTimeOffset FinishedAt);

/// <summary>The input of <c>delivery-channel test</c>.</summary>
public sealed record DeliveryChannelTestInput(
    [property: Description("The channel's name, as delivery show lists it.")] string Name,
    [property: Description("Where an email test goes; your own address when left out. A webhook channel ignores it.")] string? Recipient = null,
    [property: Description("The release channel whose connection the test goes through, such as test; prod when left out.")] string? Channel = null);

/// <summary>A test message sent: the release channel and connection it went through, and the message with its tries.</summary>
public sealed record DeliveryTestSent(Guid Id, string ReleaseChannel, string? Connection, DeliveryMessageView Message, IReadOnlyList<DeliveryAttemptView> Attempts);

/// <summary>The input of <c>message list</c> and <c>message list-all</c>.</summary>
public sealed record DeliveryMessageListInput(
    [property: Description("Only messages of this status: pending, sending, sent or dead (parked).")] string? Status = null,
    [property: Description("Only messages of this channel.")] string? Channel = null,
    [property: Description("Only messages from this source, such as test or subscription:<id>.")] string? Source = null,
    [property: Description("At most this many, 1 to 500; 100 when left out.")] int? Limit = null);

/// <summary>Messages of the outbox, newest first.</summary>
public sealed record DeliveryMessageList(IReadOnlyList<DeliveryMessageView> Messages);

/// <summary>The input of an operation on one message.</summary>
public sealed record DeliveryMessageInput([property: Description("The message's id, as message list gives it.")] Guid Id);

/// <summary>A message with its tries.</summary>
public sealed record DeliveryMessageShown(DeliveryMessageView Message, IReadOnlyList<DeliveryAttemptView> Attempts);

/// <summary>A message sent again.</summary>
public sealed record DeliveryMessageRequeued(DeliveryMessageView Message);

/// <summary>An alert rule: whether its kind is on, the channel and recipients it is sent to (none: the notification feed only), its cool-down and its release channel.</summary>
public sealed record DeliveryAlertRuleView(string Kind, string Title, bool Enabled, string? Channel, IReadOnlyList<string> Recipients, int CooldownMinutes, string? ReleaseChannel, long Version, int? Days = null, bool TakesDays = false);

/// <summary>Something failing now that an alert has told: where, which kind, to whom (none: the channel) and when.</summary>
public sealed record DeliveryAlertFailingView(string Source, string Kind, string? Recipient, DateTimeOffset LastSentAt, string? Message);

/// <summary>The alert rules (every kind, off until set; none when <c>alerts.yml</c> cannot be read, with <paramref name="Problem"/> saying why), what is failing now, the channels a rule may name and,
/// for each Runner and Gateway a rule that is on applies to, whether it can send it itself.</summary>
public sealed record DeliveryAlerts(IReadOnlyList<DeliveryAlertRuleView> Rules, IReadOnlyList<DeliveryAlertFailingView> Failing, IReadOnlyList<string> Channels, IReadOnlyList<string> ReleaseChannels, string? Problem = null,
    IReadOnlyList<ServerAlertState>? Servers = null);

/// <summary>The input of <c>alert set</c>.</summary>
public sealed record DeliveryAlertSetInput(
    [property: Description("The kind of alert, as alert list names it.")] string Kind,
    [property: Description("Whether the kind is on.")] bool Enabled,
    [property: Description("The version of the rule you read (0 for one nobody set yet); a rule changed since is refused.")] long Version,
    [property: Description("The delivery channel it is sent through; the notification feed only when left out.")] string? Channel = null,
    [property: Description("The email addresses it is sent to; needs a channel.")] IReadOnlyList<string>? Recipients = null,
    [property: Description("How many minutes pass before the same failure is told again; 60 when left out.")] int? CooldownMinutes = null,
    [property: Description("The release channel whose connection it is sent through; prod when left out.")] string? ReleaseChannel = null,
    [property: Description("For certificate-expiry, how many days before a certificate ends it is told (7 when left out); for old-backup, how old the last backup may be (twice the server's backup interval when left out).")] int? Days = null);

/// <summary>The alert rule as set.</summary>
public sealed record DeliveryAlertSet(DeliveryAlertRuleView Rule);

/// <summary>When a subscription is sent: a cron line and its time zone.</summary>
public sealed record DeliveryScheduleView(string Cron, string TimeZone);

/// <summary>A subscription: what it sends, how and when, to whom, and how its last run went. <see cref="Parameters"/> is the view's parameters as JSON text.</summary>
public sealed record DeliverySubscriptionView(Guid Id, string Name, string Kind, string View, string? Parameters, string? Layout, string Format, string? Widget, string Channel, string? ChannelKind,
    string? Recipient, bool InlinePreview, DeliveryScheduleView Schedule, string Person, string PersonName, string Owner, string Status, string? StatusDetail, DateTimeOffset? NextRunAt,
    DateTimeOffset? LastRunAt, string? LastOutcome, string? LastDetail, long Version, string? ChannelProblem);

/// <summary>Subscriptions, the channels one may name, and whether this console can draw a document.</summary>
public sealed record DeliverySubscriptionList(IReadOnlyList<DeliverySubscriptionView> Subscriptions, IReadOnlyList<string> Channels, bool CanRender);

/// <summary>The input of <c>subscription create</c>.</summary>
public sealed record DeliverySubscriptionCreateInput(
    [property: Description("The subscription as the Delivery page's form writes it: name, kind (dashboard, report or page), view, parameters, layout, format, widget, channel, recipient, inline_preview and schedule {cron, time_zone}.")] JsonObject Request,
    [property: Description("The subscription's name, when the request leaves it out.")] string? Name = null);

/// <summary>The input of <c>subscription create-for</c>.</summary>
public sealed record DeliverySubscriptionCreateForInput(
    [property: Description("The person it is for, by their id.")] string Person,
    [property: Description("The subscription, as for subscription create.")] JsonObject Request,
    [property: Description("The subscription's name, when the request leaves it out.")] string? Name = null);

/// <summary>The input of an operation on one subscription.</summary>
public sealed record DeliverySubscriptionInput([property: Description("The subscription's id, as subscription list gives it.")] Guid Id);

/// <summary>The input of <c>subscription update</c>.</summary>
public sealed record DeliverySubscriptionUpdateInput(
    [property: Description("The subscription's id.")] Guid Id,
    [property: Description("What it asks for now, as for subscription create.")] JsonObject Request,
    [property: Description("The version you read; a subscription changed since is refused. The current one when left out.")] long? Version = null);

/// <summary>One subscription.</summary>
public sealed record DeliverySubscriptionOne(DeliverySubscriptionView Subscription);

/// <summary>A subscription removed.</summary>
public sealed record DeliverySubscriptionRemoved(Guid Id);

/// <summary>How a send now went: the outcome, in words, and the message it wrote.</summary>
public sealed record DeliverySendResult(string Outcome, string? Detail, Guid? MessageId);

/// <summary>A subscription sent now, and the subscription after it.</summary>
public sealed record DeliverySubscriptionRan(DeliverySendResult Result, DeliverySubscriptionView Subscription);

/// <summary>One run of a subscription.</summary>
public sealed record DeliverySubscriptionRunView(string Outcome, string? Detail, DateTimeOffset StartedAt, DateTimeOffset FinishedAt, Guid? MessageId, string? RunId);

/// <summary>The runs of a subscription, newest first.</summary>
public sealed record DeliverySubscriptionRuns(IReadOnlyList<DeliverySubscriptionRunView> Runs);

/// <summary>
/// The Delivery page as operations: the channels and the outbox (<c>delivery show</c>, a channel's test, the messages, sending a parked one again), the alert rules, and the subscriptions.
/// The Delivery page (<see cref="DeliveryController"/>) and an agent call these through the pipeline as the signed-in person.
/// <para>
/// A person's own and everyone's are separate operations, so the decision point alone decides by the role: <c>message list</c>, <c>message show</c> and the <c>subscription</c> operations act on
/// the person's own messages and subscriptions (a subscription is theirs when it is for them or they made it), and the operations that end in <c>-all</c>, <c>-any</c> or <c>-for</c> act on
/// anyone's and need <c>admin</c>. Testing a channel, sending a message again and the alert rules need <c>admin</c>; the rest needs <c>viewer</c>. A refusal keeps the code the Delivery API
/// answered with (<c>not_found</c>, <c>not_bound</c>, <c>stale</c>, ...).
/// </para>
/// Design: docs/agent-tools.md#the-consoles-delivery
/// </summary>
public sealed class DeliveryOperations(ConsoleDelivery delivery, ConsoleServerAlerts? servers = null, ConsoleConfigDistribution? distribution = null)
{
    private static Traits Changes => TraitTable.For(EffectClass.RepoFilesOnly);

    private static IReadOnlyList<OperationNeed> Viewer => [Need.OnServer(OperationRoles.Viewer)];

    private static IReadOnlyList<OperationNeed> Admin => [Need.OnServer(OperationRoles.Admin)];

    // ---- the channels and the outbox ----

    public Operation<DeliveryNoInput, DeliveryOverview> Show => new("delivery", "show", "Shows the install's delivery: each channel with the connection each release channel binds and whether it can be used, the outbox's counts and the retry policy", EffectClass.OfflineOnly,
        async (_, _, ct) => new DeliveryOverview(delivery.Problem, delivery.CanRender, delivery.CanRender ? null : ConsoleNoRenderer.Words,
            new DeliveryPolicyView(delivery.Settings.Policy.MaxAttempts, [.. delivery.Settings.Policy.Backoff.Select(b => (int)b.TotalSeconds)], (int)delivery.Settings.Policy.Lease.TotalSeconds),
            delivery.ReleaseChannels, [.. delivery.Usable().Select(c => new DeliveryConnectionView(c.Name, c.Kind, c.Target))],
            [new("smtp", "A mail server: mail channels send through it."), new("http", "A webhook (Slack, Teams, a signed webhook): an `http` connection with a `webhook:` section.")],
            await delivery.ChannelViewsAsync(ct), delivery.Outbox.Counts()))
    { Needs = Viewer };

    public Operation<DeliveryChannelTestInput, DeliveryTestSent> ChannelTest => new("delivery-channel", "test",
        "Sends a clearly marked test message through the connection a channel is bound to in a release channel, and says what the far side answered", EffectClass.RepoFilesOnly,
        async (caller, input, ct) => await TestAsync(caller, input, ct))
    { Needs = Admin, TargetInput = ["name"], ChannelInput = "channel", Traits = Changes | Traits.Outward };

    public Operation<DeliveryMessageListInput, DeliveryMessageList> MessageList => new("message", "list", "Lists your messages in the outbox, newest first, without their words", EffectClass.OfflineOnly,
        (caller, input, _) => Task.FromResult(Messages(input, caller.Person)))
    { Needs = Viewer };

    public Operation<DeliveryMessageListInput, DeliveryMessageList> MessageListAll => new("message", "list-all", "Lists everyone's messages in the outbox, newest first, without their words", EffectClass.OfflineOnly,
        (_, input, _) => Task.FromResult(Messages(input, null)))
    { Needs = Admin };

    public Operation<DeliveryMessageInput, DeliveryMessageShown> MessageShow => new("message", "show", "Shows one of your messages with each try and what the far side said", EffectClass.OfflineOnly,
        (caller, input, _) => Task.FromResult(Message(input.Id, caller.Person)))
    { Needs = Viewer, TargetInput = ["id"] };

    public Operation<DeliveryMessageInput, DeliveryMessageShown> MessageShowAny => new("message", "show-any", "Shows anyone's message with each try and what the far side said", EffectClass.OfflineOnly,
        (_, input, _) => Task.FromResult(Message(input.Id, null)))
    { Needs = Admin, TargetInput = ["id"] };

    public Operation<DeliveryMessageInput, DeliveryMessageRequeued> MessageRequeue => new("message", "requeue", "Sends a parked (dead) message again", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(delivery.Outbox.Requeue(input.Id)
            ? new DeliveryMessageRequeued(View(delivery.Outbox.Find(input.Id)!))
            : throw Refusal(OperationFailures.Conflict, "not_parked", "Only a parked (dead) message can be sent again.")))
    { Needs = Admin, TargetInput = ["id"], Traits = Changes | Traits.Outward };

    // ---- alerts ----

    public Operation<DeliveryNoInput, DeliveryAlerts> AlertList => new("alert", "list",
        "Lists the alert rules (every kind, off until set), what is failing now and has been told, the channels a rule may name, and whether each Runner and Gateway can send its own alerts", EffectClass.OfflineOnly,
        async (_, _, ct) => new DeliveryAlerts([.. (delivery.AlertRules.Read().Rules ?? []).Select(View)],
            [.. delivery.Alerts.States(failingOnly: true).Select(s => new DeliveryAlertFailingView(s.Source, s.Kind, s.Recipient == AlertStateRow.ChannelRecipient ? null : s.Recipient, s.LastSentAt, s.LastMessage))],
            delivery.Channels.Names, delivery.ReleaseChannels, delivery.AlertRules.Problem,
            servers is null || distribution is null ? [] : await servers.StatusAsync(distribution.Statuses(), ct)))
    { Needs = Admin };

    public Operation<DeliveryAlertSetInput, DeliveryAlertSet> AlertSet => new("alert", "set", "Sets one alert rule: whether its kind is on, its channel and recipients, its cool-down and its release channel", EffectClass.RepoFilesOnly,
        (_, input, _) => Task.FromResult(SetAlert(input)))
    { Needs = Admin, TargetInput = ["kind"], ChannelInput = "release_channel", Traits = Changes };

    // ---- subscriptions ----

    public Operation<DeliveryNoInput, DeliverySubscriptionList> SubscriptionList => new("subscription", "list", "Lists your subscriptions to dashboards, reports and pages", EffectClass.OfflineOnly,
        (caller, _, _) => Task.FromResult(Subscriptions(caller.Person)))
    { Needs = Viewer };

    public Operation<DeliveryNoInput, DeliverySubscriptionList> SubscriptionListAll => new("subscription", "list-all", "Lists everyone's subscriptions", EffectClass.OfflineOnly,
        (_, _, _) => Task.FromResult(Subscriptions(null)))
    { Needs = Admin };

    public Operation<DeliverySubscriptionCreateInput, DeliverySubscriptionOne> SubscriptionCreate => new("subscription", "create", "Subscribes you to a dashboard, a report or a page, sent on a schedule through a channel", EffectClass.RepoFilesOnly,
        (caller, input, _) => Task.FromResult(Create(Named(input.Request, input.Name), caller.Person, caller.Person)))
    { Needs = Viewer, TargetInput = ["name"], Traits = Changes };

    public Operation<DeliverySubscriptionCreateForInput, DeliverySubscriptionOne> SubscriptionCreateFor => new("subscription", "create-for", "Subscribes another person to a dashboard, a report or a page", EffectClass.RepoFilesOnly,
        (caller, input, _) => Task.FromResult(delivery.Users.Get(input.Person) is null
            ? throw Refusal(OperationFailures.NotFound, "not_found", $"There is no person '{input.Person}'.")
            : Create(Named(input.Request, input.Name), input.Person, caller.Person)))
    { Needs = Admin, TargetInput = ["person"], Traits = Changes };

    public Operation<DeliverySubscriptionUpdateInput, DeliverySubscriptionOne> SubscriptionUpdate => Updating("update", "Changes what one of your subscriptions asks for; it is active again", any: false);

    public Operation<DeliverySubscriptionUpdateInput, DeliverySubscriptionOne> SubscriptionUpdateAny => Updating("update-any", "Changes what anyone's subscription asks for; it is active again", any: true);

    public Operation<DeliverySubscriptionInput, DeliverySubscriptionRemoved> SubscriptionRemove => Removing("remove", "Removes one of your subscriptions", any: false);

    public Operation<DeliverySubscriptionInput, DeliverySubscriptionRemoved> SubscriptionRemoveAny => Removing("remove-any", "Removes anyone's subscription", any: true);

    public Operation<DeliverySubscriptionInput, DeliverySubscriptionOne> SubscriptionPause => Pausing("pause", "Pauses one of your subscriptions: it is not sent until it is resumed", any: false, pause: true);

    public Operation<DeliverySubscriptionInput, DeliverySubscriptionOne> SubscriptionPauseAny => Pausing("pause-any", "Pauses anyone's subscription", any: true, pause: true);

    public Operation<DeliverySubscriptionInput, DeliverySubscriptionOne> SubscriptionResume => Pausing("resume", "Sets one of your paused or stopped subscriptions going again at its next time", any: false, pause: false);

    public Operation<DeliverySubscriptionInput, DeliverySubscriptionOne> SubscriptionResumeAny => Pausing("resume-any", "Sets anyone's paused or stopped subscription going again at its next time", any: true, pause: false);

    public Operation<DeliverySubscriptionInput, DeliverySubscriptionRan> SubscriptionRun => Running("run", "Draws and sends one of your subscriptions now, whatever its schedule says", any: false);

    public Operation<DeliverySubscriptionInput, DeliverySubscriptionRan> SubscriptionRunAny => Running("run-any", "Draws and sends anyone's subscription now", any: true);

    public Operation<DeliverySubscriptionInput, DeliverySubscriptionRuns> SubscriptionRuns => Reading("runs", "Lists the runs of one of your subscriptions, newest first", any: false);

    public Operation<DeliverySubscriptionInput, DeliverySubscriptionRuns> SubscriptionRunsAny => Reading("runs-any", "Lists the runs of anyone's subscription, newest first", any: true);

    /// <summary>Every operation of the delivery area, in the order of the golden list of tools.</summary>
    public IReadOnlyList<Operation> All =>
    [
        Show, ChannelTest, MessageList, MessageListAll, MessageShow, MessageShowAny, MessageRequeue,
        AlertList, AlertSet,
        SubscriptionList, SubscriptionListAll, SubscriptionCreate, SubscriptionCreateFor,
        SubscriptionUpdate, SubscriptionUpdateAny, SubscriptionRemove, SubscriptionRemoveAny, SubscriptionPause, SubscriptionPauseAny,
        SubscriptionResume, SubscriptionResumeAny, SubscriptionRun, SubscriptionRunAny, SubscriptionRuns, SubscriptionRunsAny,
    ];

    private Operation<DeliverySubscriptionUpdateInput, DeliverySubscriptionOne> Updating(string verb, string summary, bool any) => new("subscription", verb, summary, EffectClass.RepoFilesOnly,
        (caller, input, _) =>
        {
            var row = Mine(input.Id, any ? null : caller.Person);
            var spec = Read(input.Request);
            var next = SubscriptionSpec.Next(spec.Fields.Cron, spec.Fields.TimeZone, delivery.Time.GetUtcNow()) ?? delivery.Time.GetUtcNow();
            if (!delivery.Subscriptions.Update(input.Id, spec.Fields, next, input.Version ?? row.Version))
                throw Refusal(OperationFailures.Conflict, "stale", $"The subscription was changed by someone else (its version is now {delivery.Subscriptions.Find(input.Id)?.Version}); open it again.");
            return Task.FromResult(new DeliverySubscriptionOne(View(delivery.Subscriptions.Find(input.Id)!)));
        })
    { Needs = any ? Admin : Viewer, TargetInput = ["id"], Traits = Changes };

    private Operation<DeliverySubscriptionInput, DeliverySubscriptionRemoved> Removing(string verb, string summary, bool any) => new("subscription", verb, summary, EffectClass.RepoFilesOnly,
        (caller, input, _) =>
        {
            Mine(input.Id, any ? null : caller.Person);
            delivery.Subscriptions.Delete(input.Id);
            return Task.FromResult(new DeliverySubscriptionRemoved(input.Id));
        })
    { Needs = any ? Admin : Viewer, TargetInput = ["id"], Traits = Changes | Traits.Deletes };

    private Operation<DeliverySubscriptionInput, DeliverySubscriptionOne> Pausing(string verb, string summary, bool any, bool pause) => new("subscription", verb, summary, EffectClass.RepoFilesOnly,
        (caller, input, _) =>
        {
            var row = Mine(input.Id, any ? null : caller.Person);
            if (pause) delivery.Subscriptions.SetStatus(input.Id, SubscriptionStatus.Paused, null, null);
            else delivery.Subscriptions.SetStatus(input.Id, SubscriptionStatus.Active, null, SubscriptionSpec.Next(row.Fields.Cron, row.Fields.TimeZone, delivery.Time.GetUtcNow()) ?? delivery.Time.GetUtcNow());
            return Task.FromResult(new DeliverySubscriptionOne(View(delivery.Subscriptions.Find(input.Id)!)));
        })
    { Needs = any ? Admin : Viewer, TargetInput = ["id"], Traits = Changes };

    private Operation<DeliverySubscriptionInput, DeliverySubscriptionRan> Running(string verb, string summary, bool any) => new("subscription", verb, summary, EffectClass.RepoFilesOnly,
        async (caller, input, ct) =>
        {
            Mine(input.Id, any ? null : caller.Person);
            if (!delivery.CanRender) throw Refusal(OperationFailures.Conflict, "cannot_render", ConsoleNoRenderer.Words);
            var result = await delivery.Runner.RunNowAsync(input.Id, ct);
            return new DeliverySubscriptionRan(new DeliverySendResult(result.Outcome, result.Detail, result.MessageId), View(delivery.Subscriptions.Find(input.Id)!));
        })
    { Needs = any ? Admin : Viewer, TargetInput = ["id"], Traits = Changes | Traits.Outward };

    private Operation<DeliverySubscriptionInput, DeliverySubscriptionRuns> Reading(string verb, string summary, bool any) => new("subscription", verb, summary, EffectClass.OfflineOnly,
        (caller, input, _) =>
        {
            Mine(input.Id, any ? null : caller.Person);
            return Task.FromResult(new DeliverySubscriptionRuns([.. delivery.Subscriptions.Runs(input.Id).Select(r => new DeliverySubscriptionRunView(r.Outcome, r.Detail, r.StartedAt, r.FinishedAt, r.MessageId, r.RunId))]));
        })
    { Needs = any ? Admin : Viewer, TargetInput = ["id"] };

    private async Task<DeliveryTestSent> TestAsync(OperationCaller caller, DeliveryChannelTestInput input, CancellationToken ct)
    {
        var name = input.Name;
        if (!delivery.Channels.Names.Contains(name, StringComparer.OrdinalIgnoreCase))
            throw Refusal(OperationFailures.NotFound, "not_found", $"There is no channel '{name}' in the delivery: section ({(delivery.Channels.Names.Count == 0 ? "it has no channels" : string.Join(", ", delivery.Channels.Names))}).");
        var release = string.IsNullOrWhiteSpace(input.Channel) ? null : input.Channel.Trim();
        var resolution = delivery.Channels.Resolve(name, release);
        // a release channel the name is not bound in is refused naming where it is bound: a test never falls back to another release channel's connection
        if (resolution.Channel is not { } channel) throw Refusal(OperationFailures.Conflict, resolution.Retryable ? "connection_unusable" : "not_bound", resolution.Problem ?? "The channel cannot be used.");
        release = resolution.ReleaseChannel;
        var person = delivery.Users.Get(caller.Person);
        var recipient = string.IsNullOrWhiteSpace(input.Recipient) ? person?.Email : input.Recipient.Trim();
        if (channel.Kind == "email" && recipient is null) throw Refusal(null, "invalid", "An email test needs an address: type one, or give your own account an email address.");
        var text = $"THIS IS A TEST MESSAGE from the DbData console, sent by {person?.DisplayName ?? caller.Person} through the channel '{channel.Name}' in the release channel '{release}' (the connection '{resolution.Connection}'). It is not an alert and nothing needs doing. If you can read it, the channel works.";
        var id = await delivery.Service.SendAsync(new DeliveryRequest(channel.Name, $"[TEST, {release}] DbData test message", recipient is null ? null : [recipient], text, $"<p><b>THIS IS A TEST MESSAGE</b></p><p>{System.Net.WebUtility.HtmlEncode(text)}</p>", Source: "test", OwnerPerson: caller.Person, ReleaseChannel: release), ct);
        await delivery.Service.RunOnceAsync(ct);
        return new DeliveryTestSent(id, release, resolution.Connection, View(delivery.Outbox.Find(id)!), [.. delivery.Outbox.Attempts(id).Select(View)]);
    }

    private DeliveryMessageList Messages(DeliveryMessageListInput input, string? owner)
    {
        if (input.Status is { } status && !DeliveryModule.MessageStatuses.Contains(status)) throw Refusal(null, "invalid", $"status is one of {string.Join(", ", DeliveryModule.MessageStatuses)}.");
        return new([.. delivery.Outbox.List(input.Status, input.Channel, input.Source, owner, Math.Clamp(input.Limit ?? 100, 1, 500)).Select(View)]);
    }

    private DeliveryMessageShown Message(Guid id, string? owner)
    {
        // nobody reads a message but who it is for or an administrator: someone else's message is not there for a person
        var row = delivery.Outbox.Find(id);
        if (row is null || (owner is not null && row.OwnerPerson != owner)) throw Refusal(OperationFailures.NotFound, "not_found", "There is no such message.");
        return new(View(row), [.. delivery.Outbox.Attempts(id).Select(View)]);
    }

    private DeliveryAlertSet SetAlert(DeliveryAlertSetInput input)
    {
        if (!AlertKinds.All.Contains(input.Kind)) throw Refusal(OperationFailures.NotFound, "not_found", $"There is no kind of alert '{input.Kind}' ({string.Join(", ", AlertKinds.All)}).");
        var channel = string.IsNullOrWhiteSpace(input.Channel) ? null : input.Channel.Trim();
        if (channel is not null && delivery.Channels.Find(channel) is null && !delivery.Channels.Names.Contains(channel, StringComparer.OrdinalIgnoreCase))
            throw Refusal(null, "unknown_channel", $"The channel '{channel}' is not configured ({(delivery.Channels.Names.Count == 0 ? "no channel is bound yet: bind one on this page" : "channels: " + string.Join(", ", delivery.Channels.Names))}).");
        var recipients = (input.Recipients ?? []).Select(r => r.Trim()).Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (recipients.FirstOrDefault(r => !AlertRulesFile.IsAddress(r)) is { } bad) throw Refusal(null, "invalid", $"'{bad}' is not an email address.");
        if (recipients.Count > 0 && channel is null) throw Refusal(null, "invalid", "Recipients need a channel; with no channel the alert is shown in the notification feed only.");
        try
        {
            var rule = new AlertRule(input.Kind, input.Enabled, channel, recipients, input.CooldownMinutes ?? AlertRule.DefaultCooldownMinutes, string.IsNullOrWhiteSpace(input.ReleaseChannel) ? null : input.ReleaseChannel.Trim()) { Days = input.Days };
            return delivery.AlertRules.Set(rule, input.Version)
                ? new DeliveryAlertSet(View(delivery.AlertRules.Rules().Single(r => r.Kind == input.Kind)))
                : throw Refusal(OperationFailures.Conflict, "stale", "Another administrator changed this rule first; reload it.");
        }
        catch (ArgumentException e)
        {
            throw new OperationFailedException(e.Message, e) { Code = "invalid" };
        }
        catch (InvalidOperationException e)
        {
            throw new OperationFailedException(e.Message, e) { Reason = OperationFailures.Conflict, Code = "unreadable" };
        }
    }

    private DeliverySubscriptionList Subscriptions(string? person) =>
        new([.. delivery.Subscriptions.List(person: person).Select(View)], delivery.Channels.Names, delivery.CanRender);

    /// <summary>The request read by the strict reader, with the kind of the channel it names stored beside it (the Gateway, which draws the document and has no channels, writes the message to the shared outbox by it).</summary>
    private SubscriptionSpec Read(JsonObject request)
    {
        SubscriptionSpec spec;
        try { spec = SubscriptionSpec.Read(request, "request"); }
        catch (SubscriptionSpecException e) { throw new OperationFailedException(e.Message, e) { Code = "invalid" }; }
        return delivery.Channels.Find(spec.Fields.Channel) is not { } channel
            ? throw Refusal(null, "unknown_channel", $"The channel '{spec.Fields.Channel}' is not configured ({(delivery.Channels.Names.Count == 0 ? "the delivery: section has no channels" : "channels: " + string.Join(", ", delivery.Channels.Names))}).")
            : new SubscriptionSpec(spec.Fields with { ChannelKind = channel.Kind });
    }

    /// <summary>The request with the name the input gives beside it, when the request has none.</summary>
    private static JsonObject Named(JsonObject request, string? name)
    {
        if (name is null || request.ContainsKey("name")) return request;
        var named = (JsonObject)request.DeepClone();
        named["name"] = name;
        return named;
    }

    private DeliverySubscriptionOne Create(JsonObject request, string subscriber, string owner)
    {
        var spec = Read(request);
        var next = SubscriptionSpec.Next(spec.Fields.Cron, spec.Fields.TimeZone, delivery.Time.GetUtcNow()) ?? delivery.Time.GetUtcNow();
        var id = delivery.Subscriptions.Create(spec.Fields, subscriber, delivery.Users.Get(subscriber)?.DisplayName, owner, next);
        return new(View(delivery.Subscriptions.Find(id)!));
    }

    /// <summary>The subscription when <paramref name="person"/> may act on it (it is for them, or they made it; anyone's when null); one that is someone else's is not there for them.</summary>
    private SubscriptionRow Mine(Guid id, string? person)
    {
        var row = delivery.Subscriptions.Find(id);
        if (row is null || (person is not null && row.Person != person && row.Owner != person)) throw Refusal(OperationFailures.NotFound, "not_found", "There is no such subscription.");
        return row;
    }

    private static OperationFailedException Refusal(string? reason, string code, string message) => new(message) { Reason = reason, Code = code };

    private static DeliveryMessageView View(MessageRow m) => new(m.Id, m.Channel, m.Release, m.Subject, m.Recipients, m.Source, m.OwnerPerson, m.Status, m.Attempts, m.NextAttemptAt,
        m.LastOutcome, m.LastDetail, m.CreatedAt, m.SettledAt, [.. m.Attachments.Select(a => new DeliveryAttachmentView(a.Name, a.MediaType, a.Size))]);

    private static DeliveryAttemptView View(AttemptRow a) => new(a.Number, a.Sender, a.Outcome, a.Detail, a.StartedAt, a.FinishedAt);

    private static DeliveryAlertRuleView View(AlertRule r) => new(r.Kind, AlertKinds.Title(r.Kind), r.Enabled, r.Channel, r.Recipients, r.CooldownMinutes, r.ReleaseChannel, r.Version, r.EffectiveDays, AlertKinds.TakesDays(r.Kind));

    private DeliverySubscriptionView View(SubscriptionRow s) => new(s.Id, s.Fields.Name, s.Fields.Kind, s.Fields.ViewName, s.Fields.Parameters?.ToJsonString(), s.Fields.Layout, s.Fields.ExportFormat, s.Fields.Widget,
        s.Fields.Channel, s.Fields.ChannelKind, s.Fields.Recipient, s.Fields.InlinePreview, new DeliveryScheduleView(s.Fields.Cron, s.Fields.TimeZone), s.Person,
        s.PersonName ?? delivery.Users.Get(s.Person)?.DisplayName ?? s.Person, s.Owner, s.Status, s.StatusDetail, s.NextRunAt, s.LastRunAt, s.LastOutcome, s.LastDetail, s.Version,
        delivery.Channels.Find(s.Fields.Channel) is null ? $"The channel '{s.Fields.Channel}' is not configured." : null);
}
