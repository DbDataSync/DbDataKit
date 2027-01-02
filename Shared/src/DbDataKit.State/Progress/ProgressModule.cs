namespace DbDataKit.State;

/// <summary>
/// The <c>runner_progress</c> module (plan 29 section 4, plan 29a Q20): what a task needs to rerun without losing or repeating work. Kept per group (the runner group's instances share it). Every row is keyed
/// by the <b>package, the deployment and the task</b>, so a preview's progress never mixes with production's. A <b>checkpoint</b> is where a task got to in an outside source; it moves only with the work it
/// stands for (see <see cref="ProgressStore.Advance"/>), is guarded by a <c>row_version</c>, keeps a history, and is typed, never JSON except as a declared last resort. Large bodies (a refused record, a
/// received webhook) are payloads (<see cref="PayloadStore"/>), referred to by id.
/// <para>
/// A value's type is one of text, int, decimal, time, date, bool, bytes (a payload id) or json, and lives in the column of its type; a date is its ISO text. Nothing is serialised and parsed back, and no
/// DDL is ever run for an integration: the tables never change shape per task.
/// </para>
/// </summary>
public static class ProgressModule
{
    public const string Name = "runner_progress";

    public static StateModule Module { get; } = new(
        Name,
        StateScopeKind.Group,
        [
            """
            -- A checkpoint's head: one row per package, channel, task, name and item key (a customer, a folder: '' when the checkpoint is not kept per key), with the row_version that
            -- keeps two overlapping runs from both moving it, and the run that last did.
            CREATE TABLE {table:checkpoint_head} (
                package       {{key}} NOT NULL,
                channel       {{key}} NOT NULL,
                task          {{key}} NOT NULL,
                name          {{key}} NOT NULL,
                item_key      {{key}} NOT NULL,
                row_version   {{int}} NOT NULL,
                updated_at    {{time}} NOT NULL,
                updated_by    {{key}} NULL,
                PRIMARY KEY (package, channel, task, name, item_key)
            );

            -- The parts of a checkpoint (a time and an id to break ties): each its own typed value.
            CREATE TABLE {table:checkpoint_part} (
                package       {{key}} NOT NULL,
                channel       {{key}} NOT NULL,
                task          {{key}} NOT NULL,
                name          {{key}} NOT NULL,
                item_key      {{key}} NOT NULL,
                part          {{key}} NOT NULL,
                value_type    {{key}} NOT NULL,
                value_text    {{text}} NULL,
                value_int     {{int}} NULL,
                value_decimal {{decimal}} NULL,
                value_at    {{time}} NULL,
                value_bool    {{bool}} NULL,
                value_payload {{uuid}} NULL,
                value_json    {{json}} NULL,
                PRIMARY KEY (package, channel, task, name, item_key, part)
            );

            -- Every change to a part of a checkpoint: its value before and after in a canonical text form, the head's version it made, who and when. An operator reads it to see how far a task got and
            -- rewinds from it ("reload everything since Monday"); the values before a migration of the declaration are kept here too, so a rollback restores them.
            CREATE TABLE {table:checkpoint_history} (
                {{identity:id}},
                package       {{key}} NOT NULL,
                channel       {{key}} NOT NULL,
                task          {{key}} NOT NULL,
                name          {{key}} NOT NULL,
                item_key      {{key}} NOT NULL,
                part          {{key}} NOT NULL,
                value_type    {{key}} NOT NULL,
                old_value     {{text}} NULL,
                new_value     {{text}} NULL,
                head_version  {{int}} NOT NULL,
                run_id        {{key}} NULL,
                actor         {{key}} NULL,
                changed_at    {{time}} NOT NULL
            );
            CREATE INDEX {index:checkpoint_history_by_name} ON {table:checkpoint_history}(package, channel, task, name, item_key, id);

            -- Small named values a task keeps between runs, typed like the parts of a checkpoint.
            CREATE TABLE {table:state_value} (
                package       {{key}} NOT NULL,
                channel       {{key}} NOT NULL,
                task          {{key}} NOT NULL,
                name          {{key}} NOT NULL,
                item_key      {{key}} NOT NULL,
                row_version   {{int}} NOT NULL,
                value_type    {{key}} NOT NULL,
                value_text    {{text}} NULL,
                value_int     {{int}} NULL,
                value_decimal {{decimal}} NULL,
                value_at    {{time}} NULL,
                value_bool    {{bool}} NULL,
                value_payload {{uuid}} NULL,
                value_json    {{json}} NULL,
                updated_at    {{time}} NOT NULL,
                PRIMARY KEY (package, channel, task, name, item_key)
            );

            -- Each file a task has seen on a connection: where, how big, when modified, the hash of its content (a renamed or re-sent file is recognised by that), when first seen, which run
            -- processed it and how it went. outcome is empty until processed.
            CREATE TABLE {table:file_ledger} (
                {{identity:id}},
                package       {{key}} NOT NULL,
                channel       {{key}} NOT NULL,
                task          {{key}} NOT NULL,
                connection    {{key}} NOT NULL,
                path          {{text}} NOT NULL,
                size          {{int}} NOT NULL,
                modified_at   {{time}} NOT NULL,
                content_hash  {{key}} NOT NULL,
                first_seen_at {{time}} NOT NULL,
                run_id        {{key}} NULL,
                outcome       {{key}} NULL
            );
            CREATE UNIQUE INDEX {index:file_ledger_by_hash} ON {table:file_ledger}(package, channel, task, connection, content_hash);

            -- A key for each outbound write and its result, with an expiry, so a retried push does not create a second ticket.
            CREATE TABLE {table:idempotency_key} (
                package       {{key}} NOT NULL,
                channel       {{key}} NOT NULL,
                task          {{key}} NOT NULL,
                idem_key      {{key}} NOT NULL,
                result        {{text}} NULL,
                created_at    {{time}} NOT NULL,
                expires_at    {{time}} NOT NULL,
                PRIMARY KEY (package, channel, task, idem_key)
            );
            CREATE INDEX {index:idempotency_key_by_expiry} ON {table:idempotency_key}(expires_at);

            -- A record an outside system refused: where from, the error, how many times it was tried, open, replayed or discarded, and its body as a payload.
            CREATE TABLE {table:dead_letter} (
                id             {{uuid}} PRIMARY KEY,
                package        {{key}} NOT NULL,
                channel        {{key}} NOT NULL,
                task           {{key}} NOT NULL,
                source         {{key}} NOT NULL,
                error          {{text}} NOT NULL,
                attempts       {{int}} NOT NULL,
                status         {{key}} NOT NULL,
                body_payload   {{uuid}} NULL,
                first_failed_at {{time}} NOT NULL,
                last_failed_at  {{time}} NOT NULL,
                resolved_at    {{time}} NULL
            );
            CREATE INDEX {index:dead_letter_by_status} ON {table:dead_letter}(package, channel, task, status);

            -- Webhooks received for a task: where from, whether the signature checked out, when, which run took it, and the body as a payload.
            CREATE TABLE {table:inbox_item} (
                id            {{uuid}} PRIMARY KEY,
                package       {{key}} NOT NULL,
                channel       {{key}} NOT NULL,
                task          {{key}} NOT NULL,
                source        {{key}} NOT NULL,
                signature_ok  {{bool}} NOT NULL,
                received_at   {{time}} NOT NULL,
                taken_by      {{key}} NULL,
                taken_at      {{time}} NULL,
                body_payload  {{uuid}} NULL
            );
            CREATE INDEX {index:inbox_item_by_task} ON {table:inbox_item}(package, channel, task, taken_by, received_at);
            """,
            """
            -- Steps (plan 28b section 4): one row per task, attempt chain (the work item and its retries), step name and step key. state is started, completed, failed or in_doubt (a started step
            -- whose run died or was left by an earlier attempt). A completed step holds its result as JSON (result_json) or as a payload (result_payload, owned by this row so retention removes it with
            -- the row); counts is the JSON of the counts made inside the step. attempt is the attempt that last began the step.
            CREATE TABLE {table:step_result} (
                id             {{uuid}} PRIMARY KEY,
                package        {{key}} NOT NULL,
                channel        {{key}} NOT NULL,
                task           {{key}} NOT NULL,
                chain          {{key}} NOT NULL,
                step_name      {{key}} NOT NULL,
                step_key       {{key}} NOT NULL,
                state          {{key}} NOT NULL,
                attempt        {{int}} NOT NULL,
                result_json    {{text}} NULL,
                result_payload {{uuid}} NULL,
                counts         {{text}} NULL,
                started_at     {{time}} NOT NULL,
                completed_at   {{time}} NULL,
                error          {{text}} NULL,
                row_version    {{int}} NOT NULL
            );
            CREATE UNIQUE INDEX {index:step_result_by_step} ON {table:step_result}(package, channel, task, chain, step_name, step_key);

            -- Units (plan 28b section 6): one row per task, attempt chain, unit name and unit key. state is started, completed, failed or skipped (not run because the run stopped).
            CREATE TABLE {table:unit_result} (
                package        {{key}} NOT NULL,
                channel        {{key}} NOT NULL,
                task           {{key}} NOT NULL,
                chain          {{key}} NOT NULL,
                unit_name      {{key}} NOT NULL,
                unit_key       {{key}} NOT NULL,
                state          {{key}} NOT NULL,
                attempt        {{int}} NOT NULL,
                counts         {{text}} NULL,
                started_at     {{time}} NOT NULL,
                completed_at   {{time}} NULL,
                error          {{text}} NULL,
                row_version    {{int}} NOT NULL,
                PRIMARY KEY (package, channel, task, chain, unit_name, unit_key)
            );
            """,
            """
            -- Plan 28a R18: the state values a migration of a task's declaration removed or rewrote, with the actor that names the migration, so a rollback can put them back (state values have no other
            -- history). Only a migration writes here.
            CREATE TABLE {table:state_history} (
                {{identity:id}},
                package       {{key}} NOT NULL,
                channel       {{key}} NOT NULL,
                task          {{key}} NOT NULL,
                name          {{key}} NOT NULL,
                item_key      {{key}} NOT NULL,
                value_type    {{key}} NOT NULL,
                old_value     {{text}} NULL,
                old_type      {{key}} NULL,
                new_value     {{text}} NULL,
                actor         {{key}} NOT NULL,
                changed_at    {{time}} NOT NULL
            );
            CREATE INDEX {index:state_history_by_actor} ON {table:state_history}(package, channel, actor, id);
            """,
            """
            -- A task's progress is kept by deployment (a named deployment, or a channel's implicit deployment keyed by the channel's stable id), so a rename of the channel keeps it
            -- and two deployments in one channel keep their own. The tables keyed by the channel's name are dropped, not converted (the module's notice says what is lost); the next
            -- migration makes them again, keyed by deployment.
            DROP TABLE {table:checkpoint_head};
            DROP TABLE {table:checkpoint_part};
            DROP TABLE {table:checkpoint_history};
            DROP TABLE {table:state_value};
            DROP TABLE {table:file_ledger};
            DROP TABLE {table:idempotency_key};
            DROP TABLE {table:dead_letter};
            DROP TABLE {table:inbox_item};
            DROP TABLE {table:step_result};
            DROP TABLE {table:unit_result};
            DROP TABLE {table:state_history};
            """,
            """
            -- The same tables as before, with deployment in place of channel: the key a Runner keeps a task's records under (a named deployment's name, or channel:<channel id> for
            -- a channel's implicit deployment), or the place a stand-alone service keeps its own progress under.
            CREATE TABLE {table:checkpoint_head} (
                package       {{key}} NOT NULL,
                deployment    {{key}} NOT NULL,
                task          {{key}} NOT NULL,
                name          {{key}} NOT NULL,
                item_key      {{key}} NOT NULL,
                row_version   {{int}} NOT NULL,
                updated_at    {{time}} NOT NULL,
                updated_by    {{key}} NULL,
                PRIMARY KEY (package, deployment, task, name, item_key)
            );

            CREATE TABLE {table:checkpoint_part} (
                package       {{key}} NOT NULL,
                deployment    {{key}} NOT NULL,
                task          {{key}} NOT NULL,
                name          {{key}} NOT NULL,
                item_key      {{key}} NOT NULL,
                part          {{key}} NOT NULL,
                value_type    {{key}} NOT NULL,
                value_text    {{text}} NULL,
                value_int     {{int}} NULL,
                value_decimal {{decimal}} NULL,
                value_at    {{time}} NULL,
                value_bool    {{bool}} NULL,
                value_payload {{uuid}} NULL,
                value_json    {{json}} NULL,
                PRIMARY KEY (package, deployment, task, name, item_key, part)
            );

            CREATE TABLE {table:checkpoint_history} (
                {{identity:id}},
                package       {{key}} NOT NULL,
                deployment    {{key}} NOT NULL,
                task          {{key}} NOT NULL,
                name          {{key}} NOT NULL,
                item_key      {{key}} NOT NULL,
                part          {{key}} NOT NULL,
                value_type    {{key}} NOT NULL,
                old_value     {{text}} NULL,
                new_value     {{text}} NULL,
                head_version  {{int}} NOT NULL,
                run_id        {{key}} NULL,
                actor         {{key}} NULL,
                changed_at    {{time}} NOT NULL
            );
            CREATE INDEX {index:checkpoint_history_by_name} ON {table:checkpoint_history}(package, deployment, task, name, item_key, id);

            CREATE TABLE {table:state_value} (
                package       {{key}} NOT NULL,
                deployment    {{key}} NOT NULL,
                task          {{key}} NOT NULL,
                name          {{key}} NOT NULL,
                item_key      {{key}} NOT NULL,
                row_version   {{int}} NOT NULL,
                value_type    {{key}} NOT NULL,
                value_text    {{text}} NULL,
                value_int     {{int}} NULL,
                value_decimal {{decimal}} NULL,
                value_at    {{time}} NULL,
                value_bool    {{bool}} NULL,
                value_payload {{uuid}} NULL,
                value_json    {{json}} NULL,
                updated_at    {{time}} NOT NULL,
                PRIMARY KEY (package, deployment, task, name, item_key)
            );

            CREATE TABLE {table:file_ledger} (
                {{identity:id}},
                package       {{key}} NOT NULL,
                deployment    {{key}} NOT NULL,
                task          {{key}} NOT NULL,
                connection    {{key}} NOT NULL,
                path          {{text}} NOT NULL,
                size          {{int}} NOT NULL,
                modified_at   {{time}} NOT NULL,
                content_hash  {{key}} NOT NULL,
                first_seen_at {{time}} NOT NULL,
                run_id        {{key}} NULL,
                outcome       {{key}} NULL
            );
            CREATE UNIQUE INDEX {index:file_ledger_by_hash} ON {table:file_ledger}(package, deployment, task, connection, content_hash);

            CREATE TABLE {table:idempotency_key} (
                package       {{key}} NOT NULL,
                deployment    {{key}} NOT NULL,
                task          {{key}} NOT NULL,
                idem_key      {{key}} NOT NULL,
                result        {{text}} NULL,
                created_at    {{time}} NOT NULL,
                expires_at    {{time}} NOT NULL,
                PRIMARY KEY (package, deployment, task, idem_key)
            );
            CREATE INDEX {index:idempotency_key_by_expiry} ON {table:idempotency_key}(expires_at);

            CREATE TABLE {table:dead_letter} (
                id             {{uuid}} PRIMARY KEY,
                package        {{key}} NOT NULL,
                deployment    {{key}} NOT NULL,
                task           {{key}} NOT NULL,
                source         {{key}} NOT NULL,
                error          {{text}} NOT NULL,
                attempts       {{int}} NOT NULL,
                status         {{key}} NOT NULL,
                body_payload   {{uuid}} NULL,
                first_failed_at {{time}} NOT NULL,
                last_failed_at  {{time}} NOT NULL,
                resolved_at    {{time}} NULL
            );
            CREATE INDEX {index:dead_letter_by_status} ON {table:dead_letter}(package, deployment, task, status);

            CREATE TABLE {table:inbox_item} (
                id            {{uuid}} PRIMARY KEY,
                package       {{key}} NOT NULL,
                deployment    {{key}} NOT NULL,
                task          {{key}} NOT NULL,
                source        {{key}} NOT NULL,
                signature_ok  {{bool}} NOT NULL,
                received_at   {{time}} NOT NULL,
                taken_by      {{key}} NULL,
                taken_at      {{time}} NULL,
                body_payload  {{uuid}} NULL
            );
            CREATE INDEX {index:inbox_item_by_task} ON {table:inbox_item}(package, deployment, task, taken_by, received_at);
            CREATE TABLE {table:step_result} (
                id             {{uuid}} PRIMARY KEY,
                package        {{key}} NOT NULL,
                deployment    {{key}} NOT NULL,
                task           {{key}} NOT NULL,
                chain          {{key}} NOT NULL,
                step_name      {{key}} NOT NULL,
                step_key       {{key}} NOT NULL,
                state          {{key}} NOT NULL,
                attempt        {{int}} NOT NULL,
                result_json    {{text}} NULL,
                result_payload {{uuid}} NULL,
                counts         {{text}} NULL,
                started_at     {{time}} NOT NULL,
                completed_at   {{time}} NULL,
                error          {{text}} NULL,
                row_version    {{int}} NOT NULL
            );
            CREATE UNIQUE INDEX {index:step_result_by_step} ON {table:step_result}(package, deployment, task, chain, step_name, step_key);

            CREATE TABLE {table:unit_result} (
                package        {{key}} NOT NULL,
                deployment    {{key}} NOT NULL,
                task           {{key}} NOT NULL,
                chain          {{key}} NOT NULL,
                unit_name      {{key}} NOT NULL,
                unit_key       {{key}} NOT NULL,
                state          {{key}} NOT NULL,
                attempt        {{int}} NOT NULL,
                counts         {{text}} NULL,
                started_at     {{time}} NOT NULL,
                completed_at   {{time}} NULL,
                error          {{text}} NULL,
                row_version    {{int}} NOT NULL,
                PRIMARY KEY (package, deployment, task, chain, unit_name, unit_key)
            );
            CREATE TABLE {table:state_history} (
                {{identity:id}},
                package       {{key}} NOT NULL,
                deployment    {{key}} NOT NULL,
                task          {{key}} NOT NULL,
                name          {{key}} NOT NULL,
                item_key      {{key}} NOT NULL,
                value_type    {{key}} NOT NULL,
                old_value     {{text}} NULL,
                old_type      {{key}} NULL,
                new_value     {{text}} NULL,
                actor         {{key}} NOT NULL,
                changed_at    {{time}} NOT NULL
            );
            CREATE INDEX {index:state_history_by_actor} ON {table:state_history}(package, deployment, actor, id);
            """,
        ],
        dependsOn: [PayloadStore.Module],
        retention:
        [
            // history, expired keys, settled dead letters and handled webhooks go after the age; a checkpoint's head and parts, state, the ledger of what was processed and open dead letters are current state
            new RetentionRule("checkpoint_history", "changed_at"),
            new RetentionRule("state_history", "changed_at"),
            new RetentionRule("idempotency_key", "expires_at"),
            new RetentionRule("dead_letter", "last_failed_at", Where: "status <> 'open'"),
            new RetentionRule("inbox_item", "received_at", Where: "taken_by IS NOT NULL"),
            new RetentionRule("step_result", "started_at"),
            new RetentionRule("unit_result", "started_at"),
        ],
        payloadOwners: [new PayloadOwner("dead_letter", "id", KeyIsUuid: true), new PayloadOwner("inbox_item", "id", KeyIsUuid: true), new PayloadOwner("step_result", "id", KeyIsUuid: true)],
        breaks: [new StateModuleBreak(4, OldLayoutNotice)]);

