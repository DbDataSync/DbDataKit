# CLI: the programs we ship and the commands they keep

## Goal

A person runs fewer programs. `dbdatabuild`, `dbdatasync` and `dbdatastore` are removed, and the programs that run the services
keep one program per service, each in its own image (`dbdatakit-console`, `dbdatakit-workspace`, `dbdatakit-runner`, `dbdatakit-gateway`), with
`dbdatakit` as the host service. Each keeps only the commands that run and configure its service. The Workspace and the Runner
call Build, Sync and the Store as libraries; what a person did with a command is an operation in the console or the Workspace (AGENTTOOLS).

Build was first written as a command line in a user's own git workspace; that has not been a goal since it joined the suite (owner, 2026-11-19).

## What exists today

- The Workspace calls Build's engine in its own process (`IBuildEngine` in `DbDataKit.Authoring.Server`, wired to `ProjectCommands` of the library
  `Shared/src/DbDataKit.Build.Commands`, with a time limit the Workspace sets): create, check, compile, lower, sample, lineage, import, package for a
  Runner or a Gateway, and the offline project verbs (model create and update, project update, tests, the `show` verbs, dashboards and reports,
  sample data). Build's engine lives in `Shared/src/DbDataKit.Build.*`; `dbdatabuild` still forwards its exit codes and its compile to it.
- The Workspace still starts our own programs and parses their JSON output (`ChildProgram` in `DbDataKit.Authoring.Server`) for the
  integration kind's `dbdatakit-runner`. `docs/architecture.md` ("How our code calls our code") already says new code does not do this; these calls
  are older. A sync project is checked and packaged, its scripts listed and its provisioning planned with Sync's own code in the Workspace's
  process (`DbDataKit.Sync.Packaging`, `DbDataKit.Sync.Libraries`).
- A Runner runs Build, Sync and Store tasks from runtime packages (`dbdatabuild-runtime`, `dbdatastore-runtime`, ...) that contain the program and a
  manifest. Build's Runner jobs (`RefreshJob`, `OperationJobs`, `ProjectPublish`) live in the `DbDataBuild.Cli` project.
- The three programs also have commands a person runs on a project folder (Build's `project sample`, `project seed`, `connection seed`, its tests and
  checks; Sync's and the Store's own nouns).
