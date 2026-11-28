# CLI: the programs we ship and the commands they keep

## Goal

A person runs fewer programs. `dbdatabuild`, `dbdatasync` and `dbdatastore` are removed, and the programs that run the services
(`dbdatakit`, `dbdataworkspace`, `dbdatarunner` and `dbdatagateway` today) become fewer where that helps; how far, down to one, is the open design
"One program for every service, or one per service". Each keeps only the commands that run and configure its service. The Workspace and the Runner
call Build, Sync and the Store as libraries; what a person did with a command is an operation in the console or the Workspace (AGENTTOOLS).

Build was first written as a command line in a user's own git workspace; that has not been a goal since it joined the suite (owner, 2026-11-19).

## What exists today

- The Workspace starts our own programs and parses their JSON output (`ChildProgram` in `DbDataKit.Authoring.Server`): `BuildTool` (`dbdatabuild`:
  create a project from a template, `project show metadata` to check it, `project publish --to runner|gateway --out` to package it), `SyncTool`
  (`dbdatasync`) and the integration kind's `dbdatarunner`. `docs/architecture.md` ("How our code calls our code") already says new code does not
  do this; these calls are older.
- A Runner runs Build, Sync and Store tasks from runtime packages (`dbdatabuild-runtime`, `dbdatastore-runtime`, ...) that contain the program and a
  manifest. Build's Runner jobs (`RefreshJob`, `OperationJobs`, `ProjectPublish`) live in the `DbDataBuild.Cli` project.
- The three programs also have commands a person runs on a project folder (Build's `project sample`, `project seed`, `connection seed`, its tests and
  checks; Sync's and the Store's own nouns).