    /// <summary>
    /// What a service says when it finds the module at the layout of an earlier release, keyed by channel name: the migration to version 4 drops every task's progress and converts
    /// none of it.
    /// </summary>
    public const string OldLayoutNotice =
        "Progress was kept by channel name; this release keeps it by deployment, and does not convert it. Every task starts with no checkpoints, state values, processed-file ledger, " +
        "idempotency keys, dead letters, waiting webhooks or step and unit results: a task that resumes from a checkpoint does its first run as if it had never run. " +
        "Check the first run of each such task, and rewind or set its checkpoint from the Runner's task page where it should not start from the beginning.";
}

/// <summary>What kind of value a checkpoint part or a state value is (plan 29 section 4.3). <see cref="Json"/> is the last resort for a value that has no better type.</summary>
public enum ProgressType
{
    Text,
    Int,
    Decimal,
    Time,
    Date,
    Bool,
    Bytes,
    Json,
}

/// <summary>
/// One typed value of a task's progress. The value is held as what it is (a <see cref="DateTimeOffset"/>, a <see cref="decimal"/>), stored in the column of its type, and read back as the same type.
/// <see cref="OfBytes"/> is a payload id: bytes themselves are never a column of this module.
/// </summary>
public sealed record ProgressValue
{
    private ProgressValue(ProgressType type, object value)
    {
        Type = type;
        Value = value;
    }

