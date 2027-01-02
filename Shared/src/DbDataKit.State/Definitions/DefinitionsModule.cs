namespace DbDataKit.State;

/// <summary>
/// The <c>definitions</c> module: published definitions, which version each deployment serves, and the log of what was published or switched. Kept per group: every
/// instance of a serving or runner group sees the same versions, and two groups in one database each have their own. The event log is the record of who changed what a deployment serves
/// and is how an instance learns something moved, so it has no age limit. A channel is named by a stable id with its name as the label (<see cref="DefinitionDeployments"/>), and a
/// channel's own publishes go to its implicit deployment.
/// Design: docs/publishing.md#the-store-dbdatakitstate-definitions
/// </summary>
public static class DefinitionsModule
{
    public const string Name = "definitions";

    public static StateModule Module { get; } = new(
        Name,
        StateScopeKind.Group,
        [
            """
            -- Every version a definition has had. A definition is a kind ('app', 'model', 'navigation') and a name; its versions count up from 1 and are never changed or removed.
            -- hash is the SHA-256 of content, so one version can be told from another without reading it. depends_on lists what this version was published against, as
            -- 'kind:name@version' strings in a JSON array. content stays opaque text: its format is the kind's business.
            CREATE TABLE {table:definition_version} (
                kind          {{key}} NOT NULL,
                name          {{key}} NOT NULL,
                version       {{int}} NOT NULL,
                hash          {{key}} NOT NULL,
                content       {{text}} NOT NULL,
                depends_on    {{json}} NOT NULL,
                published_by  {{key}} NOT NULL,
                published_at  {{time}} NOT NULL,
                note          {{text}} NULL,
                PRIMARY KEY (kind, name, version)
            );

            -- The version a channel serves, and the one it served before (what a rollback returns to). One row per definition and channel; switching is one update.
            CREATE TABLE {table:definition_serving} (
                kind             {{key}} NOT NULL,
                name             {{key}} NOT NULL,
                channel          {{key}} NOT NULL,
                version          {{int}} NOT NULL,
                previous_version {{int}} NULL,
                switched_at      {{time}} NOT NULL,
                switched_by      {{key}} NOT NULL,
                PRIMARY KEY (kind, name, channel)
            );

            -- Append-only: one row for each publish, switch, rollback and retirement. Instances poll it with WHERE id > $last.
            CREATE TABLE {table:definition_event} (
                {{identity:id}},
                action       {{key}} NOT NULL,
                kind         {{key}} NOT NULL,
                name         {{key}} NOT NULL,
                channel      {{key}} NOT NULL,
                version      {{int}} NOT NULL,
                actor_id     {{key}} NOT NULL,
                happened_at  {{time}} NOT NULL
            );
            """,
            """
            -- Plan 30 (R15), appended: stage then activate, the files of a version, bindings per channel, what each instance has. Nothing above is changed; a database at migration 1 gains these and
            -- the old DefinitionStore keeps working on it. A version's manifest is its content column (opaque text, the kind's business); a version published with files hashes its content and file list.
            ALTER TABLE {table:definition_version} {{addcolumn}} progress {{text}} NULL;
            ALTER TABLE {table:definition_version} {{addcolumn}} approved_by {{key}} NULL;
            ALTER TABLE {table:definition_version} {{addcolumn}} approved_at {{time}} NULL;

            -- staged_version is the version prepared but not yet active. version is 0 while a channel has a staged version and nothing active yet (no version is numbered 0).
            ALTER TABLE {table:definition_serving} {{addcolumn}} staged_version {{int}} NULL;
            ALTER TABLE {table:definition_serving} {{addcolumn}} staged_at {{time}} NULL;
            ALTER TABLE {table:definition_serving} {{addcolumn}} staged_by {{key}} NULL;

            -- note carries what an event needs to say beyond its columns: a bound slot's name, an administrator's choice to activate although instances failed.
            ALTER TABLE {table:definition_event} {{addcolumn}} note {{text}} NULL;

            -- The files of a version: path within the version, SHA-256, size, media type, and the payload that holds the bytes (PayloadStore). A file unchanged between versions is one payload.
            CREATE TABLE {table:definition_artifact} (
                kind        {{key}} NOT NULL,
                name        {{key}} NOT NULL,
                version     {{int}} NOT NULL,
                path        {{key}} NOT NULL,
                sha256      {{key}} NOT NULL,
                size        {{int}} NOT NULL,
                media_type  {{key}} NULL,
                payload_id  {{uuid}} NOT NULL,
                PRIMARY KEY (kind, name, version, path)
            );
            CREATE INDEX {index:definition_artifact_by_sha} ON {table:definition_artifact}(sha256);

            -- What a slot a definition declares is bound to in one channel, and how many times it was changed (revision, the optimistic-concurrency token of a bind).
            CREATE TABLE {table:definition_binding} (
                channel     {{key}} NOT NULL,
                kind        {{key}} NOT NULL,
                name        {{key}} NOT NULL,
                slot        {{key}} NOT NULL,
                bound_to    {{key}} NOT NULL,
                revision    {{int}} NOT NULL,
                bound_by    {{key}} NOT NULL,
                bound_at    {{time}} NOT NULL,
                PRIMARY KEY (channel, kind, name, slot)
            );

            -- The version one instance has of a definition in a channel and its state (preparing, ready, active, failed). instance is a runner instance's or a serving instance's id, as text.
            -- gone_at is set when the instance left the group (its lease expired); retention removes such rows.
            CREATE TABLE {table:definition_instance_status} (
                instance     {{key}} NOT NULL,
                kind         {{key}} NOT NULL,
                name         {{key}} NOT NULL,
                channel      {{key}} NOT NULL,
                version      {{int}} NOT NULL,
                state        {{key}} NOT NULL,
                error_text   {{text}} NULL,
                reported_at  {{time}} NOT NULL,
                gone_at      {{time}} NULL,
                PRIMARY KEY (instance, kind, name, channel)
            );
            CREATE INDEX {index:definition_instance_status_by_definition} ON {table:definition_instance_status}(kind, name, channel);
            """,
            """
            -- Plan 28a R17: what an instance found when it prepared a version beyond ready or failed. note_text is the instance's own words (for a runner: what the dry run of the progress migration
            -- would do, the losses first); has_losses is 1 when that dry run would lose progress, which keeps the version from activating by itself until an administrator confirms the losses.
            ALTER TABLE {table:definition_instance_status} {{addcolumn}} note_text {{text}} NULL;
            ALTER TABLE {table:definition_instance_status} {{addcolumn}} has_losses {{int}} NOT NULL DEFAULT 0;

            -- Plan 28a R18: while an activation waits for the runs of a package in flight, no new run of it starts. One row per definition and channel, with a lease (expires_at): a holder that dies
            -- does not hold forever.
            CREATE TABLE {table:definition_activation_hold} (
                kind        {{key}} NOT NULL,
                name        {{key}} NOT NULL,
                channel     {{key}} NOT NULL,
                held_by     {{key}} NOT NULL,
                held_at     {{time}} NOT NULL,
                expires_at  {{time}} NOT NULL,
                PRIMARY KEY (kind, name, channel)
            );
            """,
            """
            -- Plan 24a UC01: the format of a version's content (24 section 2.4). Formats are numbered from 1 per kind; every version stored before this column is format 1. A serving or runner
            -- instance reads the current format of a kind and the one before it and refuses a newer one with a message; a publish is refused when a live instance of the group cannot read it.
            ALTER TABLE {table:definition_version} {{addcolumn}} format {{int}} NOT NULL DEFAULT 1;
            """,
            """
            -- Plan 30 PB03: the signature a publisher sent with a version (ed25519:<key id>:<signature>, over the manifest and the path and SHA-256 of every file) and the key id that verified it; both null for a
            -- version stored unsigned. The group's trust store: the publisher keys a kind accepts, one row for each (kind, key id); a revoked key (revoked_at) refuses new versions and is kept as history.
            ALTER TABLE {table:definition_version} {{addcolumn}} signature {{text}} NULL;
            ALTER TABLE {table:definition_version} {{addcolumn}} signer {{key}} NULL;
            CREATE TABLE {table:definition_publisher_key} (
                kind        {{key}} NOT NULL,
                key_id      {{key}} NOT NULL,
                public_key  {{text}} NOT NULL,
                label       {{text}} NULL,
                added_by    {{key}} NOT NULL,
                added_at    {{time}} NOT NULL,
                revoked_at  {{time}} NULL,
                revoked_by  {{key}} NULL,
                PRIMARY KEY (kind, key_id)
            );
            """,
            """
            -- The build record a version was deployed from: the text the publisher sent and signed with the version (the Workspace server, project, workspace and build, the commit and what the
            -- build's checks found), kept as it was sent so the signature can be checked again; null for a version published without one.
            ALTER TABLE {table:definition_version} {{addcolumn}} build_record {{text}} NULL;
            """,
            """
            -- A staged version that waits for an administrator: it is prepared as any staged version is, but never activated by itself. The publisher asked for the wait (a deploy that runs the package's
            -- preflight on the staged version before it is served); the administrator's activation removes the row. One row per channel, naming the version it holds; a later stage replaces it.
            CREATE TABLE {table:definition_staged_hold} (
                kind        {{key}} NOT NULL,
                name        {{key}} NOT NULL,
                channel     {{key}} NOT NULL,
                version     {{int}} NOT NULL,
                reason      {{text}} NOT NULL,
                held_by     {{key}} NOT NULL,
                held_at     {{time}} NOT NULL,
                PRIMARY KEY (kind, name, channel)
            );
            """,
            """
            -- The bindings of the slots are a file of each server's part of the central configuration (bindings.yaml), which the server reads from its own copy.
            DROP TABLE {table:definition_binding};
            """,
            """
            -- The publisher keys a group takes are the ones the suite's signed policy names, the same for every kind, so the group keeps no trust store of its own.
            DROP TABLE {table:definition_publisher_key};
            """,
            """
            -- What a group serves is kept by deployment, and a channel is named by a stable id with its name as the label, so renaming a channel keeps everything under it.
            -- The tables keyed by the channel's name are dropped, not converted: the group's administrator publishes again (the module's notice says so). The versions and
            -- their files name no channel and stay.
            DROP TABLE {table:definition_serving};
            DROP TABLE {table:definition_event};
            DROP TABLE {table:definition_instance_status};
            DROP TABLE {table:definition_activation_hold};
            DROP TABLE {table:definition_staged_hold};

            -- Each channel the group has held anything under: its stable id, its lifecycle, and its name, which is only its label. A rename changes name and keeps id.
            CREATE TABLE {table:definition_channel} (
                id          {{key}} NOT NULL,
                lifecycle   {{key}} NOT NULL,
                name        {{key}} NOT NULL,
                created_at  {{time}} NOT NULL,
                renamed_at  {{time}} NULL,
                renamed_by  {{key}} NULL,
                PRIMARY KEY (id)
            );
            CREATE UNIQUE INDEX {index:definition_channel_by_name} ON {table:definition_channel}(lifecycle, name);

            -- Each deployment the group serves, with its lifecycle and the id of its channel. is_implicit is 1 for the deployment a channel's own publishes go to
            -- (one per channel, keyed by the channel's id), 0 for a named deployment.
            CREATE TABLE {table:definition_deployment} (
                deployment   {{key}} NOT NULL,
                lifecycle    {{key}} NOT NULL,
                channel_id   {{key}} NOT NULL,
                is_implicit  {{int}} NOT NULL,
                created_at   {{time}} NOT NULL,
                created_by   {{key}} NOT NULL,
                PRIMARY KEY (deployment)
            );
            CREATE INDEX {index:definition_deployment_by_channel} ON {table:definition_deployment}(channel_id);

            -- The version a deployment serves, the one before it (what a rollback returns to) and the one it has staged. One row per deployment and definition.
            -- version is 0 while a deployment has a version staged and nothing active yet (no version is numbered 0).
            CREATE TABLE {table:deployment_serving} (
                deployment       {{key}} NOT NULL,
                kind             {{key}} NOT NULL,
                name             {{key}} NOT NULL,
                version          {{int}} NOT NULL,
                previous_version {{int}} NULL,
                switched_at      {{time}} NOT NULL,
                switched_by      {{key}} NOT NULL,
                staged_version   {{int}} NULL,
                staged_at        {{time}} NULL,
                staged_by        {{key}} NULL,
                PRIMARY KEY (deployment, kind, name)
            );

            -- Append-only: one row for each publish, stage, activation, switch, rollback, retirement, bind and approval. Instances poll it with WHERE id > $last.
            -- deployment is '-' for an event of a version that is in no deployment (an approval). note carries what an event needs to say beyond its columns.
            CREATE TABLE {table:deployment_event} (
                {{identity:id}},
                action       {{key}} NOT NULL,
                deployment   {{key}} NOT NULL,
                kind         {{key}} NOT NULL,
                name         {{key}} NOT NULL,
                version      {{int}} NOT NULL,
                actor_id     {{key}} NOT NULL,
                happened_at  {{time}} NOT NULL,
                note         {{text}} NULL
            );

            -- The version one instance has of a definition in a deployment and its state (preparing, ready, active, failed), with what it found (note_text; has_losses is 1 when a
            -- runner's dry run of the progress migration would lose progress). gone_at is set when the instance left the group; retention removes such rows.
            CREATE TABLE {table:deployment_instance_status} (
                instance     {{key}} NOT NULL,
                deployment   {{key}} NOT NULL,
                kind         {{key}} NOT NULL,
                name         {{key}} NOT NULL,
                version      {{int}} NOT NULL,
                state        {{key}} NOT NULL,
                error_text   {{text}} NULL,
                reported_at  {{time}} NOT NULL,
                gone_at      {{time}} NULL,
                note_text    {{text}} NULL,
                has_losses   {{int}} NOT NULL DEFAULT 0,
                PRIMARY KEY (instance, deployment, kind, name)
            );
            CREATE INDEX {index:deployment_instance_status_by_place} ON {table:deployment_instance_status}(deployment, kind, name);

            -- While an activation waits for the runs of a package in flight, no new run of it starts. One row per deployment and definition, with a lease (expires_at).
            CREATE TABLE {table:deployment_activation_hold} (
                deployment  {{key}} NOT NULL,
                kind        {{key}} NOT NULL,
                name        {{key}} NOT NULL,
                held_by     {{key}} NOT NULL,
                held_at     {{time}} NOT NULL,
                expires_at  {{time}} NOT NULL,
                PRIMARY KEY (deployment, kind, name)
            );

            -- A staged version that waits for an administrator. One row per deployment and definition, naming the version it holds; a later stage replaces it.
            CREATE TABLE {table:deployment_staged_hold} (
                deployment  {{key}} NOT NULL,
                kind        {{key}} NOT NULL,
                name        {{key}} NOT NULL,
                version     {{int}} NOT NULL,
                reason      {{text}} NOT NULL,
                held_by     {{key}} NOT NULL,
                held_at     {{time}} NOT NULL,
                PRIMARY KEY (deployment, kind, name)
            );
            """,
        ],
        // an instance that left the group: its status rows are history after the retention age
        retention: [new RetentionRule("deployment_instance_status", "gone_at")],
        // the tenth migration drops the tables keyed by channel and makes them again keyed by deployment, which the code of version 9 cannot read; the ninth migration drops the trust store, which the code of version 8 reads; the eighth migration drops the bindings, which the code of version 7 reads, so it is not compatible with the previous version; the seventh migration (the staged hold) adds a table, which the code of version 6 never reads, so a version it staged without a hold activates as before; the sixth migration (the build record) adds a nullable column, which the code of version 5 never reads; the fifth (signatures and the trust store) adds nullable columns and a table, which the code of version 4 never reads, so it is compatible as the fourth is; the fourth only adds a column with a default, which the code of version 3 never reads and whose inserts it leaves to the default (format 1): an instance of the previous version still works with it
        compatibleWithPrevious: 0,
        breaks: [new StateModuleBreak(10, OldLayoutNotice)]);