- The four service programs carry nouns beyond running and configuring the service (the Gateway's `query`, `semantic`, `apps`; the Runner's `package`;
  the console's `knowledge`, `release`; and others); "The commands", below, lists every one.
- INSTALLER-7 moves the admin commands of the four services onto each running service's local API; it stays as it is.

## The commands

Every noun and verb of the seven programs, read from each program's help (`<program> <noun> help`) and Build's `CommandSpecs.All`, with who calls it
today. Each is marked:

- **keep:** it runs or configures the service on its machine: the process, its registration, folder, state database, certificate, own secret
  store, pairing and joining, health, recovery, and the first steps of an install before anyone can sign in;
- **operation:** a person or an agent does it in a running service, so it becomes an operation (AGENTTOOLS-1) or is already a screen; the
  replacement is named;
- **remove:** nothing replaces it.

Callers are in brackets: *person* (a doc tells a person to run it, or a screen prints it), *Workspace* (`BuildTool`, `SyncTool`, `RunnerTool`),
*Runner* (a task of a runtime package runs it in process), *install* (install scripts, MSI, Dockerfiles), *CI*, *tests*. Where a verb is marked
operation, CLI-5 makes it answer with the sentence naming its replacement; CLI-6 removes the verbs marked remove and the three programs.

Totals: keep 154, operation 141, remove 23, of 318.

### dbdatakit (the console and the identity home): keep 46, operation 20, remove 0

Keep:

- `server run` [the service registration, Dockerfile, install, CI, tests].
- `setup link`, `setup invite`, `setup single-server` [person, install, CI `suite-release.yml`, the single-server end-to-end scripts, tests].
- `bundle init`, `bundle show` [install `install.sh`, person, tests].
- `instance add`, `instance pending`, `instance confirm`, `instance reject` [install scripts and MSI, Dockerfile, person, tests]: joining a server.
- `user invite` [Dockerfile, `suite-scripts.ps1`, person, tests]: how a container or a scripted install invites its
  first people; the same act is also the users operation of AGENTTOOLS-7.
- `state export|import|backup|restore|verify|move|show|test|grants|init` (10) [person, tests; `state move` by the console's state page].
- `identity run`, `identity pair|clients|unpair`, `identity state-export|state-import|state-backup|state-restore|state-verify|state-move|state-show|state-test|state-grants|state-init`
  (14) [person, tests]: the identity home is a service of its own.
- `identity client-add`, `identity invite` [person, tests]: registering the first console with a home and inviting its first person.
- `service install|uninstall|status|start|stop|restart|check|unit` (8) [person, the single-server tests, tests].
- `health check` [Dockerfile `HEALTHCHECK`, person, tests].

Operation:

- `instance list|remove|rotate-key` [person, tests]: AGENTTOOLS-7, servers (the Servers screen).
- `user list|set-email` [person, tests]: AGENTTOOLS-7, users and invitations (the Users screen).
- `release list|show` [person]: AGENTTOOLS-7, releases (the Releases screen).
- `identity client-list|user-list|assign|map-group|service-account-add|service-account-list|service-account-remove|token-create|token-list|token-revoke`
  (10) [person, tests]: AGENTTOOLS-7, users and invitations, on the identity home through the relay (its screens in the console).
- `knowledge check|orphans|context` [person, tests; the Knowledge page prints `knowledge check`]: the console's Knowledge page; an area
  AGENTTOOLS-7 does not list yet.

### dbdataworkspace: keep 35, operation 3, remove 0

Keep:

- `server run|pair|clients|unpair`, `pair` (5) [the service registration, person, tests].
- `project add` [person, tests]: hosts a git repository already on the machine, in place.
- `state ...` (the same 10 verbs) [person, tests].
- `secret set|list|delete|check|rotate-key|export|key-backup|key-restore|import|protect` (10) [person, tests]: the server's own store, for its
  state login.
- `service ...` (8), `health check` [person, tests].

Operation:

- `project create`, `project list`, `workspace list` [person, tests]: AGENTTOOLS-8 (the Workspace's project screens).

### dbdatarunner: keep 31, operation 20, remove 0

Keep:

- `server run|pair|clients|unpair`, `pair` (5) [the service registration, person, tests; the console prints `pair`].
- `gateway add|list|remove` [person, tests]: pairing with a serving group it tells about new data.
- `state ...` (10), `service ...` (8), `cert show|ensure|check|renew` (4), `health check` [person, tests].

Operation:

- `runs list`, `tasks list|run|pause|resume` [person, tests]: AGENTTOOLS-9, runs (the Runner's Runs and Tasks screens).
- `label add|remove|list` [person]: AGENTTOOLS-9, Runner settings.
- `package require-signatures|require-sandbox-run|allow-production-binding` [person, tests]: AGENTTOOLS-9, Runner settings (see CLI-P4).
- `package install` [the runtime scripts `publish-runtime.sh` of Build, Sync and Store, person, tests]: AGENTTOOLS-9, packages ("Publish a
  package from files" on the Packages screen).
- `package build`, `package test` [Workspace, person, tests]: CLI-8 takes them out of the Workspace; for a person, the integration project's
  build and test in AGENTTOOLS-8.
- `lineage graph|impact|provenance|where|on|runs` (6) [person, tests]: AGENTTOOLS-9, with the console's lineage graph.

### dbdatagateway: keep 42, operation 41, remove 6

Keep:

- `server run|pair|clients|unpair`, `pair` (5) [the service registration, Dockerfile, person, tests].
- `service ...` (8), `cert show|ensure|check|renew` (4), `state ...` (10), `health check` [Dockerfile, person, tests].
- `secret set|list|delete|check|rotate-key|export|import|protect` (8) [person, tests].
- `identity client-add`, `identity invite` [person, tests]: the first console and the first person of the home it serves.
- `export install|status` [install, CI `dbdatagateway-release.yml`, person, tests]: a component installed on the machine.
- `config check|show` [person, tests].

Operation:

- `identity client-list|user-list|assign|map-group|service-account-add|service-account-list|service-account-remove|token-create|token-list|token-revoke`
  (10) [person, tests]: AGENTTOOLS-7, users and invitations, as on the console's home.
- `access explain|coverage|mask-key-status|mask-key-rotate` [person, tests]: AGENTTOOLS-9, Gateway settings.
- `apps init|new|store-verify|build|validate` [person, tests]: AGENTTOOLS-8, the Workspace's app project.
- `apps publish` [person, tests]: the console deploys (AGENTTOOLS-9; PUBLISHING).
- `apps instance-save|instance-list|instance-remove|nav-save|nav-list|nav-remove|list|rollback|remove|approve|approval-list|approval-revoke`
  (12) [person, tests]: AGENTTOOLS-9, apps.
- `views publish|list` [person, tests]: AGENTTOOLS-9 (the console's dashboards page publishes today).
- `semantic describe|query|explain|members` [person, tests]: AGENTTOOLS-10, the Gateway's MCP tools (see CLI-P3).
- `lineage graph|impact|provenance` [person, tests]: AGENTTOOLS-9, with the console's lineage graph.

Remove:

- `apps store-pair|store-list|store-remove` [tests]: they already answer "Gone" (CLI-11).
- `datasource adopt` [person, tests]: hands a data source to a Build server, which was deleted (CLI-11).
- `query run` [person, `check_docs_commands.py`, tests]: a smoke-test client (see CLI-P3).
- `ui mcp` [person, tests]: AGENTTOOLS-13.

### dbdatastore: keep 0, operation 4, remove 3

The program is also the runtime a Runner starts (`dbdatastore --runner`); CLI-4 replaces that entry.

Operation:

- `model put` [person, tests]: AGENTTOOLS-8, the Workspace's store project (its check runs in process already).
- `model publish`, `model unpublish` [person, tests]: the console deploys and retires (AGENTTOOLS-9; PUBLISHING).
- `storage create` [person]: the Runner task `deploy` of the model's package, from the store project's Deploy tab.

Remove:

- `gateway add|list|remove` [person]: pairing for the Store server, which was deleted.

### dbdatasync: keep 0, operation 15, remove 4

The engine a Runner starts is `DbDataSync.TaskRunner`, a program of its own; CLI-4 replaces it.

Operation:

- `script list`, `provisioning plan` [Workspace, tests]: CLI-3 calls them in process; AGENTTOOLS-8.
- `package publish` [Workspace, CI `dbdatakit-ci.yml` (the Sync stories), person, tests]: CLI-3; AGENTTOOLS-8.
- `script test` [person, tests]: the set's Runner task `script-test`, started from the Workspace's Test.
- `library install|sync|list|uninstall`, `driver install|list|uninstall` (7) [person, tests]: CLI-14 calls them in process;
  AGENTTOOLS-8, the sync project.
- `library validate` [person, tests]: it opens a connection with a login, so it becomes a task of the set on a Runner (CLI-14).
- `lineage graph|impact|provenance` [person, tests]: CLI-14; AGENTTOOLS-8.

Remove:

- `ui mcp` [person, tests]: AGENTTOOLS-13.
- `tool install|uninstall`, `version` [person, CI `dbdatasync-release.yml` runs `version`]: they go with the program.

### dbdatabuild: keep 0, operation 38, remove 10

The program is also the runtime a Runner starts (`dbdatabuild --runner-task`, whose jobs live in `DbDataBuild.Cli`); CLI-4 replaces that entry.
SAMPLEDATA's work renames `project seed` and `connection seed` to `project sample-data` and `connection sample-data` (and the task `seed` to
`sample_data`); those names wait for the owner's answer in SAMPLEDATA, so this list uses today's.

Operation, the Workspace's build project (AGENTTOOLS-8):

- `project create`, `project show metadata`, `project publish` [Workspace, person, tests]: CLI-2 (`--to gateway` is CLI-9).
- `project compile`, `project sample`, `project show graph`, `project import` [Workspace, person, tests]: CLI-2.
- `project model create|model update`, `project update`, `project tests run|tests list`, `project show loads|semantic|refresh|plan`,
  `dashboard new|validate`, `report new|validate` (13) [person, tests; `project tests run` also by Runner, the view task `tests`]: CLI-12.
- `project seed` [person, tests]: SAMPLEDATA (the library `DbDataKit.SampleData`), through CLI-12.
- `project file list|read|write|move|delete` (5) [person]: the Workspace's own file operations; no Build code needed.

Operation, a Runner task of the build package, started from the Workspace's Deploy and Runs tabs (AGENTTOOLS-9, runs):

- `connection refresh` [Runner (`refresh`), person, tests].
- `connection deploy` [Runner (`apply_plan`, `ack`, and `preflight`), person, tests].
- `connection seed` [Runner (`seed`), person, tests].
- `connection status`, `connection compare` [Runner (the view tasks `status`, `compare`), person, tests].
- `connection inspect|monitor|check|key-map show` [person, tests]: view tasks that CLI-13 adds.
- `connection init|publish|key-map repair` [person, tests]: tasks of the operations package that CLI-13 adds.

Remove:

- `semantic describe|query|explain|members` [person, tests]: the Gateway's `semantic` verbs are the same client (see CLI-P3).
- `ui mcp` [CI `dbdatabuild-ci.yml` (the web page in a browser), Build's MCP scripts, person, tests]: AGENTTOOLS-13.
- `ui terminal`, `project agent-kit`, `help code|matrix|dialects` [person, tests]: see CLI-P2.

### Programs outside the list

`dbdatakit-taskhost` (the Runner's task host), `dbdatagateway-worker` (the 32-bit ODBC worker), `dbdata-updater` (the upgrade helper) and
`dbdata-xmla-forwarder` are started by our services, not typed by a person. `dbdata-update` is a .NET tool CI uses to sign releases.

### The order of the areas of AGENTTOOLS-7 to AGENTTOOLS-9

By how many verbs an area takes off the programs, and whether it lets a whole program go:

1. AGENTTOOLS-8, the Workspace's build, sync, store and app projects: 50 verbs, and with CLI-2, -3, -12 and -14 it lets `dbdatabuild`,
   `dbdatasync` and `dbdatastore` go (CLI-6).
2. AGENTTOOLS-9, the Runner: runs and tasks, packages, settings, lineage: 18 verbs, and 15 more start a Runner task through it (Build's 12
   connection verbs, Sync's `script test` and `library validate`, the Store's `storage create`).
3. AGENTTOOLS-9, the Gateway: apps, views, access, lineage, and the deploys of apps and Store models: 24 verbs.
4. AGENTTOOLS-7, the console: servers, users and the identity homes, releases, knowledge: 30 verbs.

The Gateway's `semantic` verbs (4) go with AGENTTOOLS-10.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CLI-2 | The Workspace calls Build in process for everything it starts `dbdatabuild` for today: create, check and package, and also compile, lower, lineage, import and sample; the engine moves to `Shared/src/DbDataKit.*` (adapter first in DbDataBuild); `BuildTool` is replaced Adapter removed by CLI-10. | none | M | the Workspace's build-kind tests, including compile, lower, lineage, import and sample, pass unchanged with no `dbdatabuild` on the machine |
| CLI-3 | The same for Sync: the Workspace calls Sync in process for everything it starts `dbdatasync` for today, check and package, and also the script list and the provisioning plan; `SyncTool` is replaced | none | M | the Workspace's sync-kind tests, including the script list and the provisioning plan, pass with no `dbdatasync` on the machine |
| CLI-8 | Building and testing an integration project: the Workspace compiles a csx or compiled integration in process with the shared package build library, which runs none of the author's code; Test starts the project's test task as a run on a Runner in a non-production channel and shows its result in the Workspace, until SANDBOX step 2 runs it in the Workspace's sandbox; `IntegrationProjectKind` starts no `dbdatarunner` and no `dotnet` that runs the author's code; the in-process NuGet restore takes the Workspace's outbound gate's handler (`OutboundGate.CreateHttpHandler("nuget.restore")`), so it follows the Workspace's outbound list | none | M | the Workspace's integration tests pass with no `dbdatarunner` on the machine; a test script that writes a file leaves no file on the Workspace and its run is in the Runner's record for the `dev` channel |
| CLI-4 | The runtime packages carry a task host the Runner loads by its task protocol, not a command-line program; Build's Runner jobs leave `DbDataBuild.Cli` | CLI-2 | L | a Runner runs a Build refresh, a Sync replication and a Store deploy from the new packages; a package with the old program is refused naming the new one |
| CLI-5 | Each verb the list marks operation answers with the sentence naming the operation or screen that replaced it, once AGENTTOOLS-7, -8 or -9 has built that operation for its area; "The commands" gives AGENTTOOLS the order of the areas | AGENTTOOLS-7, AGENTTOOLS-8, AGENTTOOLS-9 | S | per area: the verb answers its sentence (`RemovedCommands`) and the operation's test passes |
| CLI-6 | Remove `dbdatabuild`, `dbdatasync` and `dbdatastore` as programs, and the service programs' verbs "The commands" marks remove; their packaging in `dist/` (MSI, Scoop, install scripts), their docs and tests | CLI-2, CLI-3, CLI-4, CLI-5, CLI-11, CLI-12, CLI-13, CLI-14 | M | `dist/` builds no package for the three; the service programs' removed verbs answer with their sentence (`RemovedCommands`); CI green |
| CLI-7 | Docs: the "Planned architecture changes" section of `docs/architecture.md` thinned as each task lands and what is built described in its place; the products' READMEs | each task | S | `check_doc_inputs.py` passes; the section lists only what is still to come |
| CLI-9 | Retire the offline verb `project publish --to gateway --out` and the per-publish adopt confirmation (adapter first: the slot bindings' tests have run) | PUBLISHING-2 | S | the verb and `adopt` answer their sentence; `gateway-publish/1` leaves `docs/formats.json` and `docs/ui-editors.md`; the Workspace's publish tests pass unchanged |
| CLI-10 | DbDataBuild calls the engine in `Shared/src/DbDataKit.*` directly and the adapter of CLI-2 is deleted. | CLI-2 | S | Build's tests pass with the adapter gone, in CI |
| CLI-11 | Gateway: `datasource adopt` and `apps store-pair`, `apps store-list` and `apps store-remove` leave the program and answer with their sentence (`RemovedCommands`): `datasource adopt` names the Workspace's publish (the Build server it handed a data source to was deleted), the `apps store-*` verbs keep the sentence they print today; their tests and docs updated | none | S | the Gateway's `RemovedCommands` test: each answers naming where its feature went and exits with the usage code; `DbDataGateway.Tests` pass |
| CLI-12 | Build: the Workspace calls in process the offline project verbs CLI-2 does not move: `project model create`, `project model update` and `project update` (offline, or from the catalog cache as `project import` does), `project tests run` and `tests list`, `project show loads`, `semantic`, `refresh` and `plan`, `dashboard new` and `validate`, `report new` and `validate`, and the sample data run (`project seed`) through SAMPLEDATA's library `DbDataKit.SampleData`; AGENTTOOLS-8 then offers them as operations | CLI-2 | M | the Workspace's build-kind tests run each with no `dbdatabuild` on the machine |
| CLI-13 | Build: a Runner task for each connection verb that has none: `connection inspect`, `monitor`, `check` and `key-map show` as view tasks of the build package (beside `status` and `compare`); `connection init` (with `--upgrade`), `connection publish` and `key-map repair` as tasks of the operations package (beside `apply_plan`, `ack` and `seed`), each started by a person and recorded under their name | none | M | Build's conformance tests run each task on a Runner in the `dev` channel and the run's result holds what the verb prints; the verbs' own tests pass unchanged |
| CLI-14 | Sync: the Workspace calls in process the verbs of a sync project that CLI-3 does not move: `library install`, `sync`, `list` and `uninstall`, `driver install`, `list` and `uninstall`, and `lineage graph`, `impact` and `provenance`; `library validate`, which opens a connection with a login, becomes a task of the set on a Runner (as `script-test` is); the row "Sync connections, drivers, libraries" of `docs/ui-editors.md` names the screen | CLI-3 | M | the Workspace's sync-kind tests install a library and a driver and read the lineage with no `dbdatasync` on the machine; a test runs `library validate` as a task on a Runner in `dev` |

## Needs from other subjects

- PUBLISHING-2: the per-kind routes removed and every caller on the shared route, before CLI-9.
- AGENTTOOLS-7 to AGENTTOOLS-9: the operations, built area by area in the order "The commands" gives (its last part), for CLI-5.
- AGENTTOOLS-7: the console's knowledge (`knowledge check`, `orphans`, `context`) and the identity home's administration are areas its row does
  not name yet.
- AGENTTOOLS-13 removes `ui mcp` from every program; CLI does not repeat it.
- INSTALLER-7: the admin commands on the local API; CLI keeps what it moves.
- SAMPLEDATA: Build's seeds and generator move to `Shared/` there (the library `DbDataKit.SampleData`), which CLI-12 calls; the names of `project seed`
  and `connection seed` follow the owner's answer there.

## Proposed decisions

### CLI-P1: a verb marked operation leaves its program (default, awaiting the owner)

**Scenario.** An administrator types `dbdatarunner tasks pause nightly-refresh` on the Runner's machine after AGENTTOOLS-9 has built the operation
`tasks pause`. AGENTTOOLS-1 makes every operation a command-line verb too, so the verb could stay and call the running Runner through its local API
(INSTALLER-7), or leave the program and answer: "'dbdatarunner tasks pause' is gone: pause a task on the Runner's Tasks screen in the console, or
ask the console's agent".

**Options.**
1. The verb leaves and answers with its sentence (CLI-5); a person or a script reaches operations through the console: its screens, its MCP endpoint,
   its agent. The programs keep only what "The commands" marks keep.
2. The verb stays as the operation's command-line adapter on the program of the service it acts on, calling the running service.
3. The operations' command-line adapters move to one client program that signs in to the console (a fourth way to reach the same operations).

**Recommendation.** Option 1: it is what the goal asks (each program keeps only the commands that run and configure its service), the operation is
still one implementation, and the two verbs that scripts need today, `user invite` and `instance add`, are marked keep.

### CLI-P2: Build's reference and local-agent commands (default, awaiting the owner)

**Scenario.** A person sees the diagnostic `DDB-302` on the Workspace's build project and wants the long explanation that `dbdatabuild help code
DDB-302` prints today; a person who drove a project from `dbdatabuild ui terminal`, or set up a coding agent with `dbdatabuild project agent-kit
--write`, has neither once `dbdatabuild` is removed.

**Options.**
1. Remove all five: the diagnostic codes, the support matrix and the dialect reference become pages of Build's docs (generated from the catalog
   as `help` reads it), which the Workspace links from each diagnostic; the terminal and the agent kit go, as the console's agent and MCP endpoint
   do their work.
2. Keep `help code`, `help matrix` and `help dialects` as operations of the Workspace (AGENTTOOLS-8), and remove the other two.
3. Keep all five on a smaller `dbdatabuild` for people who work in their own git checkout.

**Recommendation.** Option 1: Build stopped being a command line in a person's own workspace when it joined the suite, and docs pages reach a
person and an agent alike.

### CLI-P3: clients of a running Gateway (default, awaiting the owner)

**Scenario.** An administrator checks a new Gateway with `dbdatagateway query run --user ana --password ... --datasource sales --sql "select 1"`, and an author asks a published model
`dbdatagateway semantic query sales --sql "..."`; `dbdatabuild semantic query` does the same through `DbDataKit.Semantic.Cli`.

**Options.**
1. Build's `semantic` verbs are removed (the same client as the Gateway's); the Gateway's `semantic` verbs become the operations of its MCP tools
   (AGENTTOOLS-10) and the console's query screens; `query run` is removed, and the tests and docs that use it call the shared Flight SQL client.
2. As 1, but `query run` stays as a smoke test a person runs after an install.
3. Keep all of them on the Gateway's program.

**Recommendation.** Option 1: none of them runs or configures the Gateway; `health check` already says whether it answers.

### CLI-P4: settings changed while a service runs are operations (default, awaiting the owner)

**Scenario.** An administrator turns on `package require-signatures` for a Runner, adds a label with `label add gpu`, rotates the Gateway's hash-mask
key with `access mask-key-rotate`, or moves the console to a new signing key with `instance rotate-key`. Each changes a running service's settings,
so it could be read as "configures a service" (keep) or as an administrator's act in a running service (operation).

**Options.**
1. Operation: the line is drawn at the machine. What needs the machine, a stopped service or no signed-in person yet (the process, registration,
   folder, state database, certificate, own secret store, pairing and joining, health, recovery, the first steps of an install) is kept; a setting
   changed while the service runs is an operation with its role and audit.
2. Keep: every setting of a service stays a verb of its program.

**Recommendation.** Option 1, which "The commands" follows: the console already shows these settings, and an operation records who changed them.

## Open designs

### Framework-dependent or self-contained programs

**What.** Whether the programs the suite still ships run on an installed .NET runtime (framework-dependent: smaller downloads, the runtime patched by
the operating system's updates) or carry their own (self-contained: nothing to install first). The 32-bit ODBC worker stays self-contained. Today
the packaging is `scripts/publish.sh`, `build/publish.ps1`, `package.ps1` and `requiresDotnet` in `dist.json`.

**Why here.** It is decided once the list says which programs remain: `dbdatabuild` is removed as a program, the Gateway's command line may be, and
the programs that run the services may become fewer.

**Open questions.** Which programs remain; whether an install checks for the runtime and says what to install; the download sizes either way.

### One program for every service, or one per service

**What.** `dbdatakit <role> run` starts one role: `console`, `workspace`, `runner` or `gateway`. The role is fixed in the install's settings and on the
service's registration (the Windows service name, the systemd unit), so a wrong flag cannot start a different role. One process runs one role; the
program refuses to start a second role in the same process, and refuses a role whose folder or account belongs to another role. Each role keeps its own
process, OS account, keys, state database and listeners, as `docs/architecture.md` describes for the four services today. A developer install runs the
four roles as four processes of the same build, which is what CLOUDDEV's development instance starts. The Runner's task host and the Gateway's 32-bit
ODBC worker stay separate programs: one isolates each task, the other loads 32-bit drivers.

**Why.** One version to install and upgrade, for a developer and for a service install; one startup path to harden; one program in place of seven.

**Open questions.**

- The command layout: which commands stay on the one program besides `<role> run` and the role's configuration. "The commands" marks what is
  kept at all: the same nouns on every service (`server`, `pair`, `service`, `state`, `health`, and `cert` and `secret` where a service has them),
  and a few of a role's own (the console's `setup`, `bundle`, `instance` joins and `user invite`; the Workspace's `project add`; the Runner's
  `gateway`; the Gateway's `export`, `config` and the first `identity` steps).
- The identity home: `dbdatakit identity run` starts a service of its own, with its own state and pairing, and the Gateway can serve one too;
  whether it is a fifth role (`dbdatakit identity run` as it is today) or a module of the console and the Gateway only.
- Install folders: one folder per role, so the console can still upgrade one role at a time, or one shared folder that upgrades every role on a
  machine together.
- Rules keyed on the program file: Windows Firewall, AppLocker and EDR rules by program path can no longer tell the roles apart; whether the install
  writes rules by service SID instead.
- Container images: one image with the role in an environment variable, or one image per role with only that role's plugins.


## Shared areas touched

`Shared/src/DbDataKit.Authoring.Server` (the project kinds), the runtime packages and their manifests, `dist/`, `DbDataKit.slnx`, the products'
READMEs, `docs/architecture.md`.
