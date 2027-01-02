using DbDataKit.Monitoring;
using DbDataKit.State;
using Microsoft.Extensions.Logging;

namespace DbDataKit.Delivery;

/// <summary>One thing an alert source says is wrong right now: <paramref name="Source"/> names what (a job, a dataset, a preview; stable from one reading to the next, so the cool-down and the recovery find it again).</summary>
public sealed record AlertReading(string Kind, string Source, string Message, Severity Severity = Severity.Error);

/// <summary>Something that can say what is wrong right now (plan 22a GP16): the health rules over runs, the approvals waiting, the previews about to expire. Each host registers the ones it has.</summary>
public interface IAlertSource
{
    Task<IReadOnlyList<AlertReading>> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The health findings of <see cref="HealthEvaluator"/> as alert readings: a failed run is <see cref="AlertKinds.FailedRun"/>; overdue, lagging and a failed data check are <see cref="AlertKinds.LateData"/>; slow and running too long are not alerts (they stay on the health page).
/// </summary>
public sealed class HealthAlertSource(Func<CancellationToken, Task<IReadOnlyList<JobHealth>>> health) : IAlertSource
{
    public async Task<IReadOnlyList<AlertReading>> ReadAsync(CancellationToken cancellationToken)
    {
        var readings = new List<AlertReading>();
        foreach (var job in await health(cancellationToken).ConfigureAwait(false))
            foreach (var f in job.Findings)
            {
                var kind = f.Rule switch { HealthRule.Failed => AlertKinds.FailedRun, HealthRule.Overdue or HealthRule.Lagging or HealthRule.CheckFailed => AlertKinds.LateData, _ => null };
                if (kind is not null) readings.Add(new AlertReading(kind, $"{f.Rule.ToString().ToLowerInvariant()}:{f.JobId}", f.Message, f.Severity));
            }

        return readings;
    }
}

/// <summary>
/// The failed runs of the install's run history (the <c>runs</c> module, every service and package that wrote to it): the last run of each job within <paramref name="window"/> that failed, was interrupted or finished with failures is a reading of kind
/// <see cref="AlertKinds.FailedRun"/>, source <c>failed:&lt;job&gt;</c>; a job whose last run succeeded is not failing, so a later good run is the recovery. A run that is under way says nothing yet, so the last one that ended counts while it runs.
/// A runner's task is a job per deployment (<see cref="TaskJobs.JobId"/>), so two deployments of one channel fail and recover apart, and the message names the task as a person reads it
/// (<see cref="StoredRun.Label"/>). A runner's run recorded with no deployment was kept under a job id the Runner no longer writes, so it is not read: its task's runs since are.
/// </summary>
public sealed class RunHistoryAlertSource(RunStore runs, TimeProvider? time = null, TimeSpan? window = null) : IAlertSource
{
    public Task<IReadOnlyList<AlertReading>> ReadAsync(CancellationToken cancellationToken)
    {
        var now = (time ?? TimeProvider.System).GetUtcNow();
        var evaluator = new HealthEvaluator(time);
        var since = now - (window ?? TimeSpan.FromDays(7));
        var last = runs.Read(new RunQuery(StartedSince: since, Limit: 1000)).Where(r => r.Run.Outcome != RunOutcome.Running && !(r.Package is not null && r.Deployment is null))
            .GroupBy(r => r.Run.JobId, StringComparer.Ordinal).Select(g => g.OrderByDescending(r => r.Run.Started).First());
        var readings = new List<AlertReading>();
        foreach (var run in last)
            foreach (var f in evaluator.Evaluate(new JobExpectation(run.Label), run.Run).Findings.Where(f => f.Rule == HealthRule.Failed))
                readings.Add(new AlertReading(AlertKinds.FailedRun, "failed:" + run.Run.JobId, f.Message, f.Severity));
        return Task.FromResult<IReadOnlyList<AlertReading>>(readings);
    }
}

/// <summary>
/// A server's links to the console that are stale (kind <see cref="AlertKinds.StaleLink"/>): the <c>policy</c> and <c>renewal</c> links of its <see cref="LinkBook"/> that Monitoring would warn or
/// err about (<see cref="LinkHealth.Evaluate"/>), source <c>link:&lt;link&gt;</c>. A link that works again with a new deadline is not read, so it is the recovery.
/// </summary>
public sealed class LinkAlertSource(LinkBook links, TimeProvider? time = null) : IAlertSource
{
    public Task<IReadOnlyList<AlertReading>> ReadAsync(CancellationToken cancellationToken)
    {
        var now = (time ?? TimeProvider.System).GetUtcNow();
        var readings = links.All().Where(l => l.Link is LinkNames.Policy or LinkNames.Renewal).Select(l => l.Evaluate(now)).OfType<LinkFinding>()
            .Select(f => new AlertReading(AlertKinds.StaleLink, "link:" + f.Link, f.Message, f.Severity)).ToList();
        return Task.FromResult<IReadOnlyList<AlertReading>>(readings);
    }
}

/// <summary>
/// The approvals that wait too long (plan 22a GP16, kind <see cref="AlertKinds.ApprovalsWaiting"/>): a step of an agent that asked for a person's approval and has had no answer for <paramref name="waitingLongerThan"/> (an hour by default) is a reading,
/// source <c>approval:&lt;id&gt;</c>. The message names the person, the agent and the tool, never the arguments. An answered or expired approval is no longer waiting, so it is the recovery.
/// </summary>
public sealed class ApprovalAlertSource(AgentStore agents, TimeProvider? time = null, TimeSpan? waitingLongerThan = null) : IAlertSource
{
    public Task<IReadOnlyList<AlertReading>> ReadAsync(CancellationToken cancellationToken)
    {
        var now = (time ?? TimeProvider.System).GetUtcNow();
        var limit = waitingLongerThan ?? TimeSpan.FromHours(1);
        var readings = agents.Approvals(pendingOnly: true, limit: 200).Where(a => now - a.RequestedAt >= limit)
            .Select(a => new AlertReading(AlertKinds.ApprovalsWaiting, "approval:" + a.Id.ToString("N"), $"The step '{a.Tool}' of the agent {a.Agent} has waited {HealthEvaluator.Span(now - a.RequestedAt)} for the approval of {a.Person}.", Severity.Warning))
            .ToList();
        return Task.FromResult<IReadOnlyList<AlertReading>>(readings);
    }
}

/// <summary>
/// Lets a host (a quality check, a source with its own rhythm) decide how long one reading stays quiet after it was told (plan 22a GP16): the answer replaces the rule's cool-down for that reading; null keeps the rule's. Optional: the service works without it.
/// </summary>
public interface IAlertCooldown
{
    TimeSpan? CooldownFor(AlertReading reading, AlertRule rule);
}

/// <summary>What one pass of the alert service did: messages written, recoveries told, sources kept quiet by the cool-down, alerts shown in the feed only, and what could not be done.</summary>
public sealed record AlertRunResult(int Sent, int Recovered, int Quiet, int FeedOnly, IReadOnlyList<string> Problems);

/// <summary>
/// Turns what the alert sources say into messages (plan 22a GP16): a <b>failed run sends once, not every minute</b> (a source still failing stays quiet until the rule's cool-down has passed, then it is told again), a <b>recovered source sends one "recovered"</b>
/// and is marked ok, and an alert whose rule has <b>no channel</b> is <b>shown in the notification feed only</b>. The state is per source and recipient (<c>alert_state</c>), so a cool-down is each recipient's own. A kind that is off is neither told nor tracked.
/// The message goes through the delivery service (the outbox, the retries, the release-channel binding) with source <c>alert:&lt;kind&gt;</c>. A source that cannot be read ends the pass without telling anything as recovered.
/// The rules are read from <paramref name="rules"/> at the start of each pass, so a saved or hand-edited <c>alerts.yml</c> applies from the next pass.
/// </summary>
public sealed class AlertService(IAlertRules rules, AlertStore store, DeliveryService delivery, IReadOnlyList<IAlertSource> sources, INotificationFeed? feed = null, TimeProvider? time = null, ILogger<AlertService>? log = null, IAlertCooldown? cooldown = null, string? scope = null)
{
    /// <summary>What the message source of an alert of a server begins with (<c>server-alert:failed-run</c>), and what its state's source begins with (<c>server:</c>).</summary>
    public const string ServerMessageSource = "server-alert:";