    /// <summary>
    /// What a service says when it finds the module at the layout of an earlier release, keyed by channel: the migration to version 10 drops what each channel served, staged, held and
    /// reported, and converts none of it.
    /// </summary>
    public const string OldLayoutNotice =
        "The group's definitions were kept by channel name; this release keeps them by deployment and a stable channel id, and does not convert them. " +
        "The versions published stay, and nothing is served: publish each definition again (or promote it again) to every channel that served it.";
}

/// <summary>
/// The <c>app_storage</c> module (plan 26 section 2a, plan 29 section 3.4): small JSON values an app keeps through the host. Kept per group, keyed by app instance. The value stays
/// text exactly as the app wrote it (a <c>jsonb</c> column would reorder its keys and change its size, which the quota counts); <c>size</c> is its UTF-8 length so an instance's total is a
/// sum and not a scan. The store that uses it moves with the serving layer (plan 29a Q16).
/// </summary>
public static class AppStorageModule
{
    public const string Name = "app_storage";

    public static StateModule Module { get; } = new(
        Name,
        StateScopeKind.Group,
        [
            """
            -- scope is 'user' (owner is the person's id) or 'instance' (owner is empty). instance is the app instance, so two instances of one app never share a row.
            -- row_version counts up from 1 for a key and is what an optional if_version check compares.
            CREATE TABLE {table:entry} (
                instance     {{key}} NOT NULL,
                scope        {{key}} NOT NULL,
                owner        {{key}} NOT NULL,
                stored_key   {{key}} NOT NULL,
                value        {{text}} NOT NULL,
                size         {{int}} NOT NULL,
                row_version  {{int}} NOT NULL,
                updated_at   {{time}} NOT NULL,
                PRIMARY KEY (instance, scope, owner, stored_key)
            );
            """,
        ]);
}
