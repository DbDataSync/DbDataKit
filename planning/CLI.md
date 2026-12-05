# CLI: the programs we ship and the commands they keep

## Goal

A person runs fewer programs. `dbdatabuild`, `dbdatasync` and `dbdatastore` are removed, and the programs that run the services
(`dbdatakit`, `dbdataworkspace`, `dbdatarunner` and `dbdatagateway` today) become fewer where that helps; how far, down to one, is the open design
"One program for every service, or one per service". Each keeps only the commands that run and configure its service. The Workspace and the Runner
call Build, Sync and the Store as libraries; what a person did with a command is an operation in the console or the Workspace (AGENTTOOLS).

Build was first written as a command line in a user's own git workspace; that has not been a goal since it joined the suite (owner, 2026-11-19).

## What exists today

- The Workspace calls Build's engine in its own process (`IBuildEngine` in `DbDataKit.Authoring.Server`, wired to `ProjectCommands` of the library
  `Shared/src/DbDataKit.Build.Commands`, with a time limit the Workspace sets): create, check, compile, lower, sample, lineage, import, package for a
  Runner or a Gateway, and the offline project verbs (model create and update, project update, tests, the `show` verbs, dashboards and reports,
  sample data). Build's engine lives in `Shared/src/DbDataKit.Build.*`; `dbdatabuild` still forwards its exit codes and its compile to it.
