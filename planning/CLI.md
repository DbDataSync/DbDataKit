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
| CLI-8 | Building and testing an integration project: the Workspace compiles a csx or compiled integration in process with the shared package build library, which runs none of the author's code; Test starts the project's test task as a run on a Runner in a non-production channel and shows its result in the Workspace, until SANDBOX-6 runs it in the Workspace's sandbox; `IntegrationProjectKind` starts no `dbdatarunner` and no `dotnet` that runs the author's code; the in-process NuGet restore takes the Workspace's outbound gate's handler (`OutboundGate.CreateHttpHandler("nuget.restore")`), so it follows the Workspace's outbound list | none | M | the Workspace's integration tests pass with no `dbdatarunner` on the machine; a test script that writes a file leaves no file on the Workspace and its run is in the Runner's record for the `dev` channel |
| CLI-4 | The runtime packages carry a task host the Runner loads by its task protocol, not a command-line program; Build's Runner jobs leave `DbDataBuild.Cli` | none | L | a Runner runs a Build refresh, a Sync replication and a Store deploy from the new packages; a package with the old program is refused naming the new one |
| CLI-5 | Each verb the list marks operation is removed from its program, with no message naming its replacement, once AGENTTOOLS-7, -8 or -9 has built that operation for its area; "The commands" gives AGENTTOOLS the order of the areas | AGENTTOOLS-7, AGENTTOOLS-8, AGENTTOOLS-9 | S | per area: the verb is answered as an unknown verb, its docs and tests are gone, and the operation's test passes |
| CLI-6 | Remove `dbdatabuild`, `dbdatasync` and `dbdatastore` as programs, and the service programs' verbs "The commands" marks remove; their packaging in `dist/` (MSI, Scoop, install scripts), their docs and tests | CLI-4, CLI-5, CLI-12, CLI-13 | M | `dist/` builds no package for the three; the service programs' removed verbs are answered as unknown verbs, with no `RemovedCommands` sentence; CI green |
| CLI-7 | Docs: the "Planned architecture changes" section of `docs/architecture.md` thinned as each task lands and what is built described in its place; the products' READMEs | each task | S | `check_doc_inputs.py` passes; the section lists only what is still to come |
| CLI-9 | Retire the offline verb `project publish --to gateway --out` and the per-publish adopt confirmation (adapter first: the slot bindings' tests have run) | PUBLISHING-2 | S | the verb and `adopt` are answered as unknown verbs; `gateway-publish/1` leaves `docs/formats.json` and `docs/ui-editors.md`; the Workspace's publish tests pass unchanged |
| CLI-10 | DbDataBuild calls the engine in `Shared/src/DbDataKit.Build.*` directly, and what forwards to it is deleted: `CliApp`'s exit constants that forward to `CommandExit`, and `CliApp`'s compile that calls `CompileCommand` | none | S | Build's tests pass with the forwarding gone, in CI |
| CLI-12 | Build: `project model update` and `project update` from the catalog cache in the Workspace, the way `project import --from-cache` reads it: the mapped models are compared with the tables the cache describes, and no connection is opened. The Workspace calls both offline only today (`ProjectCommands.UpdateModels` and `UpdateProject`, through `IBuildEngine`); the other offline project verbs are called in process already, and AGENTTOOLS-8 offers them as operations | none | S | a Workspace test runs `project update` on a draft with a catalog cache and finds a mapped model that differs from its cached table, with no `dbdatabuild` on the machine and no connection opened |
| CLI-13 | Build: a Runner task for each connection verb that has none: `connection inspect`, `monitor`, `check` and `key-map show` as view tasks of the build package (beside `status` and `compare`); `connection init` (with `--upgrade`), `connection publish` and `key-map repair` as tasks of the operations package (beside `apply_plan`, `ack` and `seed`), each started by a person and recorded under their name | none | M | Build's conformance tests run each task on a Runner in the `dev` channel and the run's result holds what the verb prints; the verbs' own tests pass unchanged |
| CLI-16 | Remove the adapter of CLI-3 (Sync's libraries and a replication set's packaging moved to `Shared/src/DbDataKit.Sync.*`) and the adapter of CLI-14 (Sync's library and driver installs moved to the same libraries): the empty project `DbDataSync.Libraries`, which only passes on its reference to the shared library, is deleted; the types moved with their old namespaces take the namespace of their library (`DbDataSync.Libraries` becomes `DbDataKit.Sync.Libraries`; `ReplicationSetPackage`, its records and `RunnerTaskNames` become `DbDataKit.Sync.Packaging`; `CompiledDriverManifest` becomes `DbDataKit.Sync.Drivers.Descriptor`); `BuiltInDriverLibraries.CatalogManifestsFor`, `ProvisioningCommand.Plan` and `ScriptCommand.List`, which only call the shared code, are deleted; the libraries' tests move to `Shared/tests` | none | S | Sync's and the Workspace's tests pass with `DbDataSync.Libraries` gone and no type of `Shared/src/DbDataKit.Sync.*` in a `DbDataSync.*` namespace, in CI |

## Needs from other subjects

- PUBLISHING-2: the per-kind routes removed and every caller on the shared route, before CLI-9.
- AGENTTOOLS-7 to AGENTTOOLS-9: the operations, built area by area in the order "The commands" gives (its last part), for CLI-5.
- AGENTTOOLS-7: the console's knowledge (`knowledge check`, `orphans`, `context`) and the identity home's administration are areas its row does
  not name yet.
- INSTALLER-7: the admin commands on the local API; CLI keeps what it moves.
- SAMPLEDATA: the names of `project seed` and `connection seed` follow the owner's answer there.

## Proposed decisions

### CLI-P5: the namespaces of Build's engine in Shared (default, awaiting the owner)

**Scenario.** Build's engine moved to `Shared/src/DbDataKit.Build.<X>`. A file in `Shared/src/DbDataKit.Build.Models` still says
`namespace DbDataBuild.Models;`, so no caller and no test changed with the move.

**Options.**

1. Keep the `DbDataBuild.*` namespaces until CLI-10 deletes the adapter, and rename them to `DbDataKit.Build.*` in CLI-10 (built as the default).
2. Rename them now, touching every file of the engine and of its tests.

**Recommendation.** Option 1: CLI-10 touches the same callers anyway.

### CLI-P6: version and XML documentation of the moved engine (default, awaiting the owner)

**Scenario.** The projects `DbDataKit.Build.*` carry Build's version, 0.4.0, and write no XML documentation file, unlike the other Shared libraries.
Building `DbDataKit.Build.Lowering` does not fail on its hundreds of public members that have no doc comment.

**Options.**

1. Keep it so; turning the documentation on is a task of its own, added when the owner wants it (built as the default).
2. Turn it on now and write the missing comments.

**Recommendation.** Option 1.

### CLI-P7: where the support matrix and the templates live (default, awaiting the owner)

**Scenario.** `DbDataKit.Build.Commands` embeds `../../../DbDataBuild/templates/**` and the support matrix by relative path. An author who changes the
starter template still edits it under `DbDataBuild/templates/`, where Build's docs say.

**Options.**

1. Keep them under `DbDataBuild/` (built as the default).
2. Move them beside the library in `Shared/src/DbDataKit.Build.Commands`.

**Recommendation.** Option 1 until CLI-6 says what is left of the `DbDataBuild/` folder; they move with Build's docs then.

### CLI-P8: what an engine call returns (default, awaiting the owner)

**Scenario.** The Workspace calls `Check(root)` and gets exit 1 and the `dbdatabuild.output/1` text, and reads its diagnostics the way it read the
program's output.

**Options.**

1. The JSON document, as built: one parser for the program and the engine.
2. Typed results (diagnostics, files, tables), so no JSON is written and read back in one process.

**Recommendation.** Option 1 while `dbdatabuild` exists; option 2 when AGENTTOOLS-8 gives the operations typed results.

### CLI-P9: an exception inside the engine (default, awaiting the owner)

**Scenario.** A bug throws `NullReferenceException` while a model is lowered. `ProjectCommands` does not catch it: the Workspace request fails, and
the host logs the exception with its stack trace. The command line used to print only its type.

**Options.**

1. Let it reach the host, which logs it (built as the default).
2. Catch it in `ProjectCommands` and answer a finding that names the exception, logging it as well.

**Recommendation.** Option 1: the Workspace already answers an unexpected error and keeps its details (`docs/error-handling.md`).

### CLI-P10: Build's commands in the module references check (default, awaiting the owner)

**Scenario.** `DbDataKit.Build.Commands` references `Serving.Notify` for the deploy guard, which calls a Gateway. `ModuleReferenceRulesTests`
and `scripts/check_module_references.py` asked to name it a module or the core, and it is neither; they now have a list `Clients`: a project that
calls a Gateway and that no module references.

**Options.**

1. Keep the list `Clients` (built as the default).
2. Put the deploy guard behind an interface the host gives, so Build's commands reference no Gateway client.

**Recommendation.** Option 1; option 2 when CLI-4 moves the deploy into a Runner task.

### CLI-P11: the Workspace's Build tests that run a stand-in (default, awaiting the owner)

**Scenario.** The tests of the Workspace's own mechanics (what is refused, copied and passed back for compile, lower, sample, lineage, import and
the build) run a shell script, `FakeBuild`, behind `ScriptBuildEngine`, an `IBuildEngine` that starts it with `ChildProgram`; their bodies did not
change. The engine itself is tested in process with no stand-in and no `dbdatabuild` by `WorkspaceBuildEngineTests` (compile, lower, sample, build),
`WorkspaceBuildKindTests` (create, check), the real-program tests of lineage and import, and `WorkspaceBuildVerbsTests`. A test of a host without the
engine builds `new BuildProjectKind(null)` and reads `BuildProjectKind.Missing`; a Workspace server always has the engine today.

**Options.**

1. Keep the stand-in script as it is (built as the default). The tests skip on Windows, where the script cannot run.
2. Replace it with an in-process fake `IBuildEngine` that answers the same documents, so the tests run on every machine and no test starts a
   program for Build.
3. Delete the stand-in tests and keep only the real-engine ones.

**Recommendation.** Option 2, as a task of its own once CLI-8 leaves `ChildProgram` with no product caller.

### CLI-P12: model update and project update ask no question in the Workspace (default, awaiting the owner)

**Scenario.** An agent runs `UpdateProject(root, [], answers: null, acceptInferred: false, check: false)` on a draft where a column's type cannot be
inferred. The command stops on the open question with a finding; it never waits for an answer that cannot come.

**Options.**

1. No question is asked; the caller gives an answers file or `acceptInferred: true` to get past it (built as the default).
2. The finding carries the question, and the Workspace's screen or operation asks the person and runs the command again with the answer.

**Recommendation.** Option 1 now, option 2 with AGENTTOOLS-8's operation.

### CLI-P13: where the sample data file is written (default, awaiting the owner)

**Scenario.** `Seed(root, 7, 20, null)` writes `.dbdatabuild/sample-data.duckdb` inside the draft; the starter's `.gitignore` keeps it out of a
commit.

**Options.**

1. Inside the draft (built as the default).
2. In a scratch folder of the Workspace, removed with the draft.

**Recommendation.** Option 2, so a project whose `.gitignore` lacks the line cannot commit a database file.

### CLI-P14: one engine call per verb (default, awaiting the owner)

**Scenario.** `IBuildEngine` has one typed method per verb, for example `RunTests(root, names, tags, kind, limit, strict)`, 21 methods in all, and
every stand-in implements them all.

**Options.**

1. One method per verb (built as the default); AGENTTOOLS-8 maps each operation's fields onto it.
2. One generic "run this command with these arguments" call.

**Recommendation.** Option 1: the compiler checks what each operation passes.

### CLI-P15: `InProcessBuildEngine` is public (default, awaiting the owner)

**Scenario.** The Workspace server's `InProcessBuildEngine` is public so that `WorkspaceBuildVerbsTests` can construct it.

**Options.**

1. Public (built as the default).
2. Internal, with `InternalsVisibleTo` for the test project.

**Recommendation.** Option 2, the way the Workspace's other internals are tested.

### CLI-P16: the namespace of `PlanBrowser` (default, awaiting the owner)

**Scenario.** `PlanBrowser` moved from `DbDataBuild.Tui` into `DbDataKit.Build.Planning`, and its namespace changed from `DbDataBuild.Tui.Model` to
`DbDataBuild.Planning`, unlike the other moved types; `PlansWindow.cs` gained `using DbDataBuild.Planning;`.

**Options.**

1. `DbDataBuild.Planning` (built as the default): a planning library holding a `Tui` namespace would mislead.
2. Keep `DbDataBuild.Tui.Model`, as the other moved types kept theirs.

**Recommendation.** Option 1.

### CLI-P17: how the reference pages stay current (default, awaiting the owner)

**Scenario.** Someone adds the code DDB-470 to `DiagnosticCatalog`. `ReferencePagesTests` fails, naming `docs/reference/diagnostics.md`, until
they run it with `UPDATE_GOLDEN=1` and commit the page.

**Options.**

1. The pages are committed and a golden test keeps them current, as for `commands.md` (built as the default).
2. The console's docs build generates them, which puts the .NET build inside the web build.

**Recommendation.** Option 1.

### CLI-P18: where the reference pages live (default, awaiting the owner)

**Scenario.** The pages are in `DbDataBuild/docs/reference/`, linked from `DbDataBuild/docs/concepts.md`.

**Options.**

1. There, moving with Build's docs when CLI-6 removes `dbdatabuild` (built as the default).
2. Under `docs/` now, beside the suite's other references.

**Recommendation.** Option 1.

### CLI-P19: one page for all the diagnostic codes (default, awaiting the owner)

**Scenario.** The Workspace links DDB-104 to `diagnostics.md#ddb-104`, one section of one page.

**Options.**

1. One page, a section per code (built as the default): the docs index stays short.
2. One page per code, so a reader finds a code by its file name.

**Recommendation.** Option 1.

### CLI-P21: how the Workspace knows the tasks a replication set declares (default, awaiting the owner)

**Scenario.** The Workspace makes a sync project's package without loading Sync's engine. The set's own tasks (`provision`, `preflight`, `preview`,
`try-strategy`, `script-test`, `discover`, `describe`) and the drain each replication runs are read from `replication-set-tasks.yaml`, embedded in
`DbDataKit.Sync.Packaging`. The engine writes that file from its job classes (`ReplicationSetTemplateSource`), and `ReplicationSetTemplatesTests`
fails when the two differ. Example: a person adds an input to `DrainJob`; the test fails naming the file; they run it with `UPDATE_GOLDEN=1` and
commit the new file.

