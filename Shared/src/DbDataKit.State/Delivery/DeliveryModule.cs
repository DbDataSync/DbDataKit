namespace DbDataKit.State;

/// <summary>
/// The <c>delivery</c> module (plan 22a GP07, plan 22 section 5): the outbox of the delivery service of <c>DbDataKit.Delivery</c>. A message is written once, taken by one sender at a time under a lease, tried, and ends <c>sent</c> or <c>dead</c>;
/// every try is a row of <c>attempt</c>, so "what happened to this message" has an answer after the fact.
/// <para>
/// <b>What a row never holds:</b> a secret. A channel's address and password are references in the <c>delivery:</c> settings, resolved at the moment of the send; the message holds the words and the attachments (payloads of the
/// <c>payloads</c> module, owned by the message row) and a try's detail is scrubbed of every secret the channel resolved before it is written.
/// </para>
/// <para>
/// <b>Retention.</b> A settled message (<c>sent</c> or <c>dead</c>) and its attempts go after the state default of 30 days (<see cref="HistoryDays"/>), and the payloads that belonged to it with them (the retention job's orphan rule);
/// a message that is still <c>pending</c> or <c>sending</c> is current work and is never removed by age.
/// </para>
/// <para>Scope: one copy per install. Migrations are appended, never edited. Migration 2 (plan 22a GP17) adds <c>subscription</c> and <c>subscription_run</c>; migration 3 (the GP18 fold of the channels into connections) adds <c>message.release_channel</c>; migration 4 (GP16) adds <c>alert_rule</c> and <c>alert_state</c>; migration 5 (plan 32 DBR18) adds <c>subscription.inline_preview</c>; migration 6 (plan 32 DBR18) adds <c>subscription.channel_kind</c>; migration 7 drops <c>alert_rule</c> (the rules are the console's <c>alerts.yml</c>); migration 8 adds <c>alert_state.severity</c>.</para>
/// </summary>
public static class DeliveryModule
{
    public const string Name = "delivery";

    /// <summary>How long a settled message and its attempts are kept (the state default; an administrator can change it with the retention settings).</summary>
    public const double HistoryDays = 30;

    /// <summary>How long the runs of a subscription are kept (the subscription itself is current state and goes only when a person removes it).</summary>
    public const double SubscriptionHistoryDays = 90;

    /// <summary>The statuses a subscription has, as stored.</summary>
    public static IReadOnlyList<string> SubscriptionStatuses { get; } = [SubscriptionStatus.Active, SubscriptionStatus.Paused, SubscriptionStatus.Stopped];

    /// <summary>The statuses a message has, as stored: <c>pending</c> (waiting for a sender, now or at <c>next_attempt_at</c>), <c>sending</c> (a sender holds the lease), <c>sent</c>, <c>dead</c> (parked: a permanent failure or the attempts ran out; a person can send it again).</summary>
    public static IReadOnlyList<string> MessageStatuses { get; } = ["pending", "sending", "sent", "dead"];

