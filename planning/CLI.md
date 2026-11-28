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
  the console's `knowledge`, `release`; and others); no list of them exists.
- INSTALLER-7 moves the admin commands of the four services onto each running service's local API; it stays as it is.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CLI-1 | The list: every noun and verb of the seven programs, each marked keep (runs or configures a service), operation (what replaces it, an AGENTTOOLS operation or a screen), or remove; who calls it today (a person, the Workspace, a Runner, CI, a test); written into this file as the tasks below, per product | none | S | the list is in this file and the owner has read it |
| CLI-2 | The Workspace calls Build in process for everything it starts `dbdatabuild` for today: create, check and package, and also compile, lower, lineage, import and sample; the engine moves to `Shared/src/DbDataKit.*` (adapter first in DbDataBuild); `BuildTool` is replaced Adapter removed by CLI-10. | CLI-1 | M | the Workspace's build-kind tests, including compile, lower, lineage, import and sample, pass unchanged with no `dbdatabuild` on the machine |
| CLI-3 | The same for Sync: the Workspace calls Sync in process for everything it starts `dbdatasync` for today, check and package, and also the script list and the provisioning plan; `SyncTool` is replaced | CLI-1 | M | the Workspace's sync-kind tests, including the script list and the provisioning plan, pass with no `dbdatasync` on the machine |
| CLI-8 | Building and testing an integration project: the Workspace compiles a csx or compiled integration in process with the shared package build library, which runs none of the author's code; Test starts the project's test task as a run on a Runner in a non-production channel and shows its result in the Workspace, until SANDBOX step 2 runs it in the Workspace's sandbox; `IntegrationProjectKind` starts no `dbdatarunner` and no `dotnet` that runs the author's code; the in-process NuGet restore takes the Workspace's outbound gate's handler (`OutboundGate.CreateHttpHandler("nuget.restore")`), so it follows the Workspace's outbound list | none | M | the Workspace's integration tests pass with no `dbdatarunner` on the machine; a test script that writes a file leaves no file on the Workspace and its run is in the Runner's record for the `dev` channel |
| CLI-4 | The runtime packages carry a task host the Runner loads by its task protocol, not a command-line program; Build's Runner jobs leave `DbDataBuild.Cli` | CLI-2 | L | a Runner runs a Build refresh, a Sync replication and a Store deploy from the new packages; a package with the old program is refused naming the new one |
| CLI-5 | Each verb the list marks operation answers with the sentence naming the operation or screen that replaced it, once AGENTTOOLS-7, -8 or -9 has built that operation for its area; the list gives AGENTTOOLS the order of the areas | CLI-1, AGENTTOOLS-7, AGENTTOOLS-8, AGENTTOOLS-9 | S | per area: the verb answers its sentence (`RemovedCommands`) and the operation's test passes |
| CLI-6 | Remove `dbdatabuild`, `dbdatasync` and `dbdatastore` as programs, and the service programs' verbs the list marks remove; their packaging in `dist/` (MSI, Scoop, install scripts), their docs and tests | CLI-2, CLI-3, CLI-4, CLI-5 | M | `dist/` builds no package for the three; the service programs' removed verbs answer with their sentence (`RemovedCommands`); CI green |
| CLI-7 | Docs: the "Planned architecture changes" section of `docs/architecture.md` thinned as each task lands and what is built described in its place; the products' READMEs | each task | S | `check_doc_inputs.py` passes; the section lists only what is still to come |
| CLI-9 | Retire the offline verb `project publish --to gateway --out` and the per-publish adopt confirmation (adapter first: the slot bindings' tests have run) | PUBLISHING-2 | S | the verb and `adopt` answer their sentence; `gateway-publish/1` leaves `docs/formats.json` and `docs/ui-editors.md`; the Workspace's publish tests pass unchanged |
| CLI-10 | DbDataBuild calls the engine in `Shared/src/DbDataKit.*` directly and the adapter of CLI-2 is deleted. | CLI-2 | S | Build's tests pass with the adapter gone, in CI |

## Needs from other subjects

- PUBLISHING-2: the per-kind routes removed and every caller on the shared route, before CLI-9.
- AGENTTOOLS-7 to AGENTTOOLS-9: the operations, built area by area in the order CLI-1's list gives, for CLI-5.
- AGENTTOOLS-13 removes `ui mcp` from every program; CLI does not repeat it.
- INSTALLER-7: the admin commands on the local API; CLI keeps what it moves.
- SAMPLEDATA: Build's seeds and generator move to `Shared/` there; their commands (`project seed`, `project sample`, `connection seed`) are listed in
  CLI-1 like the others.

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

- The command layout: which commands stay on the one program besides `<role> run` and the role's configuration (CLI-1's list decides what is
  kept at all).
- Install folders: one folder per role, so the console can still upgrade one role at a time, or one shared folder that upgrades every role on a
  machine together.
- Rules keyed on the program file: Windows Firewall, AppLocker and EDR rules by program path can no longer tell the roles apart; whether the install
  writes rules by service SID instead.
- Container images: one image with the role in an environment variable, or one image per role with only that role's plugins.


## Shared areas touched

`Shared/src/DbDataKit.Authoring.Server` (the project kinds), the runtime packages and their manifests, `dist/`, `DbDataKit.slnx`, the products'
READMEs, `docs/architecture.md`.
