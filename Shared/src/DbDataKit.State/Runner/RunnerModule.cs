namespace DbDataKit.State;

/// <summary>
/// The <c>runner</c> module (plan 28a R04, decisions DR10 and DR11): what is about <b>runners</b>, kept per group (the runner group's instances share it). Package versions, artifacts,
/// bindings and per-instance preparation status are plan 30's and live in <c>definitions</c>; a task's progress is <c>runner_progress</c>'s; a run is <c>runs</c>'.
/// <list type="bullet">
/// <item><c>instance</c>: one process of a runner, with the heartbeat that is its lease. A runner that stops heartbeating is gone to the others after the lease timeout.</item>
/// <item><c>instance_label</c>: the labels of each instance, packages are routed by them: <c>admin</c>, the labels the group's <c>runner.yaml</c> gives the instance's machine, copied by the runner at its start and each heartbeat; <c>reported</c>, what the runner says about itself.</item>
/// <item><c>capability</c>: what a runner reports about its environment (<c>network: outside</c>, <c>memory_limit: enforced|watched</c>); it reports, the suite does not enforce (plan 28 section 5).</item>
/// <item><c>task_projection</c>: one row per package, deployment and task, rebuilt from the active manifest at activation; the scheduler loop reads only this.</item>
/// <item><c>trigger_state</c>: when a trigger last fired and its cursor.</item>
/// <item><c>connection_copy</c>: the definition of a console connection a slot is bound to (plan 27a IX23), with the version the console and the runner both compute; secrets stay references.</item>
/// <item><c>task_lineage</c>: what a task reported it read and wrote (plan 27a IX12), one row per task, direction and name, for the runner's lineage route.</item>
/// <item>A task's place in every table is its deployment: a named deployment's name, or <c>channel:&lt;channel id&gt;</c> for a channel's implicit deployment (<see cref="DefinitionDeployments"/>).</item>
/// </list>
/// Documents a task or a trigger carries (schedule, triggers, limits) are kept as the text they were written as (<c>{{text}}</c>, not <c>{{json}}</c>): PostgreSQL's jsonb would reformat them.
/// History: an instance that has not heartbeat for the retention age is removed with its labels and capabilities, and a <c>task_lineage</c> row no run has reported again for the age the run history is kept
/// (<c>runs.run</c>) is removed too; the rest is current state.
/// </summary>
public static class RunnerModule
{
    public const string Name = "runner";