    private static readonly string[] Migrations =
    [
        """
        -- The outbox. channel is the name of a channel of the install's delivery: settings; recipients a JSON list of addresses (a webhook channel ignores them); body_text and body_html are the two bodies (either may be null, never both);
        -- link is the address the message points at; attachments a JSON list of {payload, name, media_type, size}, the payloads owned by this row (owner_module delivery). source says what made the message (test, subscription:<id>, alert:<kind>)
        -- and owner_person who it is for or who asked. status is pending, sending, sent or dead; attempts counts the tries made; next_attempt_at is when a sender may take it; lease_owner and lease_expires_at say who holds it and until when
        -- (a sender that stops renewing loses it). last_outcome and last_detail are the latest try's outcome (sent, temporary, permanent) and the words the channel gave, scrubbed of secrets. settled_at is set when it is sent or dead.
        CREATE TABLE {table:message} (
            id               {{uuid}} PRIMARY KEY,
            channel          {{key}} NOT NULL,
            recipients       {{json}} NULL,
            subject          {{text}} NOT NULL,
            body_text        {{text}} NULL,
            body_html        {{text}} NULL,
            link             {{text}} NULL,
            attachments      {{json}} NULL,
            source           {{key}} NULL,
            owner_person     {{key}} NULL,
            status           {{key}} NOT NULL,
            attempts         {{int}} NOT NULL,
            next_attempt_at  {{time}} NOT NULL,
            lease_owner      {{key}} NULL,
            lease_expires_at {{time}} NULL,
            last_outcome     {{key}} NULL,
            last_detail      {{text}} NULL,
            created_at       {{time}} NOT NULL,
            updated_at       {{time}} NOT NULL,
            settled_at       {{time}} NULL,
            row_version      {{int}} NOT NULL
        );
        CREATE INDEX {index:message_by_status} ON {table:message}(status, next_attempt_at);
        CREATE INDEX {index:message_by_channel} ON {table:message}(channel, created_at);
        CREATE INDEX {index:message_by_source} ON {table:message}(source, created_at);
        CREATE INDEX {index:message_by_settled} ON {table:message}(settled_at);

        -- One row per try: number counts from 1; sender is who made it (the sender's id); outcome is sent, temporary (will be tried again), permanent (parked) or error (the channel threw: treated as temporary);
        -- detail is the channel's words, scrubbed of secrets, never an address's credentials.
        CREATE TABLE {table:attempt} (
            id          {{uuid}} PRIMARY KEY,
            message_id  {{uuid}} NOT NULL,
            number      {{int}} NOT NULL,
            sender      {{key}} NOT NULL,
            outcome     {{key}} NOT NULL,
            detail      {{text}} NULL,
            started_at  {{time}} NOT NULL,
            finished_at {{time}} NOT NULL
        );
        CREATE INDEX {index:attempt_by_message} ON {table:attempt}(message_id, number);
        """,
        """
        -- A subscription (plan 22a GP17): a person's standing request for a dashboard or report, on a schedule, delivered to a channel. person is the subscriber (the subject id the rendering runs as: their data permissions, never the runner's);
        -- owner is who set it up (the person themselves, or an administrator for them): both are told when it stops. kind is dashboard or report, view_name the document's name, parameters the document's parameters by name (JSON), layout the layout
        -- it asks for (null: the export rule of the layout selection), export_format pdf, csv or xlsx, widget the widget a csv names. channel is a channel of the delivery: section; recipient an address that overrides the subscriber's own (null: theirs).
        -- cron and time_zone are the schedule (five fields, read in the zone, daylight saving follows it); next_run_at is when it is next due (null while not active). status is active, paused (by a person) or stopped (by the service: the person lost access,
        -- with the reason in status_detail); status_detail also holds the problem a still-active subscription has (its channel is gone). last_* describe the latest run.
        CREATE TABLE {table:subscription} (
            id              {{uuid}} PRIMARY KEY,
            name            {{key}} NOT NULL,
            person          {{key}} NOT NULL,
            person_name     {{key}} NULL,
            owner           {{key}} NOT NULL,
            kind            {{key}} NOT NULL,
            view_name       {{key}} NOT NULL,
            parameters      {{json}} NULL,
            layout          {{key}} NULL,
            export_format   {{key}} NOT NULL,
            widget          {{key}} NULL,
            channel         {{key}} NOT NULL,
            recipient       {{text}} NULL,
            cron            {{key}} NOT NULL,
            time_zone       {{key}} NOT NULL,
            status          {{key}} NOT NULL,
            status_detail   {{text}} NULL,
            next_run_at     {{time}} NULL,
            last_run_at     {{time}} NULL,
            last_outcome    {{key}} NULL,
            last_detail     {{text}} NULL,
            created_at      {{time}} NOT NULL,
            updated_at      {{time}} NOT NULL,
            row_version     {{int}} NOT NULL
        );
        CREATE INDEX {index:subscription_by_person} ON {table:subscription}(person, name);
        CREATE INDEX {index:subscription_by_due} ON {table:subscription}(status, next_run_at);
        CREATE INDEX {index:subscription_by_channel} ON {table:subscription}(channel);

        -- One row per run of a subscription: outcome is sent (a message is in the outbox: message_id), skipped (nothing to send), access-lost (the person lost access: the subscription is stopped) or failed (it could not render, or
        -- the channel is gone); detail is the sentence a person reads. History: kept 90 days.
        CREATE TABLE {table:subscription_run} (
            id              {{uuid}} PRIMARY KEY,
            subscription_id {{uuid}} NOT NULL,
            started_at      {{time}} NOT NULL,
            finished_at     {{time}} NOT NULL,
            outcome         {{key}} NOT NULL,
            detail          {{text}} NULL,
            message_id      {{uuid}} NULL,
            run_id          {{key}} NULL
        );
        CREATE INDEX {index:subscription_run_by_subscription} ON {table:subscription_run}(subscription_id, started_at);
        CREATE INDEX {index:subscription_run_by_time} ON {table:subscription_run}(started_at);
        """,
        """
        -- The release channel a message was written in (plan 21: prod, test, dev ...): the delivery channel name of a message is bound to a connection per release channel (the delivery: section), so the same name reaches a sandbox from a test channel
        -- and production only from prod. NULL (a message from before this column) is prod.
        ALTER TABLE {table:message} {{addcolumn}} release_channel {{key}} NULL;
        """,
        """
        -- Alerts (plan 22a GP16). alert_rule: one row per kind of alert (failed-run, late-data, approvals-waiting, expiring-preview): enabled is 1 or 0; channel is the delivery channel the alert goes to (NULL: the notification feed only);
        -- recipients a JSON list of addresses (a webhook channel ignores them); cooldown_minutes how long a source stays quiet after an alert; release_channel the release channel the message is written in (NULL: prod).
        -- alert_state: what was last sent for one source (a job, a dataset, a preview ...) to one recipient (the channel's own address is '*'): status failing (an alert went out and the source has not recovered) or ok (the recovery went out);
        -- last_sent_at is what the cool-down counts from; last_message the sentence sent.
        CREATE TABLE {table:alert_rule} (
            kind             {{key}} PRIMARY KEY,
            enabled          {{int}} NOT NULL,
            channel          {{key}} NULL,
            recipients       {{json}} NULL,
            cooldown_minutes {{int}} NOT NULL,
            release_channel  {{key}} NULL,
            updated_at       {{time}} NOT NULL,
            row_version      {{int}} NOT NULL
        );
        CREATE TABLE {table:alert_state} (
            source        {{key}} NOT NULL,
            recipient     {{key}} NOT NULL,
            kind          {{key}} NOT NULL,
            status        {{key}} NOT NULL,
            last_sent_at  {{time}} NOT NULL,
            last_message  {{text}} NULL,
            row_version   {{int}} NOT NULL,
            PRIMARY KEY (source, recipient)
        );
        CREATE INDEX {index:alert_state_by_kind} ON {table:alert_state}(kind, status);
        """,
        """
        -- Whether a subscription's email carries a picture of the first page inline beside the PDF (plan 32 DBR18): 1 or 0, NULL (a row from before this column) is 0. Teams, Slack and the webhook get the link to the live view only.
        ALTER TABLE {table:subscription} {{addcolumn}} inline_preview {{int}} NULL;
        """,
        """
        -- The kind of the channel the subscription names (email, teams, slack, webhook), written by the console when the subscription is saved and kept current by its sender (plan 32 DBR18): the process that draws the document (the Gateway) has no channels of its own,
        -- knows the channel by this kind, and writes the message to the shared outbox for the console's sender to send. NULL: not known (a row from before this column, or a channel the console did not have).
        ALTER TABLE {table:subscription} {{addcolumn}} channel_kind {{text}} NULL;
        """,
        """
        -- The alert rules are the console's alerts.yml in its configuration repository, a setting a person chooses: the table that held them goes. alert_state, what was last sent, stays.
        DROP TABLE {table:alert_rule};
        """,
        """
        -- How severe the alert that was sent is (the name of a Severity: Info, Warning, Error), so an alert that is kept while its server cannot be asked is as severe after a restart. NULL (a row from before this column) is Warning.
        ALTER TABLE {table:alert_state} {{addcolumn}} severity {{key}} NULL;
        """,
    ];

    /// <summary>The module kept once per install.</summary>
    public static StateModule Module { get; } = new(Name, StateScopeKind.Install, Migrations,
        dependsOn: [PayloadStore.Module],
        retention:
        [
            new RetentionRule("message", "settled_at", HistoryDays, Where: "status IN ('sent', 'dead')", Children: [new RetentionChild("attempt", "message_id")]),
            new RetentionRule("subscription_run", "started_at", SubscriptionHistoryDays),
        ],
        payloadOwners: [new PayloadOwner("message", "id", KeyIsUuid: true)]);
}