**Options.**

1. The embedded copy, kept current by the engine's test (built as the default).
2. Move the job declarations (inputs, progress and slot types) into a shared contract library that the engine and the packaging both reference.

**Recommendation.** Option 1 until CLI-4 changes how a runtime package carries its tasks; CLI-4 decides it again.

### CLI-P22: which Sync runtimes a package accepts (default, awaiting the owner)

**Scenario.** A Workspace server of version 2026.12.3 makes a sync project's package that accepts `dbdatasync-runtime` 2026.12.x, its own release
line. Before, `dbdatasync` wrote its own version's line. A Runner whose channel has only `dbdatasync-runtime` 2026.11.4 refuses the version and says
which runtime it needs.

**Options.**

1. The Workspace server's release line (built as the default).
2. A setting of the Workspace's `server.yaml`.
3. The console reads the runtimes the target Runner has when it deploys, and the package names the newest that fits.

**Recommendation.** Option 1: the Workspace and the Runner of an install run the same release.

In a build from source the two lines differ: the shared libraries are built as `0.1.0`, so the Workspace's packages accept `0.1.x`, while
`dbdatasync` and the engine are numbered by date (`2026.12.03.1630-alpha.5`), and `DbDataSync/scripts/runtime-manifest.sh` numbers the runtime
package from the Sync release. The Servers stories that build a sync draft and run it on a Runner now install their test runtime in the
packaging's line (`Programs.SyncRuntimeVersion`). Under option 1 the release workflows give the Workspace and the Sync runtime one version.