- The four service programs carry nouns beyond running and configuring the service (the Gateway's `query`, `semantic`, `apps`; the Runner's `package`;
  the console's `knowledge`, `release`; and others); "The commands", below, lists every one.
- CTRHOST-38 moves the admin commands of the four services onto each running service's local channel.

## The commands

Every noun and verb of the seven programs, read from each program's help (`<program> <noun> help`) and Build's `CommandSpecs.All`, with who calls it
today. Each is marked:

- **keep:** it runs or configures the service on its machine: the process, its registration, folder, state database, certificate, own secret
  store (for the bootstrap and recovery secrets the service needs before it reaches the console: its state login, its TLS certificate's password;
  every other secret is set, rotated and expired from the console, CONFIG), joining, health, recovery, and the first steps of an install before
  anyone can sign in;
- **operation:** a person or an agent does it in a running service, including a setting changed while the service runs (a Runner's posture or
  labels, the Gateway's mask-key rotation; answer from the owner, 2026-11-29: "Yes, option 1 for P4"), so it becomes an operation (`Shared/src/DbDataKit.Operations`) or is already a screen; the
  replacement is named;
- **remove:** nothing replaces it.

Callers are in brackets: *person* (a doc tells a person to run it, or a screen prints it), *Workspace* (`RunnerTool`, or the Workspace in process),
*Runner* (a task of a runtime package runs it in process), *install* (install scripts, Dockerfiles), *CI*, *tests*. A verb marked
operation leaves its program once its operation is built (CLI-5), and the program then knows it no more than any other unknown verb: no sentence
naming where it went (answer from the owner, 2026-11-28: "Yes to P1, but I'd like to remove any specific compatibility messages. We're trying to
reduce legacy designs and confusion"). A person or a script reaches operations through the console: its screens, its MCP endpoint, its agent. CLI-6
removes the verbs marked remove and the three programs.

Totals: keep 78, operation 144, remove 41, of 263.

### dbdatakit-console (the console and the identity home): keep 15, operation 19, remove 16

Keep:

- `server run` [Dockerfile, the development instance, CI, tests].
- `setup link`, `setup invite` [person, the host service, tests].
- `user invite` [Dockerfile, person, tests]: how a container or a scripted install invites its
  first people; the same act is also the users operation of AGENTTOOLS-7.
- `state export|import|backup|restore|verify|move|show|test|grants|init` (10) [person, tests; `state move` by the console's state page].
- `health check` [Dockerfile `HEALTHCHECK`, person, tests].

Operation:

- `instance list|remove` [person, tests]: AGENTTOOLS-7, servers (the Servers screen).
- `user list|set-email` [person, tests]: AGENTTOOLS-7, users and invitations (the Users screen).
- `release list|show` [person]: AGENTTOOLS-7, releases (the Releases screen).
- `identity client-list|user-list|assign|map-group|service-account-add|service-account-list|service-account-remove|token-create|token-list|token-revoke`
  (10) [person, tests]: AGENTTOOLS-7, users and invitations, on the identity home through the relay (its screens in the console).
- `knowledge check|orphans|context` [person, tests; the Knowledge page prints `knowledge check`]: the console's Knowledge page; the operations
  are built (`KnowledgeOperations` in the console), and the verbs, which have code of their own beside them, are deleted with CLI-5.

### dbdatakit-workspace: keep 23, operation 6, remove 1

Keep:

- `server run`, `pair` (2) [the host service, person, tests]: `pair` is the join command the console gives.
- `state ...` (the same 10 verbs) [person, tests].
- `secret set|list|delete|check|rotate-key|export|key-backup|key-restore|import|protect` (10) [person, tests]: the server's own store, for the
  bootstrap and recovery secrets it needs before it reaches the console (its state login, its TLS certificate's password).
- `health check` [person, tests].

Operation:

- `project create`, `project list`, `workspace list` [person, tests]: AGENTTOOLS-8 (the Workspace's project screens).
- `outbound show|set|clear` (3) [person, tests]: AGENTTOOLS-8, the outbound list on the Workspaces page.

Remove:

- `project add` [tests]: nothing runs it; a project that follows a git remote is made on the Workspace's screens (AUTHORING-38) (answer from the owner,
  2026-12-23: "remove project add").

### dbdatakit-runner: keep 13, operation 23, remove 4

Keep:

- `server run`, `pair` (2) [the host service, person, tests; the console prints `pair`, the join command].
- `state ...` (10), `health check` [person, tests].

Operation:

- `outbound show|set|clear` (3) [person, tests]: AGENTTOOLS-9, Runner settings (the outbound list on the Packages screen).
- `runs list`, `tasks list|run|pause|resume` [person, tests]: AGENTTOOLS-9, runs (the Runner's Runs and Tasks screens).
- `label add|remove|list` [person]: AGENTTOOLS-9, Runner settings.
- `package require-signatures|require-trial-run` [person, tests]: AGENTTOOLS-9, Runner settings; the settings are in the group's `runner.yaml`.
- `package allow-production-binding` [person, tests]: the confirmation is the field `production_confirmed` of the binding in the
  Runner's `bindings.yaml`, set with the binding operation (AGENTTOOLS-9).
- `package install` [the runtime scripts `publish-runtime.sh` of Build, Sync and Store, person, tests]: AGENTTOOLS-9, packages ("Publish a
  package from files" on the Packages screen).
- `package build`, `package test` [person, tests]: the Workspace no longer starts them (it builds integrations in its own process); for a person,
  the integration project's build and test in AGENTTOOLS-8.
- `lineage graph|impact|provenance|where|on|runs` (6) [person, tests]: AGENTTOOLS-9, with the console's lineage graph.

Remove:

- `cert show|ensure|check|renew` (4) [person, docs, tests]: the docs tell a person to run `cert renew` on a server that has not joined a console (`DbDataGateway/README.md`, `DbDataRunner/README.md`, `docs/install.md`, `docs/configuration.md`, `docs/ui-coverage.md`), and CLI-6 rewrites those lines; nothing else runs them; the service makes and renews its own certificate at start, the signer renews its
  suite certificate, and expiry shows on Monitoring and `GET /api/v1/certificate` (answer from the owner, 2026-12-23: "remove the cert commands from both").

### dbdatakit-gateway: keep 27, operation 41, remove 6

Keep:

- `server run`, `pair` (2) [the host service, Dockerfile, person, tests]: `pair` is the join command the console gives.
- `state ...` (10), `health check` [Dockerfile, person, tests].
- `secret set|list|delete|check|rotate-key|export|import|protect` (8) [person, tests]: the server's own store, for the bootstrap and recovery
  secrets it needs before it reaches the console (its state login, its TLS certificate's password).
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
- `cert show|ensure|check|renew` (4) [person, docs, tests]: the docs tell a person to run `cert renew` on a server that has not joined a console (`DbDataGateway/README.md`, `DbDataRunner/README.md`, `docs/install.md`, `docs/configuration.md`, `docs/ui-coverage.md`), and CLI-6 rewrites those lines; nothing else runs them; the service makes and renews its own certificate at start, the signer renews its
  suite certificate, and expiry shows on Monitoring and `GET /api/v1/certificate` (answer from the owner, 2026-12-23: "remove the cert commands from both").

### dbdatastore: keep 0, operation 2, remove 0

The program is also the runtime a Runner starts (`dbdatastore --runner`); CLI-4 replaces that entry.

Operation:

- `model put` [person, tests]: AGENTTOOLS-8, the Workspace's store project (its check runs in process already).
- `storage create` [person]: the Runner task `deploy` of the model's package, from the store project's Deploy tab.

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

`dbdatakit-taskhost` (the Runner's task host), `dbdata-updater` (the upgrade helper) and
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
| CLI-8 | An integration's tests in the Workspace, as CLI-P35 decides: with A, nothing is left and the row goes when the owner answers; with B, **Run the tests** stages the project's tests as a test task on a Runner in a non-production channel through the console and shows the run's result in the Workspace, until SANDBOX-6 runs them in the Workspace's sandbox. The build is done: the Workspace compiles csx and compiled integrations in its own process with `DbDataKit.Runner.Packaging`, runs none of the author's code, starts no `dbdatakit-runner` and no `dotnet`, and every NuGet restore of the Workspace (integrations, a sync draft's libraries and drivers) goes through its outbound gate as `nuget.restore` | none | S | with B: a test script that writes a file leaves no file on the Workspace, and its run is in the Runner's record for the `dev` channel |
| CLI-4 | The runtime packages carry a task host the Runner loads by its task protocol, not a command-line program; Build's Runner jobs leave `DbDataBuild.Cli`. With the deploy in a Runner task, the deploy guard (which calls a Gateway through `Serving.Notify`) moves behind an interface the host gives, so `DbDataKit.Build.Commands` references no Gateway client and leaves the list `Clients` of `ModuleReferenceRulesTests` and `scripts/check_module_references.py`. The task also settles again how the Workspace knows a replication set's tasks (today `replication-set-tasks.yaml` embedded in `DbDataKit.Sync.Packaging`, kept equal to the engine's job classes by `ReplicationSetTemplatesTests`) | none | L | a Runner runs a Build refresh, a Sync replication and a Store deploy from the new packages; a package with the old program is refused naming the new one |
| CLI-5 | Each verb the list marks operation is removed from its program, with no message naming its replacement, once AGENTTOOLS-7, -8 or -9 has built that operation for its area; "The commands" gives AGENTTOOLS the order of the areas | AGENTTOOLS-7, AGENTTOOLS-8, AGENTTOOLS-9 | S | per area: the verb is answered as an unknown verb, its docs and tests are gone, and the operation's test passes |
| CLI-6 | Remove `dbdatabuild` (with its TUI, `DbDataBuild.Tui`), `dbdatasync` and `dbdatastore` as programs, and the service programs' verbs "The commands" marks remove (a verb whose line names another task, goes with that task); their packaging in `dist/` (Scoop, install scripts), their docs and tests, and the shared `CertCommand` and `CertVerbs` (`Shared/src/DbDataKit.Hosting.Cli`) once no program uses them. What `DbDataKit.Build.Commands` embeds from `DbDataBuild/` (the starter templates under `DbDataBuild/templates/` and the support matrix) and Build's reference pages (`DbDataBuild/docs/reference/`) move wherever this task puts Build's docs. Build's web page goes with the program: `DbDataBuild/src/DbDataBuild.Cli/Web/`, `ToolSurface`, the page's tests (`WebServerTests`, `WebActionsTests`, `OneTimeLinkTests`, `WebApplyConformanceTests`), its Playwright suite `DbDataBuild/tests/DbDataBuild.Web.Tests` and its section of `DbDataBuild/DESIGN.md` (9.7, "The web page") | CLI-4, CLI-5, CLI-12, CLI-13, AUTHORING-33, AUTHORING-34, AUTHORING-35, AUTHORING-36 | M | `dist/` builds no package for the three; the service programs' removed verbs are answered as unknown verbs, with no `RemovedCommands` sentence; CI green |
| CLI-7 | Docs: the "Planned architecture changes" section of `docs/architecture.md` thinned as each task lands and what is built described in its place; the products' READMEs | each task | S | `check_doc_inputs.py` passes; the section lists only what is still to come |
| CLI-9 | Retire the offline verb `project publish --to gateway --out` and the per-publish adopt confirmation (adapter first: the slot bindings' tests have run) | PUBLISHING-2 | S | the verb and `adopt` are answered as unknown verbs; `gateway-publish/1` leaves `docs/formats.json` and `docs/ui-editors.md`; the Workspace's publish tests pass unchanged |
| CLI-12 | Build: `project model update` and `project update` from the catalog cache in the Workspace, the way `project import --from-cache` reads it: the mapped models are compared with the tables the cache describes, and no connection is opened. The Workspace calls both offline only today (`ProjectCommands.UpdateModels` and `UpdateProject`, through `IBuildEngine`); the other offline project verbs are called in process already, and AGENTTOOLS-8 offers them as operations | none | S | a Workspace test runs `project update` on a draft with a catalog cache and finds a mapped model that differs from its cached table, with no `dbdatabuild` on the machine and no connection opened |
| CLI-13 | Build: a Runner task for each connection verb that has none: `connection inspect`, `monitor`, `check` and `key-map show` as view tasks of the build package (beside `status` and `compare`); `connection init` (with `--upgrade`), `connection publish` and `key-map repair` as tasks of the operations package (beside `apply_plan`, `ack` and `seed`), each started by a person and recorded under their name | none | M | Build's conformance tests run each task on a Runner in the `dev` channel and the run's result holds what the verb prints; the verbs' own tests pass unchanged |
| CLI-16 | Remove the adapter of CLI-3 (Sync's libraries and a replication set's packaging moved to `Shared/src/DbDataKit.Sync.*`) and the adapter of CLI-14 (Sync's library and driver installs moved to the same libraries): the empty project `DbDataSync.Libraries`, which only passes on its reference to the shared library, is deleted; the types moved with their old namespaces take the namespace of their library (`DbDataSync.Libraries` becomes `DbDataKit.Sync.Libraries`; `ReplicationSetPackage`, its records and `RunnerTaskNames` become `DbDataKit.Sync.Packaging`; `CompiledDriverManifest` becomes `DbDataKit.Sync.Drivers.Descriptor`); `BuiltInDriverLibraries.CatalogManifestsFor`, `ProvisioningCommand.Plan` and `ScriptCommand.List`, which only call the shared code, are deleted; the libraries' tests move to `Shared/tests` | none | S | Sync's and the Workspace's tests pass with `DbDataSync.Libraries` gone and no type of `Shared/src/DbDataKit.Sync.*` in a `DbDataSync.*` namespace, in CI |
| CLI-17 | The Workspace's Build tests that run a stand-in (what is refused, copied and passed back for compile, lower, sample, lineage, import and the build) use an in-process fake `IBuildEngine` that answers the same documents, in place of the shell script `FakeBuild` behind `ScriptBuildEngine`, which starts it with `ChildProgram`; the script and `ScriptBuildEngine` are deleted. The tests' bodies do not change, and no test starts a program for Build | none | S | the Workspace's Build tests pass with no `FakeBuild` and no `ScriptBuildEngine`, on Linux, in CI |

## Needs from other subjects

- PUBLISHING-2: the per-kind routes removed and every caller on the shared route, before CLI-9.
- AGENTTOOLS-7 to AGENTTOOLS-9: the operations, built area by area in the order "The commands" gives (its last part), for CLI-5.
- AGENTTOOLS-7: the identity home's administration is an area its row does not name yet.
- CTRHOST-38: the admin commands on the local channel; CLI keeps what it moves.

## Proposed decisions

### CLI-P35: an integration's tests in the Workspace until SANDBOX-6 (awaiting the owner)

**Scenario.** Ana writes an integration in the Workspace with a test in `tests/pull.csx` and presses **Build the package**. The Workspace compiles
the code in its own process and runs none of it. The question is what happens to her test until SANDBOX-6 runs tests in the Workspace's sandbox.

- **A (built on `backup/cli-8`).** The Workspace does not run the tests. The build succeeds, and its result and the integration panel say: "The
  tests are not run here: they run the integration's code, which runs only in the Workspace's sandbox, and the sandbox is not built yet."
  SANDBOX-6 adds the test run. Nothing is built that SANDBOX-6 then deletes.
- **B (the row's interim).** **Run the tests** builds a second package holding the project's tests as a generated test task, stages it on a Runner
  in a non-production channel through the console, runs it there and shows the result in the Workspace. The test task needs
  `DbDataKit.Jobs.Testing`, which carries the Runner's engine (`RunSimulator` runs a job the way the Runner does), so the package carries the
  engine and the compiled test scripts beside the job; the Workspace screens drive the stage and the run as the Sync script test does
  (`scriptTestOnRunner.ts`). SANDBOX-6 deletes all of it.

**Recommendation: A.** B is a medium-sized build of code with a known end date, and it ships the Runner's engine inside a package. With A an author
runs no tests until SANDBOX-6; the build still checks the manifest against the job classes, which catches the most common mistake.

### CLI-P36: which compiled projects the Workspace builds (awaiting the owner)

**Scenario.** Ana's integration has `src/Orders.csproj` and `src/Pull.cs`. The Workspace has no .NET SDK and runs no MSBuild, because MSBuild runs
code of the project's own (targets, imports, analyzers). It builds the project with the csx build's compiler from the project file's settings and
every `.cs` file beside it (`docs/integrations.md`, "A compiled project").

- **A (built on `backup/cli-8`).** The project file is read for `Sdk="Microsoft.NET.Sdk"`, `TargetFramework` (`net10.0`), exact-version
  `PackageReference`s, `Using`, `ImplicitUsings`, `Nullable`, `AllowUnsafeBlocks`, `DefineConstants` and `TreatWarningsAsErrors`. Anything else
  that needs MSBuild is refused with `DBD-INT-PROJECT` naming the element and its line: `Target`, `Import`, `UsingTask`, `Choose`, a `Condition`,
  `ProjectReference`, `Reference`, `Analyzer`, `FrameworkReference`, `Compile` items, another SDK. Such a project is built where the SDK is,
  and its package is published from the Runner's Packages screen.
- **B.** The Workspace runs `dotnet publish` in the sandbox once SANDBOX gives it one with the SDK, and refuses compiled projects until then.
- **C.** A only, and no compiled projects at all: integrations are csx.

What the starter templates use: all three (the plain one, `rest-api-to-staging`, `csv-files-from-share`) are csx projects with no `.csproj`; their
code uses `System.*`, `DbDataKit.Jobs`, `DbDataKit.Jobs.Formats`, `DbDataKit.Jobs.Landing`, `DbDataKit.Transfer` and `DbDataKit.Dialect`, and no
`#r "nuget:"` line. A refusal of A never hits a template project. A hand-made project with `<Project Sdk="Microsoft.NET.Sdk">`, a
`TargetFramework`, `Nullable`, `ImplicitUsings` and `PackageReference`s (what `dotnet new classlib` writes, plus packages) builds; one that adds
`Directory.Build.props` imports, conditions or analyzers is refused.

**Recommendation: A.** It builds what a person writes for an integration, with no SDK and no author code run, and names exactly what it refuses.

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
the operating system's updates) or carry their own (self-contained: nothing to install first). Today
the packaging is `scripts/publish.sh`, `build/publish.ps1`, `package.ps1` and `requiresDotnet` in `dist.json`.

**Why here.** It is decided once the list says which programs remain: `dbdatabuild` is removed as a program, the Gateway's command line may be, and
the programs that run the services may become fewer.

**Open questions.** Which programs remain; whether an install checks for the runtime and says what to install; the download sizes either way.

## Shared areas touched

`Shared/src/DbDataKit.Authoring.Server` (the project kinds), the runtime packages and their manifests, `dist/`, `DbDataKit.slnx`, the products'
READMEs, `docs/architecture.md`, the console's docs bundle (`Shared/web/console/build/moduleDocs.mjs`, the shell's docs viewer, `scripts/check_doc_inputs.py`).
