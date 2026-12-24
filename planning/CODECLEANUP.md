# CODECLEANUP: code and documents left behind by the deleted servers

## Goal

No code is kept that only the deleted Build, Sync and Store servers called; the old state path is gone; no comment or document describes a deleted
server as current; what the deleted plans decided and is still true is in the product docs.

## What exists today

- `DbDataSync/architecture/` holds only two tables the tests are checked against, `staging-value-types.md` and `runner-coverage-matrix.md`.
- Source comments cite plan and slice ids of the deleted plans (`plan 33 SC23`, `28c E17`); they are history, not task ids.
  `scripts/check_old_plan_refs.py` (in CI and in CLAUDE.md's list) fails on a new one, naming the file and the line, and tolerates the ones in
  `scripts/old_plan_refs_baseline.txt`: 8,227 references in 2,722 files when it was added (Shared 1,683 files, the console 254, the Gateway 245,
  Build 177, Sync 169, the Runner 50, `docs/` 37, the Workspace 29, `.github/` 21, Store 18, `scripts/` 15, `dist/` 14, the rest 10). A file that
  drops references warns until its line is lowered; `--shrink-baseline` lowers every line to what is left. The warning is acted on: a worker or
  reviewer who sees it runs `--shrink-baseline` and commits the lowered baseline on the same branch (answer from the owner, 2026-11-28: "Warning is
  fine as long as it triggers an agent to lower the count"). The check leaves out `planning/`, the release notes (`docs/releases.md`,
  `docs/release-notes-pending.md`, `docs/release-notes/`), `docs/ci-lessons.md` (its entries are added to, never rewritten by others), the research
  notes under `DbDataBuild/docs/research/`, the scripts of earlier renames with their tests (`scripts/rename_*`), the check, its test and its baseline,
  binary files and the git history; everything else is read, `.claude/` and `DbDataSync/architecture/` included (answer from the owner, 2026-11-29:
  "Yes, keep P5 as built"). What counts as a reference (answer from the owner, 2026-11-29: "A with an open question to do the manual review
  later"): a one-letter row id (`E17`, `D8`) only after a plan number; a two- or three-letter row id alone only for the 30 prefixes the deleted plans
  used (`SC`, `GP`, `DBR`, `QE` and the rest; not `PG` or `CI`); a plan number only if a deleted plan had it. So `(plan 28c E17)`, `28c E17` and `GP16`
  fail, and `// slice E17 adds this` and `decision D8` pass. CODECLEANUP-7 to -11 also remove the lone one-letter ids they meet while rewriting a
  comment; `decision D<n>` and `13c D<n>` are CODECLEANUP-12's.
- The deleted plans held decisions that were only partly carried into product docs (git keeps them at the commit before the one that created
  `planning/`). The migration audit (signed off by the owner on 2026-11-18) traced every item: the decisions it found in no doc are now written as
  design (plan 07 in the Transfer README; plan 14a's saved queries, run records and explorer in `docs/semantic/architecture.md`; plan 15's approval rule
  in `DbDataStore/README.md`; 22a QG11 and QG13 in `docs/observability.md` and the Delivery README; 27a SD2 to SD4 in `docs/agent-tools.md`; 28c ED1 to
  ED18 and QE1 to QE12 in `DbDataRunner/README.md`; plan 32's section 12 in `docs/views.md`; 33 section 6d in `docs/architecture.md`; plan 27 section 2 and
  sections 4.4 and 4.5 in KNOWLEDGE's open designs). The decisions later work overturned were dropped by the owner on 2026-11-18 (git keeps them: 28c
  ED6, ED7, ED9, ED12, ED16 with QE6, and QE5; plan 32's decisions 2, 8 and 21; 27a SD1, SD6 and SD7); ED16's condition, the connection and usage
  inventory, is built and documented in `DbDataRunner/README.md`. The decisions that docs carried only in part (plan 27's decisions 1 to 34 and 43 to
  46, 27a SD8 to SD17 and SD23, 23a D1 to D7 and QF1 to QF10, plan 32's custom-view decisions D1 to D9, 14a D26 and 14 R2a) were read against their
  docs; what was missing is written in the Agents, Quality and Knowledge READMEs, `docs/agent-tools.md`, `docs/knowledge.md`, `docs/views.md` and
  `docs/lineage.md`, and the ones later work seems to have overturned are CODECLEANUP-P12.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CODECLEANUP-3 | The deleted servers' names left in C# code: the caller name `"Build server"` and the run record `"Ada via Main console (sent by Build server)"` in the tests of `RunnerControl.RequestedBy` (`RunOnBehalfOfTests`), `TaskExecutorTests`, `BuildOperationsTests` and `ApplyOnRunnerConformanceTests`, and `EntryAssembly = "DbDataSync.Api.dll"` in `GeneratorTests` with its golden `dev.Dockerfile`; each becomes a name that exists (a client such as `deploy-bot`, a program such as `dbdatakit-runner.dll`). The build-helper's code (`ConsoleAgents`, `ConsoleBuildAgent`, `AgentsController`, `ConsoleRelay`'s refusal, `ConsoleBuildAgentTests`, the console's `AgentsPage.tsx`, `agents.ts`, `build-helper-screens.ts`) still talks to a Build server and changes with AGENTTOOLS-8. Why not now: these are code, and the error handling of the same files was being changed when the comments and docs were cleaned; that change has landed | none | S | `git grep -n "DbDataSync.Api\|Build server\|Store server"` lists only the release notes, `docs/ci-lessons.md`, `docs/authoring-parity.md`, `DbDataBuild/docs/progress/`, `planning/`, `CLAUDE.md` and the build-helper's files |
| CODECLEANUP-7 | `Shared/` (libraries, tests and web packages): remove the old plan and row references, and rewrite or delete every comment and code doc that is out of date (a deleted server, the embedded runner, pairing by code, a route or type that no longer exists, a "not built yet" that is built); a comment keeps what it explains about the code, not where the work came from | none | L | the check's baseline has no `Shared/` entry; the Shared suites pass |
| CODECLEANUP-8 | The console (`DbDataKit/`, `Shared/web/console` if not done in CODECLEANUP-7), the Workspace (`DbDataWorkspace/`) and the Runner host (`DbDataRunner/`): as CODECLEANUP-7; and the Workspace's leftover publisher-key clean-up is deleted: `WorkspaceSecrets.PublisherKeyPrefix`, `PublishTargetsFile` and `ForgetPublisherKeysAsync`, their call in `WorkspaceServer.Build` and their test in `WorkspaceIsolationTests`; `publisher_key` leaves `WorkspaceModule`'s migrations (`Shared/src/DbDataKit.State/Workspace/WorkspaceModule.cs`), edited in place before the first stable release (owner 2026-12-23), with its comment, the README's state paragraph and `StateMoveServiceTests`' dropped-table test (it gets a module of its own); a database already at workspace version 2 is refused naming the module, and the release note says to recreate it | none | M | no baseline entry under those folders; their suites pass; nothing in the Workspace names a publisher key |
| CODECLEANUP-9 | The Gateway (`DbDataGateway/`): as CODECLEANUP-7 | none | M | no baseline entry under `DbDataGateway/`; its suite passes |
| CODECLEANUP-10 | Sync, Build and Store (`DbDataSync/` outside `architecture/`, `DbDataBuild/`, `DbDataStore/`): as CODECLEANUP-7, except the projects CLI-6 deletes (Build's command line with its TUI, `DbDataSync.Cli`, and `DbDataStore.Server`, the program `dbdatastore`) and their tests | none | M | no baseline entry under those folders; their suites pass |
| CODECLEANUP-11 | Everything else (`docs/`, `dist/`, `scripts/`, `testenv/`, `.github/`, root files): as CODECLEANUP-7; then the baseline is empty and is deleted, and the check refuses any reference | CODECLEANUP-7 to CODECLEANUP-10, CLI-6 | S | the baseline file is gone and the check passes with no exceptions |
| CODECLEANUP-12 | Docs describe the product, not decisions: what is left after the dated owner entries in `docs/` were rewritten. (1) A repository check that fails on a decision table, "Decided (owner", "(owner, <date>)" or "Default taken" under `docs/` and on `13c D<n>` in code, and passes on the repository. (2) The code comments that cite a decision of the old architecture tables (`D<n>`, `13c D<n>`; the tables are gone) point at `Design: docs/<path>.md#<anchor>`. (3) The entries of CODECLEANUP-P13, once the owner has answered it. (4) The entries for `docs/architecture.md`'s "Planned architecture changes" (entries for the open subjects TRUSTZONES, SUBSCRIPTIONS with REPORTCATALOGS and AGENTS' evaluation runs, and ACTIONS; the agents and CLI entries widened), and the CONTAINERS plan's text for the protected files (`planning/plans/CONTAINERS/DIRECTION.md`, "Text for protected files"), written once the owner approves their text. (5) The command examples in `docs/` and the READMEs that show a person typing a service's program (`dbdatakit-runner …`, `dbdatakit-gateway …`): on an install those programs are inside their containers, so each example becomes the host service's command (`dbdatakit …`, which also runs the console's commands: `docs/host-service.md`, "Other commands through the console") or the console's operation or screen. Items 4 and 5 run after the plan CONTAINERS' other tasks have landed, since those tasks write the text item 4 copies; then `planning/plans/CONTAINERS/DIRECTION.md` keeps only what is still open | none | M | the check passes on the repository and fails on each pattern in its tests; no comment cites `13c D<n>`; the owner approves the text for the protected files; no example in `docs/` or a README has a person typing `dbdatakit-<service>` |
| CODECLEANUP-18 | **Facts that are copied instead of defined once** (`docs/code-standards.md`, "One definition per fact"): sweep the repository for sets of known values written as bare literals in more than one place, as the database engine names were before `EngineNames` (`DbDataKit.Dialect.Abstractions`) and `scripts/check_engine_names.py`. Start with the likely ones: service and program names and their ids, ports (beyond what `check_default_ports.py` covers), roles, release channels, run and task states, host and container file locations, format ids, and the option values of the command lines that stay (CLI, "The commands"). For each set found, the report names where its definition is (or should be), how many copies exist in product code and in tests, and whether a check already covers it; each set worth fixing becomes a task in the subject that owns it (or here when no subject does), with a repository check that refuses new copies. This task fixes nothing itself | none | S | the report lists every set found with those counts, the new tasks are written into their subjects, and `check_plans.py` passes |

## Proposed decisions

### CODECLEANUP-P12: decisions of the deleted plans that later work seems to have overturned (awaiting the owner)

Each line is a decision of a deleted plan that no doc carries, because what was built later does something else. Example: plan 27 decided that an
agent's evaluation set runs on the runner embedded in the console; that runner was deleted, and `docs/agent-tools.md` says evaluation sets run as
Runner tasks (AGENTS-3). A reader of the old plan would expect the console to run them.

- Plan 27 decision 4 and 27a's index work: knowledge search by vectors only, with no search where an engine has no vectors, and `sqlite-vec` on
  SQLite. Built instead: the module `knowledge` searches by words on every engine, vectors are added where the engine has them, and `sqlite-vec` is
  not used (`docs/knowledge.md`).
- Plan 27 decisions 14 and 28: evaluation runs on the console's embedded runner. Planned instead: a Runner task (AGENTS-3, `docs/agent-tools.md`,
  "Where agents run").
- 27a SD17: plan 27's edits to other plans are made by the first slice that depends on each. The plans are gone, so there is nothing left to edit.
- 23a D5: checks are evaluated by a runner task `quality` of a system package. Built instead: each package evaluates the checks of the datasets it
  loads, in its own task, and there is no quality package (`Shared/src/DbDataKit.Quality.Runner/README.md`).
- 23a QF6: a bundle may pair its servers without a person, on the same machine, with the bundle token. Built instead: each service joins the console
  with a single-use join token that a person makes (`docs/install.md`).
- Plan 32 D2, its second half: live data calls from a custom view's code on the interactive screens of trusted apps. Built instead: a custom view's
  code never fetches, on any path; the host runs the declared queries and hands the rows in (`docs/views.md`, "Custom widgets on screen").
- 14 R2a: a command-line form to publish a semantic model, and a rollback from Build. Built instead: the console deploys a model to the Gateway, and
  the Gateway's route and Models screen roll it back (`docs/semantic/architecture.md`); the command lines are being removed (CLI).

Options:

- A (recommended): drop them all. Git keeps the old plans, and each line above says what replaced the decision.
- B: keep any of them as a direction, which then becomes a task of the subject that owns that part.

### CODECLEANUP-P13: doc entries that record a decision and are no longer true (awaiting the owner)

These entries were left as they are, because rewriting them as product description would describe something that is not true. Example: a reader of
`docs/serving-layer.md` is told that a structure change is approved in DbDataStore's server, which was deleted.

- `docs/serving-layer.md`, "Decisions", 2: extraction definitions come from DbDataStore's server (deleted; extraction on save is parked in
  `planning/PARKED.md`).
- `docs/serving-layer.md`, "Decisions", 3: approving a structure change stays in DbDataStore's server (deleted; a Store model's storage is
  deployed from its Workspace store project as a Runner task). Its first half, that a data change request is approved on the Gateway, is true.