### CLI-P23: the restore of a Sync set's libraries and the outbound list (awaiting the owner)

**Scenario.** Ana builds a sync draft whose target is SQL Server: the Workspace server downloads Microsoft.Data.SqlClient from nuget.org in its own
process. The request does not go through the Workspace's outbound gate, so an outbound list without nuget.org does not stop it, and nothing is
written to the audit. `DbDataKit.Scripting`'s package resolver takes no HTTP handler today.

**Options.**

1. Leave it so until CLI-8 gives the integration restore the gate's handler (`OutboundGate.CreateHttpHandler("nuget.restore")`), and the same
   handler is then passed to Sync's restore in the same task (built as the default).
2. Give the resolver a handler now, in this subject, before CLI-8.

**Recommendation.** Option 1: CLI-8 changes the resolver once for both restores; CLI-8's row then names the Sync restore too.

The Libraries tab's installs and restores (`sync/libraries/install`, `sync/libraries/sync`, `sync/drivers/install`) download the same way and
take the same handler under either option.

### CLI-P24: a draft is read in place (default, awaiting the owner)

**Scenario.** The Scripts tab's list and the Provisioning tab's plan used to run `dbdatasync` on a copy of the draft. Sync's readers now read the
draft's folder itself, read-only (`ConfigRepository.ReadOnly`), with a secret store that holds and resolves nothing. Example: Ana opens the Scripts
tab of a draft with a large `catalog-cache.yaml`; the list appears without the draft being copied first, and no file of the draft changes.