    public ProgressType Type { get; }

    /// <summary>A <see cref="string"/>, <see cref="long"/>, <see cref="decimal"/>, <see cref="DateTimeOffset"/>, <see cref="DateOnly"/>, <see cref="bool"/>, <see cref="Guid"/> (a payload) or a JSON <see cref="string"/>, by <see cref="Type"/>.</summary>
    public object Value { get; }

    public static ProgressValue OfText(string value) => new(ProgressType.Text, value);

    public static ProgressValue OfInt(long value) => new(ProgressType.Int, value);

    public static ProgressValue OfDecimal(decimal value) => new(ProgressType.Decimal, value);

    public static ProgressValue OfTime(DateTimeOffset value) => new(ProgressType.Time, value.ToUniversalTime());

    public static ProgressValue OfDate(DateOnly value) => new(ProgressType.Date, value);

    public static ProgressValue OfBool(bool value) => new(ProgressType.Bool, value);

    /// <summary>A payload (<see cref="PayloadStore"/>), by id.</summary>
    public static ProgressValue OfBytes(Guid payloadId) => new(ProgressType.Bytes, payloadId);

    /// <summary>A JSON document, for a value that has no better type; it must parse.</summary>
    public static ProgressValue OfJson(string json)
    {
        using var _ = System.Text.Json.JsonDocument.Parse(json);
        return new(ProgressType.Json, json);
    }