    /// <summary>What the state source of every server's alert begins with.</summary>
    public const string ServerScope = "server:";

    /// <summary>The notification kinds an alert and a recovery are raised under.</summary>
    public const string FeedKind = "Alert";

    public const string RecoveredFeedKind = "AlertRecovered";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    public async Task<AlertRunResult> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        var byKind = rules.Rules().ToDictionary(r => r.Kind, StringComparer.Ordinal);
        var readings = new List<AlertReading>();
        var problems = new List<string>();
        foreach (var source in sources)
        {
            try
            {
                readings.AddRange(await source.ReadAsync(cancellationToken).ConfigureAwait(false));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                // recovery: the pass reports the source's problem
                problems.Add($"{source.GetType().Name}: {ex.Message}");
                log?.LogWarning(ex, "An alert source failed: {Source}: {Message}", source.GetType().Name, ex.Message);
                return new AlertRunResult(0, 0, 0, 0, problems);
            }
        }

        int sent = 0, recovered = 0, quiet = 0, feedOnly = 0;
        var now = _time.GetUtcNow();
        var states = store.States().ToDictionary(s => (s.Source, s.Recipient));
        var failingNow = new HashSet<string>(StringComparer.Ordinal);

        foreach (var reading in readings.Select(r => scope is null ? r : r with { Source = scope + r.Source }).GroupBy(r => r.Source, StringComparer.Ordinal).Select(g => g.First()))
        {
            if (!byKind.TryGetValue(reading.Kind, out var rule) || !rule.Enabled) continue;
            failingNow.Add(reading.Source);
            var anyTold = false;
            var quietFor = TimeSpan.FromMinutes(rule.CooldownMinutes);
            if (cooldown?.CooldownFor(reading, rule) is { } own && own > TimeSpan.Zero) quietFor = own;
            foreach (var recipient in Recipients(rule))
            {
                states.TryGetValue((reading.Source, recipient), out var state);
                if (state is { Status: AlertStateRow.Failing } && now - state.LastSentAt < quietFor)
                {
                    // a severity that changed during the cool-down is kept, so what is read back while a server is silent is as severe
                    if (state.Severity != reading.Severity.ToString()) store.SetSeverity(reading.Source, recipient, reading.Severity.ToString());
                    quiet++;
                    continue;
                }
                if (rule.Channel is not null)
                {
                    if (!await TrySend(rule, reading.Kind, recipient, $"Alert: {AlertKinds.Title(reading.Kind)}", reading.Message, problems, cancellationToken).ConfigureAwait(false)) continue;
                    sent++;
                }
                else feedOnly++;
                anyTold = true;
                store.Record(reading.Source, recipient, reading.Kind, AlertStateRow.Failing, reading.Message, reading.Severity.ToString());
            }

            if (anyTold) feed?.Raise(FeedKind, reading.Message, mappingName: reading.Source);
        }