**Options.**

1. Read in place (built as the default).
2. Copy the draft first, as the child program did.

**Recommendation.** Option 1.

### CLI-P25: tests that make a sync package reach nuget.org (default, awaiting the owner)

**Scenario.** The tests that build a sync draft into a package (`WorkspaceKindBuildTests`, `AgentAuthorsOnWorkspaceTests`, the Sync stories on a
real Runner) restore Microsoft.Data.SqlClient and Npgsql from nuget.org. On a machine with no network they fail at the restore.

**Options.**

1. Keep it so: CI reaches nuget.org (built as the default).
2. Give those tests a local feed (`SyncPackageSettings.NuGetSource`) filled from the machine's NuGet cache.

**Recommendation.** Option 1.

### CLI-P26: no compatibility warnings after an install in the Workspace (default, awaiting the owner)

**Scenario.** Ada installs Microsoft.Data.SqlClient 4.0.0 on the Libraries tab. `dbdatasync library install` would then print that the built-in SQL
Server driver uses members this version lacks. The Workspace shows the install and no warning: the check loads the built-in drivers' assemblies,
which open data, and the Workspace server does not carry them. The first run on a Runner, or **Validate**, finds the gap.

**Options.**

1. No warning in the Workspace (built as the default).
2. A table of the members each built-in driver needs, generated at build time from the drivers and held equal by a test, which the Workspace reads
   with no driver assembly.