- `docs/serving-layer.md`, "Decisions", 4: the rename to DbDataGateway by a script in batch 17. History, nothing to describe.
- `docs/authoring-parity.md`: the owner's rule of 2026-11-11 (no standalone screen retired before parity and a snapshot test), the hand-over of
  2026-11-14, "fail forward" of 2026-11-15 and the publish decision of 2026-11-12. The standalone screens and their servers are deleted, so the page
  measures parity with screens that no longer exist.
- `docs/ui-coverage.md`, UI06 (a shared file, so not rewritten): the secrets overview of the Sync, Build and Store servers, which are deleted;
  secrets are moving to `vault:` references (OPENBAO).
- `docs/ui-editors.md` (a shared file, so not rewritten): the dated notes of the rows for documents (`owner, 2026-11-09`), Postgres wire and XMLA
  (`owner 2026-11-09`), knowledge items (`the owner's hold of 2026-11-08`), data source grants (`owner decision of 2026-11-08`), the serving policy
  (`owner decision of 2026-11-09`) and the glossary (`Held by the owner (2026-11-08)`). The facts are true; only the dates and owner notes go.
- `docs/semantic/unifying-models-and-semantic-models.md`: a proposal asked for on 2026-10-31, not a description of the product.
- `docs/branch-cleanup.md`: the owner's approvals of 2026-11-07 and 2026-11-17 to delete branches. A record of what was done, not of the product.