    public string AsText => (string)Value;

    public long AsInt => (long)Value;

    public decimal AsDecimal => (decimal)Value;

    public DateTimeOffset AsTime => (DateTimeOffset)Value;

    public DateOnly AsDate => (DateOnly)Value;

    public bool AsBool => (bool)Value;

    public Guid AsPayload => (Guid)Value;

    /// <summary>The value as invariant text, the form the history keeps and <see cref="Parse"/> reads back.</summary>
    public string Canonical() => Value switch
    {
        string text => text,
        long number => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        decimal number => number.ToString(System.Globalization.CultureInfo.InvariantCulture),
        DateTimeOffset time => StateValues.FormatTime(time),
        DateOnly date => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
        bool flag => flag ? "true" : "false",
        Guid id => id.ToString("D"),
        _ => throw new InvalidOperationException("Unknown progress value."),
    };

    public static ProgressValue Parse(ProgressType type, string text) => type switch
    {
        ProgressType.Text => OfText(text),
        ProgressType.Int => OfInt(long.Parse(text, System.Globalization.CultureInfo.InvariantCulture)),
        ProgressType.Decimal => OfDecimal(decimal.Parse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture)),
        ProgressType.Time => OfTime(StateValues.ToTime(text)),
        ProgressType.Date => OfDate(DateOnly.ParseExact(text, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)),
        ProgressType.Bool => OfBool(text == "true"),
        ProgressType.Bytes => OfBytes(Guid.Parse(text, System.Globalization.CultureInfo.InvariantCulture)),
        ProgressType.Json => OfJson(text),
        _ => throw new ArgumentOutOfRangeException(nameof(type)),
    };

    public override string ToString() => $"{Type}:{Canonical()}";
}
