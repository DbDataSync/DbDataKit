# DbDataRunner

The runner: it schedules and runs the tasks of published packages, each in a process of its own, with retries, time and memory limits, a run history, logs and the progress a task keeps between runs. A package is a manifest (`package/1`: its tasks, schedules, inputs and limits) and its code; the first kind it runs is a compiled .NET project, started through the task host. This is the runner's host: the engine is the library `DbDataKit.Runner` (its README has the rules the engine keeps), the host adds a management API the console calls, its own state database, the publish API and its command line. Groups of runners share one state database; the console hosts a copy of the engine too (below).

The commands below are those of the program `dbdatakit-runner`. On an install the program is in the Runner's container, and a person runs a
command through the host service on that machine: `sudo dbdatakit runner` followed by the command, such as `sudo dbdatakit runner tasks list`
([docs/host-service.md](../docs/host-service.md#other-commands-through-the-console)). A file or folder a command names
is read or written inside the container. The host service runs `server run` itself.

```
dbdatakit-runner server run [--repo <server directory>] [--listen https://127.0.0.1:7840]
dbdatakit-runner pair --host <console address> --token <token|-> --suite-root sha256:<hex> [--address <https address>] [--name <name>] [--repo <server directory>] [--no-restart]   # the command the console prints (dbdatakit-console setup invite): joins it at the next start; `--no-restart` says the server is restarted by hand
dbdatakit-runner server id [--repo <server directory>]   # the instance id this runner joined with
dbdatakit-runner package require-signatures [on|off] [--repo <server directory>]
dbdatakit-runner package require-trial-run [on|off] [--repo <server directory>]
dbdatakit-runner package allow-production-binding <package> <slot> <channel> [--confirm] [--revoke] [--note <text>] [--repo <server directory>]
dbdatakit-runner package install <manifest.yaml> <directory> [--channel dev] [--repo <server directory>]   # the development path, see below
dbdatakit-runner package bind <package> <slot>=<connection>... [--channel dev] [--repo <server directory>]   # the development path, see below
dbdatakit-runner package build <project directory> --out <directory> [--source <feed>]... [--cache <directory>] [--offline] [--locked] [--no-lock-write]   # an integration project into package.yaml and files/, csx without the SDK
dbdatakit-runner package test <project directory> [--source <feed>]... [--cache <directory>] [--offline] [--locked] [--no-lock-write]   # build, then run tests/*.csx against the package with RunSimulator
dbdatakit-runner tasks list [--repo <server directory>]
dbdatakit-runner tasks run <package>/<channel>/<task> [name=value ...] [--dry-run] [--repo <server directory>]
dbdatakit-runner tasks pause <package>/<channel>/<task> [--repo <server directory>]
dbdatakit-runner tasks resume <package>/<channel>/<task> [--repo <server directory>]
dbdatakit-runner label add <label> --instance <id|this> [--repo <server directory>]
dbdatakit-runner label remove <label> --instance <id|this> [--repo <server directory>]
dbdatakit-runner label list [--instance <id|this>] [--repo <server directory>]
dbdatakit-runner lineage graph [--kind <kind>] [--repo <server directory>]   # the deployment lineage of the group (plan 28c E24): packages, versions, channels, runners, runs; the directory is the other local verbs'; the group is the `group:` line of its server.yaml
dbdatakit-runner lineage impact <node> [--depth <n>] [--repo <server directory>]
dbdatakit-runner lineage provenance <node> [--depth <n>] [--repo <server directory>]
dbdatakit-runner lineage where <definition> [--channel <channel>] [--repo <server directory>]   # where is this deployed: channels, active and previous version, who activated and when, the runners ready or active
dbdatakit-runner lineage on <runner> [--repo <server directory>]   # what is deployed on a runner (an instance id or a host)
dbdatakit-runner lineage runs <definition> <version> [--repo <server directory>]   # the runs that named a version
dbdatakit-runner runs list [--package <name>] [--channel <name>] [--task <name>] [--outcome <outcome>] [--limit <n>] [--repo <server directory>]
dbdatakit-runner state show [--offline] [--engine sqlserver|postgres] [--repo <server directory>]    # the state database: engine, namespaces, module versions, pending migrations; creates nothing
dbdatakit-runner state test [--engine sqlserver|postgres] [--repo <server directory>]                  # opens it read-only and checks rights, engine version and clashes; stops at the first failure with the fix
dbdatakit-runner state grants [--login <database role or user>] [--migrate] [--engine sqlserver|postgres] [--repo <server directory>]
dbdatakit-runner state init|export|import|verify|move ...   # the shared verbs over the `state:` section of `server.yaml` (plan 29b C07)
dbdatakit-runner secret set|list|delete|check [--recovery]   # the runner's own secret store, through the running runner (--recovery: the files, runner stopped): the password of its state login, `dbdatakit:server:state:<name>`
dbdatakit-runner cert show|ensure|check|renew [--repo <server directory>]
dbdatakit-runner health check [--url <url>] [--repo <server directory>]
```

## The server's directory

`--repo` (or `DBDATAKIT_DATA_RUNNER`, or the folder `runner` under `DBDATAKIT_DATA`; by default a folder under the user's local application data) names the runner's data folder: `server.yaml`, the join request until the join, and the startup logs. The files below are in its volume, `DBDATAKIT_VOLUME_RUNNER` (`/volume` in the image), or in the same folder when that is not set. [docs/configuration.md](../docs/configuration.md#the-runner) lists what the runner keeps in each place and in its state.

| Path | What |
| --- | --- |
| `connections/` | connection files of the runner's own, which win over a copy the console sent |
| `secrets/` | the runner's own secret store and its key ring: the group's key, the password of its state login and of its certificate, the logins sent to it |
| `tls.pfx`, `tls.cer` | the server's self-signed certificate, served until it joins a console; then it serves its suite certificate (`trust/`). Its password is in the secret store (`dbdatakit:server:tls:pfx-password`, [docs/install.md](../docs/install.md#the-servers-own-certificate)) |
| `cache/` | the materialized package versions: each file once by hash, a read-only directory per version; a run reads it and never writes it |
| `scratch/` | one directory per run (its working and temp directory), removed after the run |
| `run/` | the socket the task processes talk to, in a directory only the runner's account can use (mode 0700) |
| `connections/` | the runner's own connection files (`connection/1`). A runner joined to a console runs from a local copy of this folder: the console keeps it in its configuration repository under `servers/<instance id>/connections/` and sends it after each change; `connections/.config-copy.json` records the console's commit the files are and each file's hash ([DbDataKit/README.md](../DbDataKit/README.md#the-servers-configuration)). With the console down, the runner runs from the files it holds. Every runner of a group follows the configuration folder the console sent to one of them through the group's state |

The task host, `dbdatakit-taskhost`, is published into `taskhost/` beside the program by the build and by `dotnet publish`, with its own dependencies (it runs on plain .NET, not on the ASP.NET framework the server uses). A server that cannot find it does not start, and says where it looked.

The built-in package `dbdatakit-metadata` is published into `builtin/dbdatakit-metadata/` beside the program the same way. Its tasks `discover`, `describe` and `facts` read the shape of a database through a project package's slot, for a person a console names (`POST /api/v1/metadata/<channel>/<task>`, below). The runner puts the package in a channel the first time a read is asked there, from those files, and again when they differ from what the channel serves ([docs/authoring-metadata.md](../docs/authoring-metadata.md#the-built-in-package-dbdatakit-metadata)).

The built-in package `dbdatakit-agents` is published into `builtin/dbdatakit-agents/` the same way. Its task `evaluate` runs an agent's evaluation set on the model the channel binds for the agent (`POST /api/v1/agents/<name>/evaluate`, below), and the runner installs it in a channel the first time an evaluation is asked there ([docs/agent-tools.md](../docs/agent-tools.md#evaluation-on-a-runner)).

## State

The state is on SQL Server or PostgreSQL. The shared `state:` section of `server.yaml` in the server's directory names the database (read strictly, never created; `state init` and `state move` write it), or the environment does (the variables win over the file, `state show` says where each setting came from): `DBDATAKIT_STATE_RUNNER_ENGINE` (`sqlserver` or `postgres`) and `DBDATAKIT_STATE_RUNNER_CONNECTION` (the connection string; a `secret:` reference in it is looked up in `DBDATAKIT_SECRET_*` variables, then in the runner's own secret store, so the password need not be written down). A runner with no database named, or with SQLite named, does not start and names the setting to change:

```
dbdatakit-runner state init --topology service --engine postgres --connection "Host=db;Database=runner;Username=runner;Password=secret:state-db"
```
 Every verb reads the same two variables, so `tasks`, `runs` and `package` work on the state the server uses. `state show` and `state test` say what the runner would open and whether it can; `state grants` prints what a database login needs. The management API has the state endpoints every server has (plan 29b C05, `DbDataKit.State.Api`): `GET /api/v1/state`, the maintenance mode (the runner then schedules and claims nothing new, finishes what runs and reports `idle`) and the move of its own state, which the console starts from Servers > State (PostgreSQL or SQL Server). The tables are the modules `runner` (instances, capabilities, the task schedule), `runs` (history and logs), `runner_progress`, `scheduling` (the work queue, leases, job state and pauses), `definitions` and `payloads` (the published versions and their files), `audit`, `notifications` and `trust` (the instance id, the paired clients and the pairing codes).

## Publishing packages

A package reaches a runner through the console. The Workspace publishes a project's build to a Runner it manages, and "Publish a package from files" on the Runner's Packages screen publishes a folder that holds a `package.yaml` and the files it launches. The console makes the runner's publish calls through its relay, as the signed-in administrator. It asks the runner for every file's hash (`HEAD /api/v1/artifacts/<sha256>`), uploads only the files the runner does not have (`PUT`, streamed, one file at a time), then publishes the version in one call (`PUT /api/v1/definitions/integration/<name>`). A second publish with one changed file sends one file. A staged version is stored without being served: it is not scheduled or run until an administrator activates it.

The `dbdatakit-runner` command line does not publish or promote a package; the console deploys it.

To send a version from one runner group to another, open the Runner's Packages screen in the console and choose **Promote to another runner** on a channel (or **Promote** on a version). The dialog asks for the runner it goes to, the channel it is read from here, the channel it goes to there, the version (empty for the one the channel serves), whether it is staged or served at once there (or as the target decides), and the connections of the target channel, one `slot=connection` per line. The console then works as the signed-in person: it reads the version from the source runner, which needs a viewer or an administrator there, asks the target runner which files it has, sends only the missing ones and publishes the same manifest, dependencies and signature, which needs a publisher or an administrator there. The target verifies the signature against its own trust store, so its administrator must trust the key. The two groups number their versions on their own. The connections given in the dialog are bound in the target channel first; a slot nobody bound there refuses the promotion and the message names it, as does a dependency that is not active there. Promoting the same version again sends nothing.

A publisher owns the packages it creates (the first publisher of a name owns it, `OwnerScope` of plan 13 W12): it can publish, stage and bind only those. Another client's package, or one an administrator made, is refused with 403 and audited. A viewer cannot publish. Activate, switch, rollback and retire are an administrator's. What is refused by the kind's validator, with the reason: the manifest is not valid `package/1`, it names another package than the path, the launch assembly (or an executable's relative command) is not among the files, a file was never uploaded, or the package was built against a .NET, DbDataKit.Jobs or runner-protocol contract this runner does not serve (the message names both and asks for a republish), or the manifest uses a newer key of `package/1` this runner does not read (`launch.runtime`, `runtime`: the message names the key). A definition package that names its runtime (`launch.runtime`) is staged only when the channel has a runtime of that name active inside the range (plan 28c E04).

**Signatures (plan 30 section 6.2) are not built yet.** Every version is recorded as `unsigned` (in the audit and in the publish answer). The seam is `IVersionSignatureVerifier` (the default checks nothing); the administrator's setting `require_signatures` (`package require-signatures on`, or `PUT /api/v1/settings/require_signatures`) refuses a version that is not verified, naming the missing signature, so with the setting on and no verifier every publish is refused.

A runtime package (plan 28c E04) is run from a read-only view shared by the runs that use it; the view is made of links, except for a runtime that a host program starts (`dotnet {runtime}/bin/Engine.dll`, as Sync's engine is), which gets copies, because the host looks for its runtime configuration beside the object a link points at.

After a publish with `serve` (the default of a published version is `stage`; `package install` serves), an activation, a switch or a rollback, the runner rebuilds the task schedule of that package and channel, so the scheduler runs the version the channel serves; a retire removes the schedule.

## Packages: `package install` is the development path

`dbdatakit-runner package install <manifest.yaml> <directory> --channel dev` is the same code in process, without HTTP or a console: it reads a `package/1` manifest and a directory of files (the published output of a .NET project, for instance), checks the manifest with the manifest's own validator, stores the files and makes the version active on the channel in the runner's own state, and replaces that channel's task schedule with the manifest's tasks. Installing the same content again changes nothing; changed content is the next version, which the scheduler switches to between runs. It needs the server's directory, not the server: it can run before the first start. The launch assembly must be among the files.

A version whose tasks declare connection slots is refused in a channel where a slot is not bound, so bind the slots first. `dbdatakit-runner
package bind <package> <slot>=<connection>... --channel dev` binds them in the runner's own state through the same code as the Packages screen: the
names are checked, a channel that is not production that would use the connection a production channel uses for the slot is refused, and the bind is audited as
`runner.package.bind`. Each connection is a name of the runner's catalog: a `connection/1` file in `connections/` of its volume, whose logins
are secret references the runner's store resolves. For example, a Build package with the slots `source` and `target`:

```
$ sudo dbdatakit runner secret set dbdatakit:runner:connection:cafe_target:write
Secret value:
Confirm value:
stored dbdatakit:runner:connection:cafe_target:write
$ sudo dbdatakit runner package bind cafe source=cafe_source target=cafe_target --channel dev
cafe in dev: source -> cafe_source, target -> cafe_target.
$ dbdatakit-runner package install package/package.yaml package/files --channel dev
```

The runner serves the channels its group's `runner.yaml` lists, every channel of the install's channels list when it lists none ([The group's settings](#the-groups-settings)); a task on another channel is stored but not scheduled.

## What is served

`/health` and `/version` answer without a token. Everything under `/api` needs the console's suite certificate and its token, within the ceiling the join gave; another service calls only where the trust policy lets its group ([docs/suite-trust.md](../docs/suite-trust.md)). A viewer reads; an operator (an administrator is one) starts, pauses and resumes tasks, and each of those is written to the audit (`runner.task.run`, `runner.task.pause`, `runner.task.resume`: who, through which client, which task), a refused attempt too.

| Call | What |
| --- | --- |
| `GET /api/v1/operations`, `POST /api/v1/operations/<noun>/<verb>` | the Runner's operations, which the console offers to agents on its `/mcp` ([docs/agent-tools.md](../docs/agent-tools.md#the-runners-tools)): `package list`, `show` and `publish`, `channel list`, `task list`, `run`, `pause` and `resume`, `run list`, `show` and `cancel`. A call runs as the person the token names, with the role each operation needs (viewer to read, operator to start, pause and cancel, an administrator to publish), and is written to the management audit in the Runner's state as theirs |
| `GET /api/v1/status` | the state engine, the channels served, what this machine reports (`memory_limit`, `cpu_limit`, `os`, `network`), this process's instance id and every task's status: next due, last run, what is running or waiting, whether it is paused |
| `GET /api/v1/instances[?all=true]` | the group's live instances (host, version, labels with their source, capabilities, items running); `all=true` adds the ones that are gone or silent past their lease, marked `live: false`, which is how the console shows a runner that left |
| `GET /api/v1/instances/<id>/labels`, `PUT /api/v1/instances/<id>/labels` with `labels` | the labels of an instance with who set each (viewer); the second sets the administrator's labels of the running instance's machine to exactly the list, in the `labels` section of `runner.yaml` (an administrator; each change audited as `runner.label.add` or `remove`; a label that is not one, one of a kind the machine reports, more than 32 or a gone instance is refused) |
| `GET /api/v1/lineage` | the deployment graph of the group in the shared lineage wire form (plan 18, plan 28c E24): package, version, channel, runner instance and runtime nodes, the version each instance holds in each channel with its state, and the newest runs joined to the version they named; the design lineage each active version carries (`lineage/design.json`: Build's models and column edges, Sync's replications, plan 18 G18) with a slot's tables named by the connection the channel binds, and the newest run of a task that wrote a table along the edges into it (`runs`); the console joins it with the other servers and answers "where is this deployed" from it (viewer) |
| `GET /api/v1/tracking`, `POST /api/v1/tracking/divergences/<id>/resolve` with `{"resolution": "archive"\|"reset"}` | the runner's own copy of Build's tracking tables (plan 28c E16, E18): per identity (`buildtracking:<engine>://<server>/<database>.<schema>.tracking@<connection>`) and stream the checkpoint and row count, and every divergence, open or resolved, with its common point (viewer); the second resolves an open divergence of that copy with the same rules as every copy of Build's tracking: `archive` keeps the copy's later rows apart, `reset` deletes them, and the copy then follows the target again from the common point (an administrator; audited as `runner.tracking.resolve`, a refusal too; 404 for no such divergence, 409 for one already closed). A project turns the copy off with `tracking: {runner_copy: false}` in its `dbdatabuild.yml`: the follower step after a refresh and the `catch-up` task then copy nothing and say so in the run log |
| `GET /api/v1/quality`, `GET /api/v1/quality/history?dataset=&check=`, `POST /api/v1/quality/release` with `{"dataset": ..., "check": ...}` | the results of the data quality checks the group's tasks evaluated (plan 35 I3), in the group's `quality` module: every check with its latest result and block, the newest results of one check with the run that made each (viewer), and the release of a block a failing check set (an administrator; audited as `runner.quality.release`, a refusal too). `POST /api/v1/quality/run` with `{"dataset": ...}` (operator; plan 35 I3a) queues the `check` task of the package and channel whose run recorded the dataset's newest result (202 with the run; 404 when no result names a run it knows; 409 when that package has no `check` task or one is queued); a refusal for the role is audited as `runner.quality.run`. The shape is the one every server that keeps results answers, so the console's Quality page shows them; `can_run` is false, because a dataset's checks are evaluated by the task that loads it (below, "Checks a task evaluates") |
| `GET /api/v1/runs?package=&channel=&task=&outcome=&limit=&before=` | the run history, newest first; `task` needs the package and the channel. A run's `outcome` is one of `running`, `succeeded`, `completed_with_failures`, `failed`, `stopped` and `interrupted`, the words a package's after-run trigger lists in `on`; the filter also takes the outcome's name without underscores (`completedwithfailures`) |
| `GET /api/v1/runs/<id>`, `GET /api/v1/runs/<id>/logs?after=&limit=` | one run, and its log in the order the lines were written, a page at a time by line id (`after` is the id of the last line seen; at most 1000 a page); the lines of a run that is still going are there while it goes. A page is the next `limit` lines (default 200) with an id greater than `after`, in id order: never more than `limit`, and a line written later always has a higher id, so a client that follows with the last id it saw gets each line once. A run is finished only after its log is complete (the runner's note on the process's exit is the last line), so a finished run's log does not grow. 404 for a run the runner does not have (viewer; plan 28c E13: what Sync's live view and run log read for a replication the runner owns) |
| `GET /api/v1/tasks/<package>/<channel>/<task>/steps/<name>?limit=&before=&key=` | the completed steps of that name across the task's runs, newest first, each with its key, when it started and completed, its result as the JSON the step stored, and for a streamed result the `payload` id the next call reads (viewer; plan 28c E13: Sync's drains keep a `pass-record` per pass and the `change-checks` of the polling gate there) |
| `PUT /api/v1/secrets/<name>` (body `{"value": "..."}`), `GET /api/v1/secrets[?prefix=]`, `DELETE /api/v1/secrets/<name>` | store a login under a `dbdatakit:<service>:<kind>:<name>[:<part>]` name in the runner's encrypted store, list the names (never values), remove one (admin; audited with the name and never the value, a refusal too; 503 saying so when the runner cannot keep a secret; plan 28c E20d) **In a group** (plan 28c E20d): once the console has joined the group (it hands each instance the group's key, below), a login sent to any instance is kept in the group's state (the `trust` module's `group_secret` table) encrypted with the group's key, and every instance that holds the key resolves it; an instance that does not is refused a write and resolves nothing of the group's, naming the key `dbdatakit:runner:state:group-key`. What an instance kept in its own store before the group had a key still resolves. The environment and the credentials directory still come first. |
| `GET /api/v1/kerberos/accounts[/<name>]`, `PUT /api/v1/kerberos/accounts/<name>` (body `{"account", "domain", "password", "kdcs": [], "spns": []}`), `POST /api/v1/kerberos/accounts/<name>/check`, `DELETE /api/v1/kerberos/accounts/<name>` | the domain accounts the runner signs in as (admin): the runner signs in to the domain with the password once and keeps a keytab of the account's AES keys in the group's secret store as `dbdatakit:runner:kerberos:<name>:keytab`, never the password; the secrets calls above neither list nor change those names. Each change and each read of a keytab is audited. 422 is the domain's refusal in words, 502 no KDC answering. The Packages page's card **Kerberos accounts** makes the same calls ([docs/kerberos.md](../docs/kerberos.md)) |
| `PUT /api/v1/group/key` (body `{"key": "..."}`), `GET /api/v1/group/key` | the group's key, which the **console** makes and hands to each instance it joins (at each instance's join; the Servers page's **Join an instance to a runner group** hands it to an instance by its address, which must present a suite certificate of the group). The key is checked against the group's check value (the first key the group is given is its key; another is refused, 409) and kept in the instance's own encrypted store; the status says whether this instance holds it and whether the group has one, never the key (admin to give, viewer to read; audited as `runner.group.join`, never the key) An instance that holds the key sends it when it joins a console again, and the console keeps the key the group holds, so a console that lost its copy gets it back. When every copy is lost, `sudo dbdatakit runner group-key show` on an instance says whether it and the group hold a key, and `sudo dbdatakit runner group-key reset --yes`, run on a machine of the group, removes the group's check value and the logins encrypted with the lost key (audited as `group.key.reset`); the next join gives the group a new key, and the logins are sent again ([docs/configuration.md](../docs/configuration.md#the-group-keys)) |
| `GET /api/v1/tasks/<package>/<channel>/<task>/steps/<name>/payloads/<id>` | the file a completed step of that name kept as its streamed result (the payload the step row owns; 404 when it is not a result of that task's step of that name, is not complete or the retention removed it; viewer; plan 28c E06e: Sync reads a verification result's parquet this way) |
| `POST /api/v1/metadata/<channel>/<task>` with `{"package": ..., "slot": ..., "inputs": {...}, "on_behalf_of": ...}` | starts `discover`, `describe` or `facts` of the built-in package `dbdatakit-metadata` for the person named: it reads the database the channel binds to the package's slot, with the connection's read login when it has one, and keeps the answer in the step named after the task, keyed by the run id (202 with the run id). A console's call for a person, with the operator role; 400 without `on_behalf_of`, 403 for a client that is not a console, 404 for a slot the package does not declare in the channel, 409 for one the channel does not bind; a refusal is audited as `runner.metadata.read` ([docs/authoring-metadata.md](../docs/authoring-metadata.md#the-built-in-package-dbdatakit-metadata)) |
| `POST /api/v1/agents/<name>/evaluate` with `{"channel": ..., "on_behalf_of": ...}`, `GET /api/v1/agents/<name>/evaluations[?channel=&version=\|?run=]` | starts the task `evaluate` of the built-in package `dbdatakit-agents` for the agent in the channel (operator; 202 with the run id; 409 naming what the channel lacks when the agent is not active there or its model slot is not bound), and reads the kept evaluations, newest first (viewer). A refused start is audited as `runner.agent.evaluate` ([docs/agent-tools.md](../docs/agent-tools.md#evaluation-on-a-runner)) |
| `POST /api/v1/run-requests` with `{"id", "task": "<package>/<channel>/<task>", "inputs": {...}, "on_behalf_of": "..."}`, `GET /api/v1/run-requests/<id>` | a linked Gateway group asks for a run of a task and reads where it is: only a Gateway of a group the trust policy lets call the area `runs`, with its suite certificate and no token. The run is queued under the request's id, ahead of the scheduled runs, and a request sent again is the same run. 202 `{id, state: queued}`; 404 `unknown_task`; 409 `busy` while the task takes one run at a time and one is queued or running; 422 `not_requestable` for a task that changes table structure; 400 for an input that starts with `dbdatakit.` (a dry run or a recording is never asked for this way). The read answers `queued`, `running` or `finished` with the outcome, for the Gateway group that asked only ([docs/suite-trust.md](../docs/suite-trust.md#a-gateway-group-asks-its-runner-group-to-run-a-task)) |
| `POST /api/v1/tasks/<package>/<channel>/<task>/run` with an optional `{"inputs": {"name": "value"}}` | queues a run now, apart from the schedule (202 and the run id; 409 when one is queued or running already, unless the run gives a value to an input the task marks `wait_for_running`, which is queued behind it, and for the built-in package `dbdatakit-metadata`, which the route above starts). A task that creates, alters or drops tables (capability `ddl`) is queued only when the call carries the console's signed approval in the header `X-DbDataKit-Control-Approval`; without it the answer is 403 and the refusal is audited (see below). `{"dry_run": true}` asks for a dry run, which only a task that declares the capability `dry-run` takes; for any other task the answer is 400 naming it, the refusal is audited and nothing is queued ([Dry runs](#dry-runs)). A dry run of a `ddl` task that declares `dry-run` needs no approval. `{"record_http": true}` records what each HTTP slot sends and gets for the run's page, in any channel; in a production channel the 202 answer carries a `warning` that says what the recording holds, how long the Runner keeps it and where it can go ([Recordings of a run](../docs/integrations.md#recordings-of-a-run)). A caller cannot set an input whose name starts with `dbdatakit.` (the Runner's own words to the task): the answer is 400 |
| `POST /api/v1/webhooks/<package>/<channel>/<source>` with the body as is | delivers a webhook to the tasks with a webhook trigger for the source: a client with the operator or publisher role (the serving layer's call), or a sender with no token and `X-Signature: sha256=<hmac of the body>` under the trigger's `secret`. 202 with the inbox items; 401 for a signature that does not hold (the body is kept, flagged, and no run takes it); 404 when no task listens. Audited without the body |
| `POST /api/v1/tasks/<package>/<channel>/<task>/pause`, `.../resume` | stops the task from being queued on its schedule, and lets it be |
| `GET /api/v1/tasks/<package>/<channel>/<task>/schedule` | where the task's schedule stands (viewer): `handled_up_to`, `paused`, `paused_by`, `paused_at`, `running`, `queued`, the `version` served, and `recording_warning`, the warning a recorded run of the task carries (the same text as the run's `warning`), null for a task outside production. The task's panel shows it when **Record the HTTP requests and answers** is ticked ([Recordings of a run](../docs/integrations.md#recordings-of-a-run)) |
| `HEAD`, `PUT /api/v1/artifacts/<sha256>` | is the file stored (publisher or viewer); upload it, streamed, refused when its hash is not the name or it is over the size cap (`DBDATAKIT_RUNNER_MAX_ARTIFACT_BYTES`, 512 MiB by default) |
| `PUT /api/v1/definitions/integration/<name>` with `manifest`, `artifacts`, `channel`, `mode` (`stage`, the default, or `serve`), `expected_version`, `depends_on`, `note` | publish (publisher within its packages, or an administrator) |
| `POST /api/v1/definitions/integration/<name>/activate`, `/switch`, `/rollback`, `/retire` with `channel` and `expected_version` | the life cycle (administrator). A staged version is prepared by every runner and activates by itself when all live ones are ready and its progress migration loses nothing. A version published with `hold` (text saying what it waits for, with `mode: stage`) waits for an administrator's `activate` instead, and the package's `channels` show it as `held`; the `reason` given with that `activate` is kept in the record of the activation. `activate` with `confirm_losses: true` and the loss list echoed in `losses` activates one that would lose progress; with `anyway: true` (and a `reason`) one whose runners failed or have not reported (audited). An activation waits for the runs in flight (at most `DBDATAKIT_RUNNER_ACTIVATION_MAX_WAIT_SECONDS`, 600 by default; 202 with the busy tasks when that runs out), then migrates the progress, moves the version and rebuilds the schedule in one transaction; `rollback` puts the progress back |
| `PUT /api/v1/bindings/<channel>/integration/<name>` with `slots`, and `confirm`, `note` | binds the package's slots for a channel. A non-production channel bound to the connection production uses for the same slot is refused (409, `needsConfirmation`: scope, slot, channel, connection, effect) until `confirm` names each scope; the confirmation is written into the channel's binding in the group's `bindings.yaml` (`production_confirmed`, by slot, with who and when) and taken out when the binding moves (plan 27a IX17) |
| `GET /api/v1/connection-copies`, `PUT /api/v1/connection-copies/<name>` with `{"definition": "<connection yaml>"}`, `DELETE ...` | the connections the console hands this runner (plan 27a IX23, `docs/channel-bindings.md`): the definition with its secret **references**, never a value, kept in the runner's own `connection_copy` table with a version (the hash of the text, which the console compares with its own file), audited by name and version. The list says which package slots use each copy, whether a file of the runner's own `connections/` folder shadows it, and for **each reference whether it resolves on this runner** (administrator to put or delete, viewer to read). A slot bound to the name resolves from the copy (an `http` copy gives the sign-in method with the secrets resolved here) |
| `GET /api/v1/config/copy`, `PUT /api/v1/config/copy` with `commit`, `digest`, `basis`, `files` | the local copy of `connections/` (administrator; the console calls these as itself, they are not relayed for a person). `GET` gives the commit held, the digest of the files as they are, the changes since and the files. `PUT` replaces the folder with the files of its configuration folder as the console sent them: each file must load as a connection (422 naming it), `basis` must be the digest of the files now (409), then the files are written, the connection checks run again and `config.copy.apply` is audited. `PUT` with `{"problem": "..."}` and no files records why the console holds the runner back (a conflict, a secret's value); the read gives it as `problem` and the runner logs it until the next part. In a group the read also lists every runner's commit (`instances`) |
| `GET /api/v1/definitions/integration[/<name>]` | the versions, what each channel serves (active, previous, staged), bindings, the connection `slots` each channel's served and staged manifests declare, what each instance reports, and the latest events (viewer) |
| `GET /api/v1/settings`, `PUT /api/v1/settings/require_signatures`, `PUT /api/v1/settings/require_trial_run` | the publishing settings (the others are an administrator's) |

`tasks run|pause|resume` do the same from the command line, on the same state, and are audited the same way; what `tasks run` queues, a running server starts within a few seconds.

**Dry run, trial run, and production's connection in another channel (plan 27a IX16, IX17).**

* `tasks run <task> --dry-run` (or `{"dry_run": true}` on `POST .../run`) queues a **dry run** of a task that declares one ([Dry runs](#dry-runs)): the task reads what it reads, and nothing it keeps changes. The reserved input `dbdatakit.dry_run` carries the word to the task; `DbDataKit.Jobs` takes it out before the job's input is bound and gives the job `Run.DryRun`. The `DbDataKit.Jobs` library's parts behave: progress is not saved (`SaveProgressAsync` does nothing), the file ledger is not written, an inbox item is not taken, a refused record is listed instead of kept; `OutsideHttpOptions.DryRun` refuses a request that is not a read and lists it, and a `WriteGate` with `DryRun` runs no statement. What it would have done is in the run's log as "Dry run, would: ...", under a first line that says it is a dry run; the audit of `runner.task.run` says `dry_run`. A dry run does not start the tasks that follow it (`after` triggers set its end aside). **A job that writes through code of its own is not guarded**: the guarantee is for the `DbDataKit.Jobs` library's clients and landing helpers.
* `package require-trial-run on` (`PUT settings/require_trial_run`, an administrator's, audited as `runner.setting.set`) makes `activate` and `switch` on a production channel refuse a version that has had no **trial run**: a run of that version that succeeded in a channel that is not production, where the slots are bound to that channel's own connections, and was not a dry run. It is read from the run history; nothing else is kept.
* A task in a channel that is not production is refused the connection a production channel binds the same slot to (at the start of the run, so a hand-made binding is held to it too): the slot's connection would send or write on production's far side. A read-only connection is held to it too: the manifest does not say which slots send. The confirmation in the channel's binding allows it (`production_confirmed` of the group's `bindings.yaml`: the bind that was confirmed writes it, and so does `package allow-production-binding <package> <slot> <channel> --confirm`, for a slot bound in that channel; `--revoke` takes it out). A read slot the channel leaves unbound uses the binding of the production channel it reads from, with its read login only; a write slot unbound in the channel refuses the run, naming the slot ([docs/channel-bindings.md](../docs/channel-bindings.md#a-read-slot-reads-production-when-its-channel-leaves-it-unbound)).

## Dry runs

A task's manifest says whether its run honours a dry run, with the capability `dry-run`:

```yaml
tasks:
  - name: preflight
    capabilities: [dry-run]
```

The Runner queues a dry run only of a task that declares it. A task that does not would ignore the word `dbdatakit.dry_run` and run for real, writing what it writes. So the Runner refuses the dry run before anything is queued:

- `sudo dbdatakit runner tasks run sample/dev/drain --dry-run` exits 1 with: ``sample/dev/drain does not declare a dry run (`capabilities: [dry-run]` in its package's manifest): it would run for real and write what it writes. It was not started; run it without the dry run, or run a task that has one.``
- `POST /api/v1/tasks/sample/dev/drain/run` with `{"dry_run": true}` answers 400 with the same text.
- The refusal is audited as `runner.task.run`, outcome refused.
- A task the Runner does not have is answered as unknown (404 on the API), as without the dry run.

A `ddl` task's approval follows the same rule. A dry run of a `ddl` task that declares `dry-run` needs no approval. A `ddl` task that does not declare it gets no dry run at all: a dry run would run its statements unapproved, so only the console's approved run starts it.

These tasks of the built-in packages declare `dry-run`:

| Package | Tasks | What their dry run does |
| --- | --- | --- |
| A Build project's refresh package | `tests`, `status`, `compare`, `inspect`, `monitor`, `semantic_check`, `key_map_show`, `check`, `preflight` | says what it would read and reads nothing |
| A Build project's operations package | `deploy_plan` (reads only), `apply_plan`, `ack`, `sample_data`, `seeds`, `init`, `publish`, `key_map_repair` | a deploy plan says what it would read; the command's own dry run: `--dry-run` for an apply; sample data, `init` and a key map repair without `--apply`; an acknowledgement and a publish say what they would record; `seeds` counts its changes in a transaction it rolls back |
| A Sync replication set | `preflight`, `provision` | `preflight` says what it would read and reads nothing; `provision` plans with the read login and records the statements it would run |

These tasks do not declare it and are refused a dry run:

- A Build refresh plan's task and `catch-up` load the target and copy the tracking tables.
- A Sync drain loads the target.
- A Store model's `deploy` and `contract` change tables. Their own inputs give a preview: `deploy` with `dry_run=true` (the default) and `contract` without `approve`.
- The manifest `DbDataKit.Jobs` generates for a .NET integration does not declare it: `DbDataKit.Jobs` guards only the writes that go through its own parts.
- An executable that does not speak the runner protocol never sees the word.

## What a package can be

A **package** is a manifest (`package/1`, see `DbDataKit.Runner.Abstractions`) and its code, versioned and published per channel; the runner switches to a new version atomically and keeps the last good one. The runner starts two things: a **.NET assembly** through the task host (a compiled project, or a `.csx` script published compiled: the runner never compiles) and an **executable** (any language; it speaks the runner protocol, `DbDataKit.Runner.Protocol`, or only exits, and an executable inside a package names an interpreter). A **runtime package** (`runtime: true`) is an engine published once that definition packages name in `launch.runtime`; Sync's and Build's engines run this way (plan 28c). A notebook kind (a .NET notebook over a project, run headless) is not built.

## How the engines run on a Runner

Sync's engine, Build's engine and the Store's runtime are not plain assemblies, and the way they run on a Runner follows from that:

- **An engine is a runtime package; a replication set or a Build project is a definition package that names it** (`launch.runtime` and a version
  range; a Runner too old to know `launch.runtime` refuses the manifest naming the key). Upgrading an engine is one runtime package, not a new version
  of every replication set: content addressing makes a shared file free, but
  activating forty packages for one engine upgrade would be the cost. Both engines are built for `win-x64` and `linux-x64`; macOS is a development
  platform only.
- **No kind of their own.** Both are the `integration` kind, with a manifest the Workspace generates (a replication set: a drain per replication, named after it, and the tasks
  `provision`, `preflight`, `preview`, `try-strategy`, `discover`, `describe`, `library-validate` and `trial`; a Build project: a task per scheduled or manual refresh plan, and the operations tasks). A kind is added only when
  a validator the `integration` one cannot express appears; "replication" and "build plan" are labels a screen may show.
- **Each runtime package carries a program of its own, and the Runner starts it the way it starts its task host.** The Runner starts the program with
  no arguments and names the task, the endpoint and the run token in the environment. The program runs the job class that declares the task
  (`[RunnerTask("name")]`) through the shared library `DbDataKit.Runner.EngineHost`, and ends with the task host's exit codes. The programs are:

  | Runtime package | Program | Started as |
  | --- | --- | --- |
  | `dbdatabuild-runtime` | `dbdatabuild-runtime` (`DbDataBuild/src/DbDataBuild.Runtime`, the jobs in `DbDataKit.Build.Runner`) | `bin/dbdatabuild-runtime`, one self-contained file |
  | `dbdatasync-runtime` | `dbdatasync-runtime` (`DbDataSync/src/DbDataSync.TaskRunner`) | `dotnet {runtime}/bin/dbdatasync-runtime.dll` |
  | `dbdatastore-runtime` | `dbdatastore-runtime` (`DbDataStore/src/DbDataStore.Runtime`, the jobs in `DbDataKit.DataModel.Runner`) | `dotnet {runtime}/bin/dbdatastore-runtime.dll` |

  A task whose name no job class declares runs one job for Build and Sync: every refresh plan of a Build project (`connection-plan`) runs the
  refresh, and every replication of a set runs the drain. The Store's program refuses such a task with exit code 65. A program started with
  arguments refuses to run with exit code 64, as it does when the environment does not name a runner.

  A runtime package whose manifest starts its program with `--runner-task` or `--runner` was published for an older Runner, whose engines read the
  task from those arguments. The Runner refuses to install it (an error on `launch.args`) and says to publish it again from the current release.

  The Workspace writes a replication set's tasks into its package without loading Sync's engine: their names and inputs are the file
  `replication-set-tasks.yaml` of `DbDataKit.Sync.Packaging`, and the test `ReplicationSetTemplatesTests` fails when it differs from the job classes
  of `dbdatasync-runtime`. Build's tasks are constants of `DbDataKit.Build.Commands` (`BuildOperations`, `BuildViews`), which the Workspace already
  loads, and the test `BuildRuntimeTests` checks that each has its job.
- **The programs start as the `Executable` launch kind, not inside the Runner's task host:** Sync binds client libraries into the default load context
  on purpose (a separate load context would split `SqlConnection` types), and Build's program is one self-contained file with natives that unpack
  beside it.
- **The unit of a run is what ran in one process before:** one drain of one replication (its lanes and consumers stay inside the process) and one
  refresh plan. A continuous replication keeps its process alive between passes until the idle timeout, rather than a short process per tick, because
  starting one per tick is the churn the idle timeout exists to avoid.
- **Rows never go through the Runner.** The protocol carries claims, marks, positions, counts, outcomes and log lines; the engine talks source to
  target directly. A test counts the bytes of a 1,000,000-row replication across the socket and fails above a bound.
- **A package's files are read-only to the task.** An engine writes to the run's scratch folder and the Runner's data directory only; Build's
  single-file unpack folder (`DOTNET_BUNDLE_EXTRACT_BASE_DIR`) is set by the Runner's executor to `<data>/cache/runtimes/<runtime>@<version>`, shared
  by runs of one version and written once, because a single-file executable unpacks before any of its own code runs.
- **What cannot be packaged is a capability.** ODBC drivers are installed on the machine; the Runner probes the driver manager (`odbcinst -q -d`, or
  the Windows registry) and reports the drivers as read-only labels (`odbc:<driver>`) a task can require. A JDBC image and its jars are files of the
  replication set.
- **Credentials reach an engine as environment secrets resolved by the Runner for the run**, in the form the engine already reads
  (`DBDATAKIT_SECRET_...` for Sync, `DBDATAKIT_BUILD_<CONNECTION>_<READ|WRITE>` for Build); never in a package, an argument or a file. Sync's
  connections have a `read` and a `run` role (both one secret unless set apart; "Logins of a Sync replication set", below).
- **A durable queue only where a batch outlives a process:** bulk-load and reload segments. Ordinary passes are planned inside the drain as units with
  no durable row; a crashed reload is retried as an attempt chain that skips finished units. A reload asked for again by hand does not resume (units
  skip within an attempt chain only): a long reload sets more attempts, and "continue" starts a new run that resumes from the units already done.
- **Where Sync's state lives depends on the target's writer.** Where the writer can put a state row in the same transaction as the data (the SQL
  engines), the target holds the primary copy and the Runner's state follows; where it cannot (Flight SQL targets, drivers without transactions,
  DuckDB files), the state is the primary and the screens say why. A target never gets a state row that is not committed with its data.
- **Sync's state from before the Runner is not converted.** An old state file is refused at start, naming the file, and left untouched. Recovery is
  not a full reload: a replication replays changes from the earliest position the source still has (its log or change-tracking retention), and only a
  table whose position is gone is reloaded.
- **Retention:** Build's tracking streams that are like runs are kept 365 days, and its schema versions, migration log, block log and metadata documents
  never expire; Sync's run detail is kept 30 days with its run and its change checks 7.
- **Where a connection is used is a screen, not a search.** Every product reports its connections (name, kind, engine, host, database, the secret
  reference, never the value) and, for each, the processes that use it and the login role (`read`, `run`, `write`) each use needs; the console shows one
  table across its servers, answering "where is this connection used?" and "what does this task connect to?".
- **Deployment is lineage.** For each published definition the lineage graph records where it is deployed and on which version: package, channel,
  kind and name, the active and previous version, which Runners have it ready or active, who activated or rolled it back and when, and the runtime
  version it runs on. A run's record names the definition version it ran, so "which version produced this table" and "which tasks run version N" have
  answers.

## Logins of a Sync replication set

A replication set has a slot for each connection its enabled replications use, named after the connection (`ConnectionSlots.NameOf`:
lower case, every character other than a letter, a digit or `_` written as `_`, `c_` in front of a name that does not start with a letter, at most 64
characters; the connection `src-conn` has the slot `src_conn`).

A slot is either written to or only read (`access: read` in the manifest). The set writes to a connection when:

- a mapping of an enabled replication has it as a target;
- it is the source of a mapping whose reader writes to the source: SQL Server change tracking or CDC, the trigger
  audit reader (with `pruneAcknowledged`, the drain also deletes from the shadow table), the PostgreSQL logical slot reader (with `advanceSlot`,
  the drain also moves the slot), or a reader of a driver in the repository, which the set cannot tell and counts as writing;
- it is the source of a mapping with a hook that runs on the source (`connection: source`), set on the mapping, its replication or the
  target's connection.

Every other connection is only read: the source of a `Watermark`, `BatchReload` (`MsSqlBatchReload` on SQL Server), `KeyReconcile`,
`OracleFlashback` or `ScriptedQuery` reader with no source hook (`BuiltInReaderEffects.OnlyReads`). The access is the whole set's: a connection one replication writes to is written to in every task.

What a slot's access changes is a channel that does not bind it ([Channel bindings](../docs/channel-bindings.md#a-read-slot-reads-production-when-its-channel-leaves-it-unbound)):
a slot the set only reads uses production's binding with its read login, and a slot the set writes to must be bound, or the run is refused.
For example, the replication `orders` reads `crm` with `BatchReload` and writes `dw`. The channel `test` binds `dw` to `dw-test` and leaves
`crm` unbound: its tasks read production's `crm` and write `dw-test`. With the change tracking reader instead, `test` must bind `crm`.

Every task of the
set signs in with the login of the connection the channel binds to that slot; a slot the set only reads, left unbound, signs in with the read
login of production's binding. That connection may have any name. Its login is set on the Packages page (the group's
state keeps it) or stored in the Runner's own secret store by hand:

1. `<runner directory>/connections/<name>.yaml`, a `connection/1` file, with `auth: {mode: sql, user: <user>, password_secret: secret:<reference>}`.
2. The password in the Runner's own secret store: `sudo dbdatakit runner secret set <reference>`, run in the Runner's container
   ([docs/install.md](../docs/install.md)), which asks for the value. It is never in a file of the package or on a command line.
3. The slot bound to that connection in the channel (`PUT /api/v1/bindings/<channel>/integration/<name>`, or Sync's Runner screen).

The task asks the Runner for each slot it opens (`ResolveConnection`) and gets the address and the login in the Runner's answer; nothing of the
login is put in its environment. A login that is missing fails the run, naming the slot, the connection and the reference
([How a Sync set's tasks open their connections](#how-a-sync-sets-tasks-open-their-connections)).

## Running named mappings of a replication

A run of a replication's task can be limited to some of its mappings. Give it `run_all` and `mappings`, a JSON list of mapping names:

```json
POST /api/v1/tasks/sales/prod/erp-orders/run
{"inputs": {"run_all": "true", "mappings": "[\"orders\"]"}}
```

The run makes one pass of each named mapping, with the holds and the polling gate set aside, and ends. It moves the same positions as a scheduled
pass, and it leaves the queued work of the other mappings for the next run. A pass that starts an initial load runs the load's segments too.

- A run of the task is going: the new run waits in the queue and starts when that run ends. Each run asked for this way is queued. The Runner
  knows to queue it because the task's input `mappings` declares `wait_for_running: true` in the package manifest
  ([an input a run waits with](../Shared/src/DbDataKit.Runner.Abstractions/README.md)); any package can declare it on an input of its own.
- No `run_all`, or a name the replication does not have: the run fails, naming the mapping.
- A `Continuous` replication: its own run keeps the mappings current. While that run is up, the request is refused (409); otherwise the run fails,
  naming the mapping and the replication.
- A disabled replication: the run succeeds, runs no pass and logs a warning.

## A Sync trial run

A published replication set has the manual task `trial`: one replication run once, at most a given number of rows into each of its tables, through
the connections the run's channel binds. It is how a risky change to a replication is tried in a test channel before the version is promoted, and it
is the trial run that `require_trial_run` asks for when it succeeds in a channel that is not production ([What is served](#what-is-served)).

Its inputs are `replication`, `rows` (1 to 100,000), `mapping` (one mapping, or empty for every mapping of the replication) and `repo_dir`. For each
mapping it runs one bulk-load pass of the whole table with the mapping's own load reader, cache and writer, and the pass stops reading once it has
`rows` rows. It keeps no position: it reads no watermark, writes none, asks for no initial load and holds nothing, so the replication's drain, in this
channel or any other, carries on from where it was. Each pass is recorded as the step `pass-record`, as a drain records its passes; the step `trial`
holds the replication, the limit and each mapping's rows. A mapping that fails fails the run, after the other mappings ran. A replication may not be named `trial`.

The Runs tab of a Sync project in the Workspace has **Try** on each replication's line, with the rows and the mapping. In a production channel the
trial runs too. The line then shows a warning beside **Try** that the trial writes into the tables the channel binds, and **Try** starts the run with
no further step. A mapping whose load writer reloads (`DeleteInsert`, the default) replaces the target table's rows with the rows the trial reads.

What the channel of a trial needs, for each connection of the replication:

- The set writes to it ([Logins of a Sync replication set](#logins-of-a-sync-replication-set)): the channel binds it.
- The set only reads it, and the trial is to read its own data: the channel binds it to a connection of its own.
- The set only reads it, and the trial is to read production's data: leave it unbound in the channel. The run reads production's connection with
  the read login, and a warning names the slot, the connection and the production channel. It shows in the task's panel on the Runner, above its run
  button, and on the Workspace's Runs tab beside **Try**, before the run; the run call's answer carries it, and both screens show it once the run is queued.
  The other Workspace screens that run a task of the set show it too ([Channel bindings](../docs/channel-bindings.md#a-read-slot-reads-production-when-its-channel-leaves-it-unbound)).

A slot the channel binds to the connection production's channel binds, rather than leaving it unbound, runs only after an administrator confirms
that binding (`package allow-production-binding`, [Channel bindings](../docs/channel-bindings.md)).

For example, Ana changed the mapping `lines` of the replication `orders`, which reads `crm` with `BatchReload`, and published the set to the channel
`test`, which binds the target's slot to `dw-test` and leaves the source's slot unbound. The trial reads production's `crm`. She enters 50 and presses **Try**: `dw_test.dbo.lines` holds 50 rows, the run shows `lines: BulkLoad Succeeded, 50 read, 50 written`,
and the drain of `orders` in `prod` is where it was.

### How a Sync set's tasks open their connections

Every task of a replication set opens each connection it uses through the connection's slot, with `ResolveConnection`, as the channel binds it.
Which connections each task opens:

- `drain` and `provision`: every connection the replication's mappings read or write.
- `trial`: the connections of the mappings it tries.
- `preflight`: the connections of the mappings of the replication it checks, or of every enabled replication of the set.
- `preview` and `try-strategy`: the connections of the mapping, the draft's mapping when the run is given its text.
- `discover`, `describe` and `library-validate`: the one connection their input names.

The Runner's answer carries the bound connection, whatever that connection is named: its definition as the Runner keeps it (secret references
only) and its login, which comes only from that answer. The engine reads the definition with the bound connection in place of the connection its
file names: the bound connection's engine, address, timeouts and properties (over the file's own properties), and its `tls` section when it writes
one; a bound connection in Sync's own form says TLS in its properties, which are read as the file's are. The file adds only what is Sync's own: the
driver, scripts, hooks, segment order and test query. A timeout the bound connection leaves out is Sync's default (30 seconds to connect, 30 minutes
for a command), not the shorter one of a query. The shared providers (`DbDataKit.Connections.*`) compose the connection string and make the
connection, as they do for every Sync connection, and the engine keeps the password in the process's memory for the run. A table is always in its connection's
database, so a channel that binds a connection to `dw_test` moves every table of that connection to `dw_test`, and no mapping can name its way back to
`dw`. A connection bound by a `connection_string` is in the database the string names.

A slot bound to a connection of another engine, one with no host and no connection string, or one that signs in any other way than a user and password, integrated sign-in or none (a token, for example) fails the run,
naming the connection, the slot and the bound connection. A connection that no enabled replication uses has no slot, so `discover`, `describe` and
`library-validate` fail on it, naming the slot.

A source read through the ODBC proxy (an `odbc` connection with an `odbc_proxy` section, [The ODBC proxy](../docs/odbc-proxy.md)) is opened by the
Runner, not by the task: the proxy holds the source's address and login, and the Runner reads it with its own suite certificate. The task asks for
the slot as a database connection and reads it through that, in ANSI SQL, a whole table at a time (the `BatchReload` reader); the source's tables
and columns are the proxy's catalog. Such a connection is only a source: no writer, staging or provisioning is offered on it. In a Sync project the
connection's file is `engine: odbc`, `access: readonly` and the `odbc_proxy` section, with no address or login; outside a Runner task (a command
line, a test in the Workspace) it cannot be opened, and opening it fails naming the connection. For example, a replication that reads `sales` from
an Access database on `winsrv01` binds its `legacy` slot to the connection `sales-access`, whose `odbc_proxy` names `winsrv01` and the source
`sales`; the drain asks the Runner for `legacy` and reads `sales` through the proxy.

### How a Build project's tasks open a source behind the ODBC proxy

A Build task opens a source behind the ODBC proxy the same way: the project's connection file is `engine: odbc`, `access: readonly` and the
`odbc_proxy` section, the Runner writes no `DBDATAKIT_BUILD_<SLOT>_READ` for the slot (it has no login to write), and the task asks the Runner for
the slot as a database connection. It reads the source's rows through that connection, with parameters written `@name`, and its tables, columns and
primary keys from the proxy's catalog, which has no foreign keys or indexes. A channel that binds the slot to a connection with a login of its own
(a copy of the source to try the project on) is read with that login, as any slot is.

For example, a project has `connections/sales.yaml` with `odbc_proxy: { proxy: winsrv01, source: sales }` and a mapped model `src.orders` on it.
The task that inspects `sales` asks the Runner for `sales` and reads through `winsrv01`. Outside a Runner task, `project model update` says the
connection is read through the ODBC proxy, so it is opened only in a Runner task, and updates what the other connections give.

### A Build login from a connection with a user and a password

Build reads each login of a slot as a whole connection string, from `DBDATAKIT_BUILD_<SLOT>_READ` and `DBDATAKIT_BUILD_<SLOT>_WRITE` in the
task's environment. The Runner writes those variables from the login of the connection the channel binds the slot to:

- The login is a whole string (`connection_string_secret`): the variable is that string.
- The login is a user and a password (`user` and `password_secret`, as a Sync project's connections have them): the Runner writes the connection
  string with the shared composer of the connection's engine, from the connection's address, `tls:`, timeouts and `properties:`, with the user and
  the password last. Build then applies its own connection file's `tls:` over it, as for any login.
- The login is a token (`token_secret`): the variable is the token.

The Runner writes a user-and-password login for SQL Server, PostgreSQL, MySQL, MariaDB and Oracle connections. For another engine the run is
refused before its process starts, naming the slot, the connection and the engine: keep that connection's login as a whole string. The string is
in the task's environment only, never in its arguments, and the run's log masks it.

For example, a Sync project's target `tgt` has `address: { host: db1, port: 5432, database: dw }` and `auth: { user: loader, password_secret:
secret:dbdatakit:sync:connection:tgt }`. A Build package's slot `warehouse` bound to `tgt` gets
`DBDATAKIT_BUILD_WAREHOUSE_READ=Host=db1;Port=5432;Database=dw;...;Username=loader;Password=...`, so the Build project reads the tables the
replication writes with the same connection, and the deploy's preflight finds both slots bound to `tgt`.

`library-validate` writes a scratch table into the connection its input names. In a channel that leaves a read slot unbound, the run has only
production's read login for it, so the validation fails unless that login may create tables: bind the slot in the channel to validate against it.

## The security posture

Administrators decide how loose a Runner group is. The suite does not refuse a setup because it could be a security concern: it makes each choice
explicit, and each loosened default is written where the thing it loosens is set, with who chose it and when. Any runner can run any task. An
administrator may label runners and route packages by label (`requires`). The runner reports what its machine can enforce and reach (`os`,
`network`, `memory_limit`, `cpu_limit`) and does not enforce a network policy of its own beyond the group's outbound list.

What a task runs with, and where each choice is made:

- **Where it runs.** A task of author code written for hosted connections runs in a container of the sandbox launcher, a new container for each
  run. Any other version of author code runs in a process of its own only in a channel where an administrator allowed that version
  (`run_without_sandbox` in the channel's binding of the package, [Author code and the sandbox](#author-code-and-the-sandbox)). Allowing version 4 in
  `test` does not allow version 5, or version 4 in `prod`.
- **Which account it runs as.** In the sandbox, the process runs as the launcher's sandbox account (`sandbox_uid`, 65534 by default), which has no
  rights on the machine ([docs/sandbox.md](../docs/sandbox.md)). The account a task reaches a database or a service with is the connection's own
  login, chosen when the task's slot is bound to a connection in the channel. A connection that signs in with a Kerberos account gives the task a
  ticket of that one account, and never its keytab ([docs/kerberos.md](../docs/kerberos.md#the-ticket-of-a-task)).
- **Which code it runs.** The Runner runs only the files of a published version, checked against their hashes when they are cached. It never
  compiles or rebuilds a package: a package is built and tested before it is published (`package build`, `package test`, or a Workspace project).
- **How long and how much.** The group's `limits` in `runner.yaml` set the default and the ceiling of time, memory and CPU, and a package's own
  ceiling ([The limits of a task](#the-limits-of-a-task)).
- **Which connection it writes to.** A non-production channel bound to the connection production uses needs an administrator's confirmation,
  written as `production_confirmed` in that binding ([docs/channel-bindings.md](../docs/channel-bindings.md)).

A runner's own write logins are expected: Build's write login on a runner is no more exposed than DbDataStore's data write login, which already
lives outside its server.

## The limits of a task

A task's manifest asks for its limits (`limits: { timeout: 30m, memory_mb: 512, cpu: 1 }`). The Runner gives it the lower of its ask and the group's
ceiling, and the group's default for a limit it does not ask for. The `limits` section of the group's `runner.yaml` sets both:

```yaml
limits:
  default: { timeout: 1h, memory_mb: 2048 }
  ceiling: { timeout: 4h, memory_mb: 4096, cpu: 2 }
  packages:
    nightly-load: { memory_mb: 8192 }
```

| Part | What it sets | Absent |
| --- | --- | --- |
| `default` | the limit of a task that does not ask for one | one hour, 2048 MiB, no CPU limit |
| `ceiling` | the most a task gets, whatever it asks | the default |
| `packages.<package>` | the most a task of that package gets, in place of `ceiling` | `ceiling` |

Each part takes `timeout` (a length of time: `90m`, `4h`, `1d`), `memory_mb` (MiB) and `cpu` (cores). With the file above, a task of `orders`
that asks for 8192 MiB runs with 4096, and a task of `nightly-load` that asks for 8192 MiB runs with 8192. A task that asks for nothing runs with
one hour and 2048 MiB. With no `limits` section at all, the default is also the ceiling: a task gets more than one hour and 2048 MiB only
after an administrator raises the ceiling in `runner.yaml`, for the group or for its package, where the change is reviewed with the rest of the
group's settings.

When an ask is lowered, the run's log has a warning that names the setting to raise:

```
The task's memory limit in MiB of 8192 is over the group's ceiling of 4096 (limits.ceiling.memory_mb in runner.yaml, or limits.packages.orders.memory_mb for this package alone), so the task runs with 4096.
```

A task in the sandbox is then held to the launcher's own ceilings (`limits:` of its settings file, [docs/sandbox.md](../docs/sandbox.md#the-settings-file)),
which are the machine's hard limits; the log says so in the same way when one of them lowers a limit again. The Runner reads the section at the
start of each run, so a change applies to the next run. A default over its ceiling is refused, naming both settings, so a task that asks for
nothing never gets more than one that asks. An administrator changes the section on the Publishing card of the Runner's Packages page (**Limits of
the tasks**), with `PUT /api/v1/settings/limits`, or with the agent tool `setting_set` (`setting: limits`, the packages as a list of entries
that each name their `package`). Each replaces the whole section:

```json
{"value": {"default": {"timeout": "1h"}, "ceiling": {"memory_mb": 4096}, "packages": {"nightly-load": {"memory_mb": 8192}}}}
```

## Author code and the sandbox

The Runner runs a task of author code in a container of the sandbox launcher when the task declares the capability `hosted-connections`
([docs/integrations.md](../docs/integrations.md#how-a-package-runs), [docs/sandbox.md](../docs/sandbox.md)). The task host runs inside the
container from the launcher's `shared/runner/taskhost/<hash>`, and the package from `shared/runner/packages/<hash>`; each is shared once under
the hash of its files. The container reaches the Runner through the socket `runner.sock` in its run folder, which the Runner passes on to its
own socket. The task is given the endpoint, its run token, its task name and its folders, and no login.

Any other task of author code runs only when an administrator allowed its version in the channel it runs in: `PUT /api/v1/run-without-sandbox`
with `{"package": "supplier-orders", "channel": "test", "version": 4, "confirm": true}`, or **Allow unsandboxed in test** on the package's Versions
on the Packages screen. The allowance is a field of that channel's binding of the package in the group's `bindings.yaml` (`run_without_sandbox`, by
version, with who and when), so allowing version 4 in `test` does not allow it in `prod`. `"revoke": true` in place of `confirm` takes it back.
A run of such a version, and a run without a sandbox at
`sandbox.missing: allow`, is written to the audit as `runner.run.unsandboxed`; an allowance as `runner.package.unsandboxed.allow`; an open HTTP connection (`hosts.extra: ["*"]`) handed to such a run as `runner.run.open_connection`, once per slot and run.

Each run records how it ran (`isolation` and `isolation_note` of `GET /api/v1/runs`): `suite`, `sandboxed` or `unsandboxed`. Each version in
`GET /api/v1/definitions/integration/<name>` has `isolation.runs_as`: `suite`, `sandboxed`, `unsandboxed` (allowed in every channel that serves
or stages it) or `waiting`, with `allowed_in` (each channel with who allowed it and when) and `waiting_channels` (the channels that serve or stage it
without an allowance); the package list names the waiting versions (`waiting_versions`).

The `sandbox:` section of `server.yaml` says where the launcher is and what happens when it does not answer ([docs/sandbox.md](../docs/sandbox.md#the-services-settings)).
On Windows the Runner runs in the VM keeper's Linux VM ([docs/vm-keeper.md](../docs/vm-keeper.md)), so its tasks run there exactly as on Linux.

## The group's settings

A Runner group's settings are in one file, `runner.yaml`, in the Runner's configuration folder in the console's configuration repository. The console's repository keeps it in
`servers/<instance id>/runner.yaml`, beside the Runner's `connections/` folder, and sends it to the Runner with them
([The servers' configuration](../DbDataKit/README.md#the-servers-configuration)). Each instance keeps it in its copy, in its volume, and reads it from
there, so it applies the settings while the console is down. Nothing of it is read from the state database.

```yaml
schema: runner/2
channels: [prod, test, dev]
outbound: ["https://gateway.internal:8443", "tcp://sql01.internal:1433"]
require_signatures: true
require_trial_run: true
limits:
  ceiling: { timeout: 4h, memory_mb: 4096 }
labels:
  build-01: [gpu, site:oslo]
logs:
  level: warning
  keep_days: 30
```

| Setting | What it does | Absent |
| --- | --- | --- |
| `channels` | the channels the Runner schedules tasks for, each a channel of the install's channels list (`lifecycles/default.yaml` beside it, [docs/publishing.md](../docs/publishing.md#the-lifecycle)); read when the Runner starts, so a change applies at its next start | every channel of the list |
| `outbound` | the group's outbound list ([Where the Runner connects](#where-the-runner-connects)) | the Runner connects anywhere |
| `require_signatures` | a version that is not signed by a key the group trusts is refused ([Publishing packages](#publishing-packages)) | `false` |
| `require_trial_run` | `activate` and `switch` on a production channel need a trial run of the version first ([What is served](#what-is-served)) | `false` |
| `limits` | the default and the ceiling of the tasks' time, memory and CPU ([The limits of a task](#the-limits-of-a-task)) | one hour and 2048 MiB, which are also the ceiling |
| `labels` | the labels an administrator gives the runners of each machine, by machine name ([Groups, labels and routing](#groups-labels-and-routing)); each runner reads its machine's at its start and at each heartbeat | no label but the ones a runner reports |
| `logs` | the level each instance writes its log at and the days it keeps it ([docs/error-handling.md](../docs/error-handling.md#the-log-a-service-keeps)); set on the console's Logs page under Keep, and read again each time the folder arrives, without a restart | `information` and 14 days |

A person changes a setting in one of three places:

- In the console's repository: the console commits the change and sends the file to the Runner, which checks it and puts it in place.
- On the Runner, through the console's screens or the Runner's API: the Runner writes the file, keeps its comments, and records the change in the
  person's name. The console commits it at its next pass, so the history shows `runners-eu: Require signed versions` by Ana. The Publishing card of
  the Runner's Packages page has a control for each setting (the outbound list is the card beside it), and `PUT /api/v1/settings/<setting>` is the
  same for `require_signatures`, `require_trial_run` (`{"value": true}`), `channels` (`{"value": ["prod", "test", "dev"]}`) and `limits`, for an
  administrator.
- At the Runner's command line (`outbound set`, `package require-signatures on`): the same, in the name of the person at the machine.

A file that does not read stops the Runner at start and fails each read of a setting, naming the file and the line. Three examples: a line
`require_signatures: yes` (a flag is `true` or `false`), a key `runner/2` does not have, and a channel that is not on the install's channels list. A file that
still says `schema: runner/1` is refused, naming the file: change its first line to `schema: runner/2`. The console's copy
of a file like that is refused by the Runner when it is sent, with the same message, and the Runner keeps the file it had.

The Runner reads the channels from `runner.yaml` only: it has no flag or variable for them, and reads none of these settings from its state database.

The group's name is not one of these settings: it says which state database rows are the instance's, so the Runner reads it before its copy
exists ([The group](#the-group)).

## Where the Runner connects

A Runner group has one outbound list: the places the Runner server's own process may connect to. The list is the `outbound` setting of the group's `runner.yaml`, so every instance of the group checks the same list. An administrator edits it in the console, on the Runner's Packages page (the card **Outbound list**), or with a command for a scripted install:

```
dbdatakit-runner outbound set https://gateway.internal:8443 tcp://sql01.internal:1433
dbdatakit-runner outbound show
dbdatakit-runner outbound set --none      # only the destinations the service adds itself
dbdatakit-runner outbound clear           # no list: the server connects anywhere
```

- The group has no list: the server connects anywhere.
- The list is empty: the server connects only to the destinations it adds itself.
- The list names destinations: the server connects only to them and to the destinations it adds itself. A call to any other address fails before it connects. The server logs a warning and writes an entry to its audit with the verb `outbound.refused`, the host and port as the target, and the operation in the detail (for example `gateway.notify`). The entry never holds the address's path, query or login.
- An entry that is not valid is refused with a message naming it, and nothing is stored.
- The group is linked with a Gateway group and has a list: the console adds each instance of the Gateway group to it as `https://host:port`, unless the list already allows that address in another form (`tcp://`, a wildcard). When an instance of the Gateway group is forgotten, or the groups are unlinked, the console takes out the entries in that form; an entry the administrator wrote in another form stays. Example: the list `["tcp://sql01.internal:1433"]` becomes `["tcp://sql01.internal:1433", "https://gw-a.example.com:7822", "https://gw-b.example.com:7822"]` while the Gateway group `edge` runs on `gw-a` and `gw-b`. The host's egress sidecar takes the same list, so the notices pass there too.

A change is used at once by the instance that saved it. Each instance reads the group's list again every 10 seconds, so it uses a list the console sends within that time. `outbound_refresh_seconds` in `server.yaml` changes the interval: a whole number of seconds from 1 to 3600 (`outbound_refresh_seconds: 30`). Any other value stops the start and names the file and the line.

A `runner.yaml` with no `outbound` line has no list; `outbound: []` is an empty list. Each change made on the Runner is audited as `outbound.set`, by the person on the screen or, for the command, the person at the machine. The full form of an entry is in [`DbDataKit.Outbound`](../Shared/src/DbDataKit.Outbound/README.md).

The list is not read from `server.yaml`. A `server.yaml` that still has an `outbound:` line stops the start, and the message says where the list is edited now; remove the line after setting the list in `runner.yaml` or with `outbound set`.

The list covers these connections of the server's own process:

- the join to a console (`console.join`);
- the telemetry export (`telemetry.export`);
- the data changes the server tells its linked Gateways (`gateway.notify`);
- the connection a binding test opens (`connection.test`).

Before a binding test opens a connection, the Runner works out where it goes:

- The connection has an `address:` with a host: that host and port (the engine's usual port when none is given).
- The connection is a whole connection string (a secret, or a string in the connection's file): the engine's own provider reads the host and port from it. SQL Server, PostgreSQL, MySQL, MariaDB and Oracle can be read; an Oracle TNS alias and a SQL Server named pipe name no address.
- The connection has both: the two must be the same. When the secret names another address than the one stored with the connection, the test is refused, the message names both addresses, and the audit entry `outbound.refused` holds the secret's address as the target and the stored one as `stored`.
- The address cannot be read and the group has a list: the test is refused, because the Runner cannot check where the connection goes.

Example: the connection `erp` stores `address: { host: sql01.internal, port: 5432 }`, and its secret now says `Host=sql09.internal`. The binding test answers that the secret names `sql09.internal:5432` and the connection was saved with `sql01.internal:5432`.

Each instance adds the destinations it needs for its own work to its own checks, so they need no entry:

- the console it joined;
- the telemetry endpoint of the `telemetry:` section, when telemetry is on.

They come from that instance's settings, are never stored in the list, and the card shows them labelled "added by the service".

The tasks run in processes of their own, and the list does not limit them.

The Runner checks its connections (the files of its `connections` folder and the copies the console handed over) against the list:

- **When a copy arrives.** A copy whose address the list leaves out is refused with a message naming the address (400 on `PUT /api/v1/connection-copies/<name>`), and nothing is kept. A console cannot widen the list by sending a connection.
- **When the server starts, and after every change of the list.** A connection the list leaves out is flagged on the card, listed in the problems of `GET /api/v1/status` and written to the audit as `outbound.connection.check`. A connection that stores no host and port while the group has a list is flagged the same way, because the Runner cannot check it before it connects; it is refused only when it connects and its connection string names no address the Runner can read. At this check the Runner also reads each connection's secret string and compares it with the stored address: a secret that names another host or port is flagged the same way, naming both addresses, whatever the list says.
- **Before a list is saved.** The card shows the connections the new list would cut off and saves it only when the administrator confirms. `POST /api/v1/outbound/check` names them, and `PUT` answers 409 with them unless the body has `"confirm": true`. `outbound set` names them and changes nothing unless `--yes` is given.
- **When a binding test connects**, as described above.

Example: the group's list has `tcp://sql01.internal:1433` and the connection `erp` is on `sql01.internal`. Ana removes the entry on the card; the card says that `erp` would be cut off. She confirms, and `erp` is then flagged on the card and in the Runner's problems until its address is listed again.

`GET /api/v1/outbound` (viewer) shows the group's list, the destinations this instance added and the connections the list leaves out. `PUT /api/v1/outbound` (administrator) with `{"entries": ["https://gateway.internal:8443"]}` stores the list; `{"entries": null}` removes it.

## Hosted connections

A task whose slot is typed as a connection API reaches the slot through the Runner. The Runner holds the login, and checks, traces and audits
every call ([docs/integrations.md](../docs/integrations.md#hosted-connections)). The `connections:` section of `server.yaml` sets how much the
audit keeps and how many handles one run may hold:

```yaml
connections:
  audit: all              # or refusals
  max_connections: 16
  max_data_handles: 64
  allow_any_host: false
```

- `audit: all`, the default: the audit has an entry for every call (`connection.open`, `connection.http.page`, `connection.files.write`, ...).
  Keep it when you need to say what each run read and wrote.
- `audit: refusals`: the audit has the opening of each connection, every refusal and every failure. A call that succeeds is a span of the trace
  and a line of the log only. Choose it when jobs make many calls, such as a job that pages through a supplier's API 2,000 times an hour, and
  the audit grows faster than you want to keep it.
- `max_connections`, 16 by default: how many connections one run may hold open at once.
- `max_data_handles`, 64 by default: how many files and query results one run may hold open at once.
- `allow_any_host`, `false` by default: whether the Runner opens an HTTP connection whose `hosts.extra` is `["*"]`, which reaches any host.
  Set it to `true` only when a job has to follow addresses no one can list in advance. With `false`, the Runner refuses to open such a connection
  with the code `any-host-not-allowed` ([docs/integrations.md](../docs/integrations.md#which-hosts-an-http-connection-may-reach)).

A call that would open one handle more than its limit is refused in the task with the code `handle-limit`. Each limit is a whole number from 1
to 4096. A file without the section, or a key left out, takes the default. The Runner reads the section when it starts. A key the section does
not take, or a value it does not take, stops the start, and the message names the file, the key and the line:

```
/var/lib/dbdatakit/runner/server.yaml: `connections.max_connections` (line 3) is a whole number from 1 to 4096, like `max_connections: 16`.
```

A statement on a read-only database binding is parsed with polyglot-sql before it is sent ([docs/integrations.md](../docs/integrations.md#hosted-connections)).
The Runner's package carries the library beside the program: `runtimes/linux-x64/native/libpolyglot_sql_ffi.so`. When the library does not load, the Runner writes a warning to its log when it starts, and it
checks a statement on a read-only binding by its words only. A build from source carries the library when `scripts/fetch-polyglot.sh`
ran before the build.

## Tasks that change table structure

A task that creates, alters or drops tables declares the capability `ddl` in its manifest (`capabilities: [ddl]`). It has no schedule and no trigger except `manual`; the manifest is refused otherwise.

The Runner starts such a task only on a request the console signed after a person approved the exact statements:

- **From the console.** The person reads the statements and approves them, on the console's screen (`POST /api/runner-runs/<server>/<package>/<channel>/<task>` with `{"approved": true, "statements": "<the exact text>", "inputs": {...}}`) or in their inbox when their agent asked for the run. Either way the console runs the Runner's operation `task run` as the person, with the statements in its input. It signs an approval for that task, version, inputs and statements with its own key (the one that signs its management tokens) and sends it in the header `X-DbDataKit-Control-Approval` of the call (`POST /api/v1/operations/task/run`). The Runner checks the signature against the console's key, which the trust policy carries, checks that the statements in the input are the ones signed, and queues the run. The approval is good for two minutes and for one run. The Runner gives the task the SHA-256 of the approved statements as the reserved input `dbdatakit.approved_statements`; the task compares it with what it is about to run and fails without changing anything when they differ.
- **From anywhere else.** The Runner's own screens show the task without a run button. `tasks run` on the command line, the run route (`POST /api/v1/tasks/.../run`, even with an approval), the operation `task run` without the console's signature and another service that signs nothing get a refusal (403 on the API), and the refusal is audited as `runner.task.run`.
- **A dry run** of a task that also declares the capability `dry-run` writes nothing, so it needs no approval. `tasks run --dry-run` and `"dry_run": true` on the API read what the task would do. A `ddl` task without `dry-run` is refused a dry run ([Dry runs](#dry-runs)).

The audit entry of an approved run names the person who approved (`approved_by`) and the SHA-256 of the statements they approved (`statements_sha256`), never the statements or the input values. An approval for other inputs, another task or another version, one signed by a key the Runner does not know, and one used before are refused.

Example: an author approves the plan of an `apply_plan` task in the console. The console signs the request and the Runner queues the run. Pressing Run now on the Runner's task page is not possible, and `sudo dbdatakit runner tasks run orders-ops/prod/apply_plan` answers that the task starts only from the console.

## What an operator answers

What `DbDataKit.Jobs` leaves to a person is answered on the runner's task screens and over the API, as an operator, every act audited under the person's name (`RunnerControl`):

- **Steps in doubt.** `GET /api/v1/tasks/{package}/{channel}/{task}/in-doubt` lists the steps an earlier attempt began and never finished. `POST .../steps/{name}/resolve` with `{"chain", "key", "happened", "result", "retry"}` says whether the step happened (and its result as JSON, which the next attempt reuses) or not (the next attempt runs it), and with `retry` queues a run of the task to go on (`runner.step.resolve`; 409 when the step is not waiting).
- **Dead letters.** `GET .../dead-letters[?status=open|replayed|discarded]` lists the records an outside system refused. `POST .../dead-letters/{id}/replay` makes the body an inbox item of the same task (the letter's id is the item's id, so replaying twice is one item) and queues a run to take it (`runner.deadletter.replay`); `POST .../dead-letters/{id}/discard` gives it up (`runner.deadletter.discard`).
- **Checkpoints.** `GET .../checkpoints`, `.../checkpoints/{name}/history` and `POST .../checkpoints/{name}/rewind` (`runner.checkpoint.rewind`).
- **The answer of a run.** `GET /api/v1/runs/{id}/answer?on_behalf_of=<person>` hands a console the answer a task gave the Runner (the rows of a Sync preview, a strategy's candidates), once, for the person the run was started for and through the console that started it; any other caller is refused with 403. The answer is kept in the memory of the instance that ran the task for 10 minutes at most and never written to the state, the log or the audit (`docs/authoring-metadata.md`, "Rows and trials are answered, never kept"). The answer is `done` with `answer`, `running` (202), `failed` (422) or `gone` (410).
- **HTTP recordings of a run.** The operations `run recordings` and `run recording` read them, and the routes call those operations. `GET /api/v1/runs/{id}/http-recordings` lists the slots a recorded run kept (slot, connection, entries, size, why recording stopped early), for a viewer. `GET /api/v1/runs/{id}/http-recordings/{slot}` answers the `http-recording/1` file itself, for an operator, because it holds what the API answered; the run's page reads it for the review a person reads before adding it to a draft; 404 when the run has none for the slot or the retention removed it ([Recordings of a run](../docs/integrations.md#recordings-of-a-run)).
- **Units of a run.** `GET /api/v1/runs/{id}/units` (the table: state, rows, duration, error, with the totals) and `/steps`, read from the attempt chain the run's work item carries; a run that a retry replaced (the item has a newer run id) answers 404.

## No runner in the console

The console embeds no copy of the engine (plan 35 I2): the host service runs a DbDataRunner beside it on one machine, every package runs on a Runner, and the console's own housekeeping (retention and a snapshot of its state) runs in the console's process on the shared `StateHousekeeping`, as this server's does in this process (`Shared/src/DbDataKit.State.Engines/README.md`, "Housekeeping"; the runs are recorded as `state-retention` and `state-backup` under the service `dbdatakit-runner`, apart from the tasks' runs).

## What the process does

At start it listens on the socket its tasks use, registers an instance in the `runner` module with what the machine can enforce, marks the runs a dead process left behind as interrupted, and starts the scheduler on the channels it serves. It renews its registration every 30 seconds (the lease is 90 seconds; both are settings). At stop (Ctrl+C, SIGTERM, the service manager's stop) it cancels the running tasks and gives them their grace period (30 seconds, then the process tree is killed), puts their work items back in the queue, marks the instance gone and closes the socket: no run is left running.

## Under the host service

The host service (`dbdatakit`, `docs/host-service.md`) runs the Runner in a Linux container of its own, as the container's own account, with its directory in the container's data volume, and joins it to the console. The Runner registers no service with Windows or systemd itself: the noun `service` stops with a message that names the host service. Run from a checkout, `dbdatakit-runner server run --repo <folder>` is the same server as a process (`scripts/dev-instance.sh`).

## Groups, labels and routing

Runners that share one SQL Server or PostgreSQL state database and one group name (the line `group:` of each one's `server.yaml`; default `main`; [The group](#the-group)) are a **group**: any runner takes any task. Every process has one row in the group's instances, renewed every 30 seconds. A row that stops being renewed lapses after the lease (90 seconds); the work items its runner held go to another runner then. A runner that comes back after its items were taken is told so in its log, cancels the local task and does not record its result: its late finish is refused. A crashed process's row is removed when the next process starts on that machine, or by retention.

### The group

A Runner reads its group from the line `group:` of the `server.yaml` in its directory, before it opens its state or joins the console. Without the
line it is in `main`. The name is 1 to 64 lowercase letters, digits, `-` or `_`, starting with a letter or digit; another form stops the start,
naming the file and the line.

```yaml
group: eu
```

Under the host service the host writes the line from the Runner's entry in `host.yaml` and refuses to start a Runner whose file says another
group ([docs/host-service.md](../docs/host-service.md#a-runners-group)). A Runner started by hand has the line written by its administrator, before
its first start: the group decides its state rows and its instance id, so a Runner never changes its group. `server run` has no flag for the
group. The local verbs (`label`, `lineage`, `outbound`, `group-key`) read the same line.

`GET /api/v1/instances` and the `instances` list of `GET /api/v1/status` show the live instances: id, host, version, labels (each with who set it), capabilities and how many items each is running.

A **label** is `name` or `name:value`. The runner reports what it finds as read-only labels (`network:outside`, `os:linux`, `memory_limit:enforced|watched`); an administrator gives others to a machine, in the `labels` section of the group's `runner.yaml` ([The group's settings](#the-groups-settings)), on the Tasks page or with `label add` (`--instance` with an id from `label list` or `this` for the live runner on this machine, or `--host` with the machine's name, which works with no runner running). Every runner on the machine has the machine's labels: the instance named has a change at once, the others at their next heartbeat, and a runner that restarts reads them again from the file. The state database keeps only a copy of them for each live instance, made again at each heartbeat, beside the labels the runner reports. A task lists the labels it needs in its manifest (`requires: [network:outside, gpu]`); a work item is claimed only by a runner that has every one. A task whose label no live runner has stays pending, and the `waiting_reason` of its entry in the status call (and `tasks list`) names the label; once a runner has the label it starts within a tick. A version whose required label no live runner has must not activate (`RoutingCheck.CanActivate`, used by staging in plan 30).

## Integrations with outside systems: what is built and what is not

An **integration** is a package of the kind `integration` (the kind every package here is published as): a manifest of tasks, schedules, triggers and the connection slots each needs, with ordinary code. The runner is the whole run-time side of plan 27's DbDataIntegration, and it is built and tested as described above. What the plan adds around it for talking to **systems that are not databases** is **not built**, and [planning/KNOWLEDGE.md](../planning/KNOWLEDGE.md) holds what is left:

| Built (with the tests in `DbDataRunner.Tests` and the `DbDataKit.Runner*` test projects) | Not built |
| --- | --- |
| The library a .NET job writes against (`DbDataKit.Jobs`: typed progress, steps and units, connection slots, cancellation, logs with secrets redacted) and its test harness (`DbDataKit.Jobs.Testing`, `RunSimulator`) | Clients as libraries: HTTP with sign-in and paging, SFTP and SCP, FTPS, SMB; readers and writers for CSV, JSON Lines, XML, fixed width, Excel, compressed and encrypted files |
| Checkpoints, a ledger of processed files, idempotency keys, a store for refused records, retries with back-off for temporary failures, concurrency limits per package and per connection | Connection kinds SFTP, SCP, FTPS, SMB, object storage, and OAuth 2 authorization code (the `http` kind with API key, basic, OAuth 2 client credentials and client certificates is built, IX01 and IX02, in `DbDataKit.Connections.Http`); a task's slots bind suite connections; the file trigger's seam (`IFileSource`) has a local folder as its only source |
| Triggers: schedule, after another run, webhook (signed, replays refused, into the inbox; the runner's end), file arrival (local folder), a DbDataStore change (the engine's half: a feed source, once per look), by hand | The serving layer's end of webhooks; the client of a Store's change feed; chained runs of Sync and Build (they move onto the runner later, plan 28 section 8) |
| Deployment lineage of packages, versions, channels, runners and runs | Lineage nodes for outside systems ("read from" and "wrote to" calls); landing helpers (staging tables through `DbDataKit.Transfer`, DbDataStore rows through its API, documents); change detection as a library; dry runs; project templates |
| Per-channel connection bindings, with production confirmations and the versions allowed to run without the sandbox in them | The rule that an outbound step in a non-production channel uses that channel's connection or is refused |

**[`docs/integrations.md`](../docs/integrations.md) is the one page for integrations** (what one is, the package kinds, the manifest, authoring, build and test, publish, and what is built per part). A csx integration (C# files with `#r "nuget:"` lines) is built and tested with `dbdatakit-runner package build` and `package test`, which need only the .NET runtime, not the SDK; a compiled .NET project needs the SDK. Both are authored in a workspace as an `integration` project (IX20, IX24), or built with `package build --out` and published from a folder with "Publish a package from files" on the Runner's Packages screen.

## What a task reports it read and wrote

A task says what it touched with the `DbDataKit.Jobs` library's `run.Lineage(reads, writes)`: plain strings, kept per task in the runner's state (`task_lineage` of the `runner` module: one row per task, direction and name, with the run that said it last; a rerun adds no row).

A row is kept as long as the run history: once no run has reported it for that age, the shared retention job removes it (hourly), and it leaves the lineage route. The age is the one of the run history (30 days, or what `state.retention` of `server.yaml` sets for the table `runs.run`, the module `runs` or every table); a figure for `runner.task_lineage` or for the module `runner` takes its place. Example: with `state.retention.tables: { runs.run: 7 }`, a task that last ran eight days ago has no runs and no outside systems in `lineage provenance`, and its next run records them again.

Two kinds of line have a meaning (plan 27a IX12, plan 24a UC13):

- `external://<kind>/<name>` (for example `external://http-api/crm`, `external://sftp/exports`): an outside system. `GET /api/v1/lineage` (and `sudo dbdatakit runner lineage graph`) lays a job node under the task's package and an outside-system node for each one, so `lineage provenance` of a table the task wrote shows the API upstream. A task whose systems would close a circle with another's is left out and named in `problems`.
- a dataset identity (`engine://server/database.schema.table`, what `LineageIdentity.Dataset` gives): when the run ends, the runner tells the Gateway groups it is linked with (`gateways` in the group's `runner.yaml`, one entry per instance of a group, which the console writes when it links the groups, by default at their first join; `docs/suite-trust.md`, "A Runner group and a Gateway group") that the dataset changed, at an instance of each group that answers, so a Gateway empties the cached answers that read it. The runner calls as itself, with its suite certificate, where the trust policy lets its group call the Gateway's `data` area; a failed delivery never changes the run; with no link nothing is sent.

Any other text is the task's own name for a table: it is kept and is not a node.

## Checks a task evaluates

A task that loads a dataset evaluates the dataset's data quality checks in its own process, after its loads, with the read login it already holds, and sends each result through the protocol (`QualityRecord`; the `DbDataKit.Jobs` library's `RunnerJob.Quality`,
an `IQualityResults` for `QualityRunService`). The runner records it in the group's `quality` module with the store's block rules (a failing `block` check blocks what reads the dataset), **under the run's own id whatever the task says**, and refuses
a result whose status, severity or `on_error` the module does not know. A Build `refresh` does this for the models whose loads ended `done`, and reads the blocks back (`QualityBlocks`) so that a model that reads a blocked one waits
(plan 23a FQ14). The results are served at `/api/v1/quality` (above). A package that declares the `check` task (plan 35 I3a; Build's refresh package does) evaluates them again on request, read only, with its own slots, and a block clears when they pass. The `checks:` of a Sync replication and of a Store model are not evaluated yet (plan 35, the I3 row).

## Alerts

A Runner tells people itself about failed runs of its tasks and a stale link to the console, by the rules and delivery channels the console gives it
([docs/alerts.md](../docs/alerts.md#what-a-runner-and-a-gateway-keep)). The channel's connection is a copy the console hands it, whose `vault:`
references the Runner reads itself. Its outbound list must allow the mail server or webhook.