3. Validate on a Runner after every install.

**Recommendation.** Option 2 once a person asks for the warning; option 1 until then.

### CLI-P27: `library-validate` is given every slot of the set (default, awaiting the owner)

**Scenario.** A set has the connections `crm` and `dw`. Ana validates `microsoft-data-sqlclient` against `dw` in `dev`. A Runner's task declares
its connections in the manifest, before anyone picks one, so `library-validate` declares every slot of the set, as `preview` and `try-strategy`
do, and the run is refused when `crm` is not bound in `dev` although the validation opens only `dw`.

**Options.**

1. Every slot of the set (built as the default).
2. A task per connection (`library-validate-dw`), each with its one slot.
3. The Runner learns tasks whose slot is an input.

**Recommendation.** Option 1: a version staged in a channel has every slot bound there.

### CLI-P28: how the console's tests give the Workspace a stand-in sync kind (default, awaiting the owner)

**Scenario.** The console's deploy tests used to give the Workspace server a fake `dbdatasync` program. With Sync in process they set
`WorkspaceSettings.SyncKind` to a stand-in kind (`StandInSyncKind`) that writes a small package and downloads nothing. The setting is public on the
server's settings, and no configuration file sets it.

**Options.**

1. A public init property of `WorkspaceSettings` (built as the default).
2. An internal property, visible to the test assemblies.
3. The deploy tests use the real kind and reach nuget.org, as CLI-P25's tests do.

**Recommendation.** Option 2.

### CLI-P29: the id a library installed by its catalog id gets (awaiting the owner)

**Scenario.** Ada types `mysql-connector` and 2.4.0 on the Libraries tab. The library is written as `libraries/MySqlConnector/`, under the package's
id, as `dbdatasync library install` does. The built-in MySQL driver loads the library `mysql-connector`, so **Validate** on `MySqlConnector` against
a MySQL connection says the driver requires `mysql-connector`, and a set that relies on the installed library loads the catalog's pinned one.
Typing `mysql-connector` in the form's id field gives the id the driver loads.