Options:

- A (recommended): drop the serving-layer entries and the branch-cleanup record; delete `docs/authoring-parity.md`; move the unifying proposal into
  SEMANTICS' open designs; let the next worker on each shared file remove the dates and owner notes from its rows.
- B: rewrite each entry to describe the product as it is now, keeping every page.

## Needs from other subjects

- SANDBOX-26: the package manifest key `built_against.kit` is the last bare "kit" in code; `scripts/kit_name_baseline.txt` tolerates it in the
  files that read, write, show or test it, and `scripts/check_kit_name.py` asks for each of those lines to go once the key is `jobs`.

## Open designs

### A manual review of the ids the old-plan check does not count

Wanted later (owner, 2026-11-29). The check counts a lone one-letter row id (`E17`, `D8`) only after a plan number, so a comment such as
`// slice E17 adds this` passes. Once CODECLEANUP-7 to -11 have emptied the baseline, every remaining `[A-Z][0-9]+` in code, comments and docs is
listed and reviewed by hand, each either a leftover plan id (removed) or something else (left). **Open questions:** whether the review's result
becomes a wider pattern in the check or a list of allowed ids; which task carries it.

## Shared areas touched

- `DbDataKit.State`, `DbDataKit.State.Engines`, `DbDataKit.Scheduling`, `DbDataKit.Web` (`SessionAuthRegistration.cs`), `DbDataKit.Lineage`.
- `DbDataKit.slnx` (removed test files only), `scripts/old_plan_refs_baseline.txt`, `scripts/product_name_baseline.txt`.