        // what was failing and is not now: one "recovered" to each recipient that was told, then the row says ok
        foreach (var state in states.Values.Where(s => s.Status == AlertStateRow.Failing && Owns(s.Source) && !failingNow.Contains(s.Source)))
        {
            var rule = byKind.GetValueOrDefault(state.Kind);
            if (rule is { Enabled: true })
            {
                var text = $"Recovered: {state.LastMessage ?? state.Source}";
                if (rule.Channel is not null)
                {
                    if (!await TrySend(rule, state.Kind, state.Recipient, $"Recovered: {AlertKinds.Title(state.Kind)}", text, problems, cancellationToken).ConfigureAwait(false)) continue;
                    recovered++;
                }
                else
                {
                    feed?.Raise(RecoveredFeedKind, text, mappingName: state.Source);
                    recovered++;
                }
            }

            store.Record(state.Source, state.Recipient, state.Kind, AlertStateRow.Ok, state.LastMessage, state.Severity);
        }

        return new AlertRunResult(sent, recovered, quiet, feedOnly, problems);
    }

    // a service tells a recovery only for what it reads: a state written under another scope belongs to that program, which may share the state database
    private bool Owns(string source) => scope is null ? !source.StartsWith(ServerScope, StringComparison.Ordinal) : source.StartsWith(scope, StringComparison.Ordinal);

    /// <summary>The addresses a rule tells, or the channel's own address when it lists none (a webhook) or there is no channel (the feed).</summary>
    private static IReadOnlyList<string> Recipients(AlertRule rule) => rule.Channel is null || rule.Recipients.Count == 0 ? [AlertStateRow.ChannelRecipient] : rule.Recipients;

    private async Task<bool> TrySend(AlertRule rule, string kind, string recipient, string subject, string text, List<string> problems, CancellationToken ct)
    {
        try
        {
            await delivery.SendAsync(new DeliveryRequest(rule.Channel!, subject, recipient == AlertStateRow.ChannelRecipient ? null : [recipient], Text: text, Source: (scope is null ? "alert:" : ServerMessageSource) + kind, ReleaseChannel: rule.ReleaseChannel), ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is UnknownChannelException or ChannelNotBoundException)
        {
            problems.Add($"{AlertKinds.Title(kind)}: {ex.Message}");
            return false;
        }
    }
}