- The Workspace still starts our own programs and parses their JSON output (`ChildProgram` in `DbDataKit.Authoring.Server`) for the
  integration kind's `dbdatarunner`. `docs/architecture.md` ("How our code calls our code") already says new code does not do this; these calls
  are older. A sync project is checked and packaged, its scripts listed and its provisioning planned with Sync's own code in the Workspace's
  process (`DbDataKit.Sync.Packaging`, `DbDataKit.Sync.Libraries`).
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
- **operation:** a person or an agent does it in a running service, including a setting changed while the service runs (a Runner's posture or
  labels, the Gateway's mask-key rotation, `instance rotate-key`; answer from the owner, 2026-11-29: "Yes, option 1 for P4"), so it becomes an operation (`Shared/src/DbDataKit.Operations`) or is already a screen; the
  replacement is named;
- **remove:** nothing replaces it.

Callers are in brackets: *person* (a doc tells a person to run it, or a screen prints it), *Workspace* (`RunnerTool`, or the Workspace in process),
*Runner* (a task of a runtime package runs it in process), *install* (install scripts, MSI, Dockerfiles), *CI*, *tests*. A verb marked
operation leaves its program once its operation is built (CLI-5), and the program then knows it no more than any other unknown verb: no sentence
naming where it went (answer from the owner, 2026-11-28: "Yes to P1, but I'd like to remove any specific compatibility messages. We're trying to
reduce legacy designs and confusion"). A person or a script reaches operations through the console: its screens, its MCP endpoint, its agent. CLI-6
removes the verbs marked remove and the three programs.

Totals: keep 154, operation 141, remove 19, of 314.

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
- `knowledge check|orphans|context` [person, tests; the Knowledge page prints `knowledge check`]: the console's Knowledge page; the operations
  are built (`KnowledgeOperations` in the console), and the verbs run them with CLI-5.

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
- `package require-signatures|require-trial-run|allow-production-binding` [person, tests]: AGENTTOOLS-9, Runner settings.
- `package install` [the runtime scripts `publish-runtime.sh` of Build, Sync and Store, person, tests]: AGENTTOOLS-9, packages ("Publish a
  package from files" on the Packages screen).
- `package build`, `package test` [Workspace, person, tests]: CLI-8 takes them out of the Workspace; for a person, the integration project's
  build and test in AGENTTOOLS-8.
- `lineage graph|impact|provenance|where|on|runs` (6) [person, tests]: AGENTTOOLS-9, with the console's lineage graph.

### dbdatagateway: keep 42, operation 41, remove 2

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
- `semantic describe|query|explain|members` [person, tests]: the Gateway's operations `semantic-model describe|query|explain|members` (its `mcp` module and the console's `/mcp`) and the console's query screens (answer from the owner, 2026-11-29: "P3, yes, remove those verbs").
- `lineage graph|impact|provenance` [person, tests]: AGENTTOOLS-9, with the console's lineage graph.

Remove:

- `query run` [person, `check_docs_commands.py`, tests]: removed; the tests and docs that use it call the shared Flight SQL client, and `health check`
  says whether the Gateway answers (answer from the owner, 2026-11-29: "P3, yes, remove those verbs").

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

- `script list`, `provisioning plan` [Workspace, tests]: the Workspace calls them in process; AGENTTOOLS-8.
- `package publish` [Workspace, CI `dbdatakit-ci.yml` (the Sync stories), person, tests]: the Workspace's build of a sync project, in process; AGENTTOOLS-8.
- `script test` [person, tests]: the set's Runner task `script-test`, started from the Workspace's Test.
- `library install|sync|list|uninstall`, `driver install|list|uninstall` (7) [person, tests]: the Workspace calls them in process (the Libraries
  tab of a sync project); AGENTTOOLS-8, the sync project.
- `library validate` [person, tests]: the set's Runner task `library-validate`, started from the Libraries tab's Validate.
- `lineage graph|impact|provenance` [person, tests]: the Workspace answers them in process (`sync/lineage`); AGENTTOOLS-8.

Remove:

- `tool install|uninstall`, `version` [person, CI `dbdatasync-release.yml` runs `version`]: they go with the program.

### dbdatabuild: keep 0, operation 38, remove 10

The program is also the runtime a Runner starts (`dbdatabuild --runner-task`, whose jobs live in `DbDataBuild.Cli`); CLI-4 replaces that entry.
SAMPLEDATA's work renames `project seed` and `connection seed` to `project sample-data` and `connection sample-data` (and the task `seed` to
`sample_data`); those names wait for the owner's answer in SAMPLEDATA, so this list uses today's.

Operation, the Workspace's build project (AGENTTOOLS-8):

- `project create`, `project show metadata`, `project publish` [Workspace, person, tests]: the Workspace calls them in process (`--to gateway` is CLI-9).
- `project compile`, `project sample`, `project show graph`, `project import` [Workspace, person, tests]: the Workspace calls them in process.
- `project model create|model update`, `project update`, `project tests run|tests list`, `project show loads|semantic|refresh|plan`,
  `dashboard new|validate`, `report new|validate` (13) [person, tests; `project tests run` also by Runner, the view task `tests`]: the Workspace calls them in process; CLI-12 adds the catalog cache to
  `project model update` and `project update`.
- `project seed` [person, tests]: the Workspace runs it in process (`project sample-data`) with the library `DbDataKit.SampleData`.
- `project file list|read|write|move|delete` (5) [person]: the Workspace's own file operations; no Build code needed.

Operation, a Runner task of the build package, started from the Workspace's Deploy and Runs tabs (AGENTTOOLS-9, runs):

- `connection refresh` [Runner (`refresh`), person, tests].
- `connection deploy` [Runner (`apply_plan`, `ack`, and `preflight`), person, tests].
- `connection seed` [Runner (`seed`), person, tests].
- `connection status`, `connection compare` [Runner (the view tasks `status`, `compare`), person, tests].
- `connection inspect|monitor|check|key-map show` [person, tests]: view tasks that CLI-13 adds.
- `connection init|publish|key-map repair` [person, tests]: tasks of the operations package that CLI-13 adds.

Remove:

- `semantic describe|query|explain|members` [person, tests]: removed, the same client as the Gateway's `semantic` verbs (answer from the owner, 2026-11-29: "P3, yes, remove those verbs").
- `ui terminal`, `project agent-kit`, `help code|matrix|dialects` [person, tests]: removed; the reference pages of Build's docs
  (`DbDataBuild/docs/reference/`) hold what `help` prints, so no reference is lost (answer from the owner, 2026-11-28: "Option 1 and 2 both have their merit. As long as we don't lose the references it's fine
  either way").

### Programs outside the list

`dbdatakit-taskhost` (the Runner's task host), `dbdatagateway-worker` (the 32-bit ODBC worker), `dbdata-updater` (the upgrade helper) and
`dbdata-xmla-forwarder` are started by our services, not typed by a person. `dbdata-update` is a .NET tool CI uses to sign releases.

### The order of the areas of AGENTTOOLS-7 to AGENTTOOLS-9

By how many verbs an area takes off the programs, and whether it lets a whole program go:

1. AGENTTOOLS-8, the Workspace's build, sync, store and app projects: 50 verbs, and with CLI-12 it lets `dbdatabuild`,
   `dbdatasync` and `dbdatastore` go (CLI-6).
2. AGENTTOOLS-9, the Runner: runs and tasks, packages, settings, lineage: 18 verbs, and 15 more start a Runner task through it (Build's 12
   connection verbs, Sync's `script test` and `library validate`, the Store's `storage create`).
3. AGENTTOOLS-9, the Gateway: apps, views, access, lineage, and the deploys of apps and Store models: 24 verbs.
4. AGENTTOOLS-7, the console: servers, users and the identity homes, releases, knowledge: 30 verbs.

The Gateway's `semantic` verbs (4) have their operations: `semantic-model describe|query|explain|members`.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CLI-8 | Building and testing an integration project: the Workspace compiles a csx or compiled integration in process with the shared package build library, which runs none of the author's code; Test starts the project's test task as a run on a Runner in a non-production channel and shows its result in the Workspace, until SANDBOX-6 runs it in the Workspace's sandbox; `IntegrationProjectKind` starts no `dbdatarunner` and no `dotnet` that runs the author's code; the in-process NuGet restore takes the Workspace's outbound gate's handler (`OutboundGate.CreateHttpHandler("nuget.restore")`), so it follows the Workspace's outbound list; the same handler is given to `DbDataKit.Scripting`'s package resolver for Sync's restore of a sync draft's libraries and to the Libraries tab's installs and restores (`sync/libraries/install`, `sync/libraries/sync`, `sync/drivers/install`), which today download from nuget.org outside the gate and unrecorded | none | M | the Workspace's integration tests pass with no `dbdatarunner` on the machine; a test script that writes a file leaves no file on the Workspace and its run is in the Runner's record for the `dev` channel; a Workspace test with an outbound list without nuget.org sees a sync draft's build refused at the restore |
| CLI-4 | The runtime packages carry a task host the Runner loads by its task protocol, not a command-line program; Build's Runner jobs leave `DbDataBuild.Cli`. With the deploy in a Runner task, the deploy guard (which calls a Gateway through `Serving.Notify`) moves behind an interface the host gives, so `DbDataKit.Build.Commands` references no Gateway client and leaves the list `Clients` of `ModuleReferenceRulesTests` and `scripts/check_module_references.py`. The task also settles again how the Workspace knows a replication set's tasks (today `replication-set-tasks.yaml` embedded in `DbDataKit.Sync.Packaging`, kept equal to the engine's job classes by `ReplicationSetTemplatesTests`) | none | L | a Runner runs a Build refresh, a Sync replication and a Store deploy from the new packages; a package with the old program is refused naming the new one |
| CLI-5 | Each verb the list marks operation is removed from its program, with no message naming its replacement, once AGENTTOOLS-7, -8 or -9 has built that operation for its area; "The commands" gives AGENTTOOLS the order of the areas | AGENTTOOLS-7, AGENTTOOLS-8, AGENTTOOLS-9 | S | per area: the verb is answered as an unknown verb, its docs and tests are gone, and the operation's test passes |
| CLI-6 | Remove `dbdatabuild`, `dbdatasync` and `dbdatastore` as programs, and the service programs' verbs "The commands" marks remove; their packaging in `dist/` (MSI, Scoop, install scripts), their docs and tests. What `DbDataKit.Build.Commands` embeds from `DbDataBuild/` (the starter templates under `DbDataBuild/templates/` and the support matrix) and Build's reference pages (`DbDataBuild/docs/reference/`) move wherever this task puts Build's docs | CLI-4, CLI-5, CLI-12, CLI-13 | M | `dist/` builds no package for the three; the service programs' removed verbs are answered as unknown verbs, with no `RemovedCommands` sentence; CI green |
| CLI-7 | Docs: the "Planned architecture changes" section of `docs/architecture.md` thinned as each task lands and what is built described in its place; the products' READMEs | each task | S | `check_doc_inputs.py` passes; the section lists only what is still to come |
| CLI-9 | Retire the offline verb `project publish --to gateway --out` and the per-publish adopt confirmation (adapter first: the slot bindings' tests have run) | PUBLISHING-2 | S | the verb and `adopt` are answered as unknown verbs; `gateway-publish/1` leaves `docs/formats.json` and `docs/ui-editors.md`; the Workspace's publish tests pass unchanged |
| CLI-10 | DbDataBuild calls the engine in `Shared/src/DbDataKit.Build.*` directly, and what forwards to it is deleted: `CliApp`'s exit constants that forward to `CommandExit`, and `CliApp`'s compile that calls `CompileCommand`; the engine's namespaces in `Shared/src/DbDataKit.Build.*` (`DbDataBuild.Models`, `DbDataBuild.Planning` and the others) become `DbDataKit.Build.*` with their callers and tests | none | S | Build's tests pass with the forwarding gone and no `DbDataBuild.*` namespace left in `Shared/src/DbDataKit.Build.*`, in CI |
| CLI-12 | Build: `project model update` and `project update` from the catalog cache in the Workspace, the way `project import --from-cache` reads it: the mapped models are compared with the tables the cache describes, and no connection is opened. The Workspace calls both offline only today (`ProjectCommands.UpdateModels` and `UpdateProject`, through `IBuildEngine`); the other offline project verbs are called in process already, and AGENTTOOLS-8 offers them as operations | none | S | a Workspace test runs `project update` on a draft with a catalog cache and finds a mapped model that differs from its cached table, with no `dbdatabuild` on the machine and no connection opened |
| CLI-13 | Build: a Runner task for each connection verb that has none: `connection inspect`, `monitor`, `check` and `key-map show` as view tasks of the build package (beside `status` and `compare`); `connection init` (with `--upgrade`), `connection publish` and `key-map repair` as tasks of the operations package (beside `apply_plan`, `ack` and `seed`), each started by a person and recorded under their name | none | M | Build's conformance tests run each task on a Runner in the `dev` channel and the run's result holds what the verb prints; the verbs' own tests pass unchanged |
| CLI-16 | Remove the adapter of CLI-3 (Sync's libraries and a replication set's packaging moved to `Shared/src/DbDataKit.Sync.*`) and the adapter of CLI-14 (Sync's library and driver installs moved to the same libraries): the empty project `DbDataSync.Libraries`, which only passes on its reference to the shared library, is deleted; the types moved with their old namespaces take the namespace of their library (`DbDataSync.Libraries` becomes `DbDataKit.Sync.Libraries`; `ReplicationSetPackage`, its records and `RunnerTaskNames` become `DbDataKit.Sync.Packaging`; `CompiledDriverManifest` becomes `DbDataKit.Sync.Drivers.Descriptor`); `BuiltInDriverLibraries.CatalogManifestsFor`, `ProvisioningCommand.Plan` and `ScriptCommand.List`, which only call the shared code, are deleted; the libraries' tests move to `Shared/tests` | none | S | Sync's and the Workspace's tests pass with `DbDataSync.Libraries` gone and no type of `Shared/src/DbDataKit.Sync.*` in a `DbDataSync.*` namespace, in CI |
| CLI-17 | The Workspace's Build tests that run a stand-in (what is refused, copied and passed back for compile, lower, sample, lineage, import and the build) use an in-process fake `IBuildEngine` that answers the same documents, in place of the shell script `FakeBuild` behind `ScriptBuildEngine`, which starts it with `ChildProgram`; the script and `ScriptBuildEngine` are deleted. The tests' bodies do not change, they run on Windows too, and no test starts a program for Build | CLI-8 | S | the Workspace's Build tests pass with no `FakeBuild` and no `ScriptBuildEngine`, on Linux and Windows, in CI |
| CLI-18 | Three tidy-ups in the Workspace server: `Seed` writes the sample data file (`sample-data.duckdb`) to the Workspace's scratch folder for the draft, removed with the draft, never inside the draft's files, so no project can commit it; `InProcessBuildEngine` becomes internal, its tests reaching it through `InternalsVisibleTo` like the Workspace's other internals; `WorkspaceSettings.SyncKind` becomes internal, visible to the test assemblies only, so the console's deploy tests keep their stand-in sync kind | none | S | the Workspace's tests show the sample file outside the draft and gone with it; the Workspace's and the console's suites pass, in CI |

## Needs from other subjects

- PUBLISHING-2: the per-kind routes removed and every caller on the shared route, before CLI-9.
- AGENTTOOLS-7 to AGENTTOOLS-9: the operations, built area by area in the order "The commands" gives (its last part), for CLI-5.
- AGENTTOOLS-7: the identity home's administration is an area its row does not name yet.
- INSTALLER-7: the admin commands on the local API; CLI keeps what it moves.
- SAMPLEDATA: the names of `project seed` and `connection seed` follow the owner's answer there.

## Proposed decisions

## Open designs

### Typed results from Build's engine

**What.** The Workspace calls Build's engine in process and gets the `dbdatabuild.output/1` document (an exit code and JSON text), which it reads
as it read the program's output: one parser for the program and the engine. Once `dbdatabuild` is gone (CLI-6) and AGENTTOOLS-8 gives the
Workspace's operations typed results, the engine's calls return typed results (diagnostics, files, tables), so no JSON is written and read back
in one process. **Open questions:** which task carries it, and whether `IBuildEngine`'s 21 methods change their signatures in the same step.

### Later additions to the Libraries tab

**What.** Two things the Libraries tab of a sync draft does not do today, each to be built when a person needs it:

- **Compatibility warnings after an install.** `dbdatasync library install` warns when a built-in driver uses members the installed version
  lacks; the Workspace does not, because the check loads the built-in drivers' assemblies, which the Workspace server does not carry. When a person
  asks for the warning: a table of the members each built-in driver needs, generated at build time from the drivers and held equal by a test,
  which the Workspace reads with no driver assembly.
- **Restoring a compiled driver's packages.** A compiled driver's packages are restored when it is installed, and the tab has no **Restore** for a
  driver. When a screen reads a compiled driver's packages: `POST sync/drivers/sync` and a **Restore** button beside each compiled driver.

**Open questions:** who asks first, and whether both land in one task.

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
- The identity home's listeners, moved from ENDPOINTS: they wait for the answer above on how the identity home runs. Each keeps its task text and test.

  **The identity home behind the firewall.** The identity home behind the firewall: the public listener forwards the identity paths to a home that runs on its own (`identity.forward_to`)
  
  *Its test was:* the sign-in test passes with the home in another process reached only through the Gateway's public listener
  
  *Why here:* It touches how the identity home runs, whose program is an open design in `planning/CLI.md` ("One program for every service, or one per service").

  **The identity home on its own.** The identity home on its own (`dbdatakit identity run`) gets a settings file; with it `--listen` takes a list of addresses, and its issuer, pages and calls move under `/identity` like the Gateway's home
  
  *Its test was:* a home on its own listens on two addresses; its discovery document is at `<address>/identity/.well-known/openid-configuration`
  
  *Why here:* The identity home's own program is an open design in `planning/CLI.md` ("One program for every service, or one per service").
  
  *Open questions:* the order against INSTALLER-18, INSTALLER-20, INSTALLER-26 and CLI's open design on the identity home's program; whether
  each still applies once those land.

## Shared areas touched

`Shared/src/DbDataKit.Authoring.Server` (the project kinds), the runtime packages and their manifests, `dist/`, `DbDataKit.slnx`, the products'
READMEs, `docs/architecture.md`, the console's docs bundle (`Shared/web/console/build/moduleDocs.mjs`, the shell's docs viewer, `scripts/check_doc_inputs.py`).