    public static StateModule Module { get; } = new(
        Name,
        StateScopeKind.Group,
        [
            """
            -- One process of a runner. state is Running or Gone; heartbeat_at is the lease: an instance whose heartbeat is older than the lease timeout is not live, whatever its state says.
            CREATE TABLE {table:instance} (
                id            {{uuid}} PRIMARY KEY,
                runner        {{key}} NOT NULL,
                host          {{key}} NOT NULL,
                version       {{key}} NOT NULL,
                started_at    {{time}} NOT NULL,
                heartbeat_at  {{time}} NOT NULL,
                state         {{key}} NOT NULL
            );
            CREATE INDEX {index:instance_by_heartbeat} ON {table:instance}(state, heartbeat_at);

            -- A label of an instance: source is admin (an administrator set it) or reported (the runner says it about itself).
            CREATE TABLE {table:instance_label} (
                instance_id   {{uuid}} NOT NULL,
                label         {{key}} NOT NULL,
                source        {{key}} NOT NULL,
                PRIMARY KEY (instance_id, label)
            );

            -- What an instance reports about its environment: name and value, and when it last said so.
            CREATE TABLE {table:capability} (
                instance_id       {{uuid}} NOT NULL,
                name              {{key}} NOT NULL,
                capability_value  {{key}} NOT NULL,
                reported_at       {{time}} NOT NULL,
                PRIMARY KEY (instance_id, name)
            );

            -- A loosened default, recorded (plan 28 section 5). scope is a package name, or * for every package; setting names what was loosened.
            CREATE TABLE {table:posture_choice} (
                scope         {{key}} NOT NULL,
                setting       {{key}} NOT NULL,
                chosen_by     {{key}} NOT NULL,
                chosen_at     {{time}} NOT NULL,
                note          {{text}} NULL,
                PRIMARY KEY (scope, setting)
            );

            -- What the scheduler loop reads for a task: the active manifest's schedule, triggers and limits as the text they were written as, the labels it requires (a JSON array as text) and the hash
            -- of its progress declaration. Rebuilt wholesale for a package and channel at activation.
            CREATE TABLE {table:task_projection} (
                package          {{key}} NOT NULL,
                channel          {{key}} NOT NULL,
                task             {{key}} NOT NULL,
                version          {{key}} NOT NULL,
                schedule         {{text}} NULL,
                triggers         {{text}} NULL,
                limits           {{text}} NULL,
                required_labels  {{text}} NULL,
                progress_hash    {{key}} NULL,
                rebuilt_at       {{time}} NOT NULL,
                PRIMARY KEY (package, channel, task)
            );

            -- When a trigger of a task last fired and where it got to (a position in what it watches), as opaque text.
            CREATE TABLE {table:trigger_state} (
                package        {{key}} NOT NULL,
                channel        {{key}} NOT NULL,
                task           {{key}} NOT NULL,
                trigger_id     {{key}} NOT NULL,
                last_fired_at  {{time}} NULL,
                cursor_text    {{text}} NULL,
                PRIMARY KEY (package, channel, task, trigger_id)
            );
            """,
            // plan 29b U02: what an instance records about its binary, so a migration can tell whether a live instance still works with it (module_versions is name=version;name=version)
            """
            ALTER TABLE {table:instance} {{addcolumn}} software_version {{key}} NULL;
            ALTER TABLE {table:instance} {{addcolumn}} module_versions {{text}} NULL;
            """,
            // plan 24a UC01: which formats of each kind of published definition the instance reads (kind=previous-current;kind=previous-current), so a publish can be refused while a live instance cannot read it
            """
            ALTER TABLE {table:instance} {{addcolumn}} definition_formats {{text}} NULL;
            """,
            // plan 24a UC05: the compatibility generation the instance's binary was built with (plan 24 section 2), so a console and the group's tools can tell which instances are further apart than N and N-1
            // plan 24a UC05 (the generation column) and plan 28c E09 (who schedules a task, what the runner would have queued): no release holds the runner module yet, so the E09 tables are part of this newest migration
            """
            ALTER TABLE {table:instance} {{addcolumn}} generation {{int}} NULL;

            -- owner is old, observe or runner. A task with no row is scheduled by the runner. changed_by and reason are the audit's words, kept beside the setting so a console can show them.
            CREATE TABLE {table:task_owner} (
                package     {{key}} NOT NULL,
                channel     {{key}} NOT NULL,
                task        {{key}} NOT NULL,
                owner       {{key}} NOT NULL,
                changed_by  {{key}} NOT NULL,
                changed_at  {{time}} NOT NULL,
                reason      {{text}} NULL,
                PRIMARY KEY (package, channel, task)
            );

            -- One scheduling decision of an observed task: source runner is what the runner would have queued at decided_at (paused: it would have passed the time over), source old is what the product's own scheduler reported queuing.
            CREATE TABLE {table:task_decision} (
                package     {{key}} NOT NULL,
                channel     {{key}} NOT NULL,
                task        {{key}} NOT NULL,
                source      {{key}} NOT NULL,
                decided_at  {{time}} NOT NULL,
                missed      {{int}} NOT NULL,
                paused      {{int}} NOT NULL,
                PRIMARY KEY (package, channel, task, source, decided_at)
            );
            """,
            // plan 27a IX23: a connection of the console that a channel's slot is bound to, handed over by the console as its definition with secret references (never a value) and kept here, so the runner does not read the console's folder
            """
            CREATE TABLE {table:connection_copy} (
                name        {{key}} NOT NULL,
                version     {{key}} NOT NULL,
                kind        {{key}} NOT NULL,
                definition  {{text}} NOT NULL,
                sent_by     {{key}} NOT NULL,
                sent_at     {{time}} NOT NULL,
                PRIMARY KEY (name)
            );
            """,
            // plan 27a IX12: what a task reported it read and wrote (the DbDataKit.Jobs library's run.Lineage(reads, writes)), kept so the runner's lineage route can show the outside systems a task touches. One row per package, channel, task, direction (reads or
            // writes) and name, with the run that said it last and how often: a rerun updates the row and adds none. name is a lineage identity for a dataset or external://<kind>/<name> for an outside system; name_hash (SHA-256, lower-case hex) is what the key
            // uses, so a long name cannot overflow it.
            """
            CREATE TABLE {table:task_lineage} (
                package       {{key}} NOT NULL,
                channel       {{key}} NOT NULL,
                task          {{key}} NOT NULL,
                direction     {{key}} NOT NULL,
                name_hash     {{key}} NOT NULL,
                name          {{text}} NOT NULL,
                last_run      {{uuid}} NULL,
                last_seen_at  {{time}} NOT NULL,
                seen          {{int}} NOT NULL,
                PRIMARY KEY (package, channel, task, direction, name_hash)
            );
            """,
            // the choices that loosened a default of the runner go: a production connection in another channel and a version allowed outside the sandbox are fields of the
            // binding in the group's bindings.yaml, and the time, memory and CPU a package may have are the limits of the group's runner.yaml (Design: DbDataRunner/README.md#the-security-posture)
            """
            DROP TABLE {table:posture_choice};
            """,
            // the runner schedules every task it serves: the tables that recorded another scheduler as a task's owner, and what the runner would have queued while it only watched, go
            """
            DROP TABLE {table:task_owner};
            DROP TABLE {table:task_decision};
            """,
            // what the runner keeps about a task is kept by deployment (a named deployment's name, or channel:<channel id> for a channel's implicit deployment), so a rename of the
            // channel keeps it and two deployments in one channel keep their own; the tables keyed by the channel's name are dropped, not converted (the module's notice says what is lost)
            """
            DROP TABLE {table:task_projection};
            DROP TABLE {table:trigger_state};
            DROP TABLE {table:task_lineage};
            """,
            """
            -- What the scheduler loop reads for a task of a deployment: the active manifest's schedule, triggers and limits as the text they were written as, the labels it requires (a JSON array
            -- as text) and the hash of its progress declaration. Rebuilt wholesale for a package and deployment at activation.
            CREATE TABLE {table:task_projection} (
                package          {{key}} NOT NULL,
                deployment       {{key}} NOT NULL,
                task             {{key}} NOT NULL,
                version          {{key}} NOT NULL,
                schedule         {{text}} NULL,
                triggers         {{text}} NULL,
                limits           {{text}} NULL,
                required_labels  {{text}} NULL,
                progress_hash    {{key}} NULL,
                rebuilt_at       {{time}} NOT NULL,
                PRIMARY KEY (package, deployment, task)
            );

            -- When a trigger of a task of a deployment last fired and where it got to (a position in what it watches), as opaque text.
            CREATE TABLE {table:trigger_state} (
                package        {{key}} NOT NULL,
                deployment     {{key}} NOT NULL,
                task           {{key}} NOT NULL,
                trigger_id     {{key}} NOT NULL,
                last_fired_at  {{time}} NULL,
                cursor_text    {{text}} NULL,
                PRIMARY KEY (package, deployment, task, trigger_id)
            );

            -- What a task of a deployment reported it read and wrote: one row per package, deployment, task, direction (reads or writes) and name, with the run that said it last and how
            -- often. name is a lineage identity for a dataset or external://<kind>/<name> for an outside system; name_hash (SHA-256, lower-case hex) is what the key uses.
            CREATE TABLE {table:task_lineage} (
                package       {{key}} NOT NULL,
                deployment    {{key}} NOT NULL,
                task          {{key}} NOT NULL,
                direction     {{key}} NOT NULL,
                name_hash     {{key}} NOT NULL,
                name          {{text}} NOT NULL,
                last_run      {{uuid}} NULL,
                last_seen_at  {{time}} NOT NULL,
                seen          {{int}} NOT NULL,
                PRIMARY KEY (package, deployment, task, direction, name_hash)
            );
            """,
        ],
        // the last two migrations drop the tables keyed by channel and make them again keyed by deployment, which the code of the version before cannot read
        compatibleWithPrevious: 0,
        breaks: [new StateModuleBreak(9, OldLayoutNotice)],
        retention:
        [
            // an instance that went quiet is history; its labels and capabilities go with it
            new RetentionRule("instance", "heartbeat_at", Children: [new RetentionChild("instance_label", "instance_id"), new RetentionChild("capability", "instance_id")]),
            // what a task said it touched lasts as long as the run that last said it: same age, measured from when it was last reported
            new RetentionRule("task_lineage", "last_seen_at", AgesWith: $"{RunsModule.Name}.run"),
        ]);

    /// <summary>
    /// What a service says when it finds the module at the layout of an earlier release, keyed by channel name: the migration to version 9 drops each task's projection, its triggers'
    /// cursors and its lineage, and converts none of them.
    /// </summary>
    public const string OldLayoutNotice =
        "Each task's schedule projection, trigger cursors and reported lineage were kept by channel name; this release keeps them by deployment, and does not convert them. " +
        "No task is scheduled until its package's version is activated again (publish or switch it again in each channel), an after-run, file or store-change trigger starts " +
        "from what happens after that, and a task's lineage shows what it reports from its next run. Paused tasks run again: pause them again on the Runner's task page.";
}