**Options.**

1. Keep the package id (built as the default, as the command line does).
2. An install by a catalog id is written under the catalog id.
3. The form fills the id field with the catalog id when a catalog id is typed.

**Recommendation.** Option 2: the id is the one the built-in drivers load.

### CLI-P30: `driver sync` has no Workspace route (default, awaiting the owner)

**Scenario.** A compiled driver's packages are restored into the driver's folder when it is installed. The Libraries tab has **Restore** for a
library and none for a driver: in a new draft of a project whose compiled driver was installed in another draft, the driver's packages are not
restored on the Workspace server, and `dbdatasync driver sync` was the command that restored them.

**Options.**

1. No route (built as the default).
2. `POST sync/drivers/sync` and a **Restore** button beside each compiled driver.

**Recommendation.** Option 1 until a screen reads a compiled driver's packages.

### CLI-P31: Build's docs are registered by the Workspace's package (default, awaiting the owner)

**Scenario.** The console lists DbDataBuild under Docs because `Shared/web/workspace/package.json` registers two docs folders, Sync's and Build's
(`"docs": [{ "id": "sync", ... }, { "id": "build", "dir": "../../../DbDataBuild/docs" }]`). The Workspace is where build projects are authored, and
its check panels link a `DDB-` code to `/docs/build/reference/diagnostics#ddb-<n>`. `moduleDocs.mjs` and `check_doc_inputs.py` take one entry or a list.

**Options.**

1. A package registers one docs folder or a list of them; the Workspace's package registers Sync's and Build's (built as the default).
2. Build gets a web package of its own that only registers its docs; each package keeps one folder.

**Recommendation.** Option 1: no empty package, and the docs sit with the screens that link to them.

### CLI-P32: which subfolders of a docs folder the console serves (default, awaiting the owner)

**Scenario.** `DbDataBuild/docs` has three subfolders: `reference/` (the generated reference pages), `progress/` and `research/` (notes and studies,
some with Windows paths and CSV files). Its `order.txt` names `reference/diagnostics`, `reference/matrix` and `reference/dialects`. The console
serves those three pages and every page at the top, and leaves `progress/` and `research/` out. A person who adds `reference/codes-old.md` and
forgets `order.txt` gets a failing console build; a person who adds `research/new.md` gets no message and no page.

**Options.**

1. A subfolder is served when `order.txt` names a page in it, and then every `*.md` in it must be listed (built as the default).
2. Every subfolder is served, and `order.txt` has a way to leave a folder out (a line such as `-research/`).
3. Only folders the package registration names (`"folders": ["reference"]`).

**Recommendation.** Option 1: the ordering file already says what readers see, so nothing new is written to leave notes out.

### CLI-P33: a `DDB-` code's link opens a new tab (default, awaiting the owner)

**Scenario.** An author edits `models/staging/orders.sql` in a build project, the live check reports `DDB-301` beside the editor, and the author
clicks the code. Build's page of diagnostic codes opens in a new browser tab at the section `ddb-301`; the draft, its unsaved text and the check's
findings stay as they were in the first tab.

**Options.**

1. A new tab (built as the default).
2. The same tab, through the console's router; the Back button returns to the project, and unsaved text asks first as any other move away does.

**Recommendation.** Option 1: the author reads the fix beside the file they are fixing.

### CLI-P34: `review.md` is served as a page of Build's docs (awaiting the owner)

**Scenario.** The console serves every page at the top of `DbDataBuild/docs`, so `review.md` ("DbDataBuild: detailed review", a review of the
repository written for its developers, with paths such as `C:\Projects\DbDataKit\DbDataBuild`) is listed under Docs, DbDataBuild, as "Detailed
review", beside the getting-started guide.

**Options.**

1. Keep it as a page (what is built now: every page of the folder is listed).
2. Move it out of `docs/` (to `docs/research/`, which the console does not serve, or into planning), so readers see only product docs.

**Recommendation.** Option 2; moving it needs the owner's word, since it takes a page out of Build's docs.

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
READMEs, `docs/architecture.md`, the console's docs bundle (`Shared/web/console/build/moduleDocs.mjs`, the shell's docs viewer, `scripts/check_doc_inputs.py`).
