# CODECLEANUP: code and documents left behind by the deleted servers

## Goal

No code is kept that only the deleted Build, Sync and Store servers called; the old state path is gone; no comment or document describes a deleted
server as current; what the deleted plans decided and is still true is in the product docs.

## What exists today

- The old state path: `StateSchema`, `SchemaVersion`, `user_version` handling and the older stores (`UserStore`, `SessionStore`, `InviteStore`,
  `OneTimeValues`, the legacy `NotificationStore`) are still in `DbDataKit.State`, `DbDataKit.Scheduling` and `DbDataKit.State.Engines`
  (`StateSchema.cs`, `StateDatabase.cs`, `StateOpener.cs`, `JobStateStore.cs`, `WorkQueueSchema.cs`, the snapshot reader and writer).
  `SessionAuthRegistration.cs` says the older stores stay "for the identity home, Sync".
- Code with no caller outside tests: `LineageKeeper` (`DbDataKit.Lineage`), `SyncLineageRuns`, `LocalRunnerState` and `IInitialLoadEnqueuer`
  (`DbDataSync.State`).
- `DbDataSync/architecture/`: 384 files of phase notes and designs that describe the Sync server (`DbDataSync.Api`) as current.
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
  inventory, is built and documented in `DbDataRunner/README.md`. What is left is CODECLEANUP-5.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CODECLEANUP-1 | Delete the old state path (adapter first: every product opens its state through modules) and fix the `SessionAuthRegistration.cs` comment | none | M | nothing references `StateSchema`, `SchemaVersion` or the older stores; the module tests pass on SQLite, SQL Server and PostgreSQL |
| CODECLEANUP-2 | Delete `LineageKeeper`, `SyncLineageRuns`, `LocalRunnerState` and `IInitialLoadEnqueuer` with their tests, and the comments that name them | none | S | the solution builds; the Lineage and Sync State suites pass; `git grep` finds none of the four names |
| CODECLEANUP-3 | Comments and docs that describe a deleted server as current: rewrite or remove them (outside `DbDataSync/architecture/`) | none | S | `git grep -n "DbDataSync.Api\|Build server\|Store server"` outside history files lists only the release notes |
| CODECLEANUP-4 | `DbDataSync/architecture/` is deleted except `staging-value-types.md` and `runner-coverage-matrix.md`, which the Transfer README and Sync's docs cite | none | S | the folder holds only those two files, and `check_docs_commands.py` passes |
| CODECLEANUP-5 | The decisions of the deleted plans that a product doc carries only in part: check each against the doc and write what is missing as design (what it does, why, an example), never as a list of decisions: plan 27 section 8's decisions 1 to 34 and 43 to 46 (agents, integrations, chunking) against `docs/agent-tools.md`, `docs/agents/`, `docs/integrations.md` and `docs/knowledge.md`; 27a SD8 to SD17 and SD23 against the same docs; 23a's decisions D1 to D7 and QF1 to QF10 against `Shared/src/DbDataKit.Quality/README.md`; plan 32's custom-view decisions D1 to D9 against `docs/views.md`; 14a D26 and 14's R2a against `docs/semantic/`. A decision that later work seems to have overturned is never dropped: it goes to the owner as a proposed decision of this subject | none | M | checked by hand (it is prose): each decision read against its doc; the commit lists each one as carried (with the doc and section) or as a new proposed decision |
| CODECLEANUP-7 | `Shared/` (libraries, tests and web packages): remove the old plan and row references, and rewrite or delete every comment and code doc that is out of date (a deleted server, the embedded runner, pairing by code, a route or type that no longer exists, a "not built yet" that is built); a comment keeps what it explains about the code, not where the work came from | CODECLEANUP-5 | L | the check's baseline has no `Shared/` entry; the Shared suites pass |
| CODECLEANUP-8 | The console (`DbDataKit/`, `Shared/web/console` if not done in CODECLEANUP-7), the Workspace (`DbDataWorkspace/`) and the Runner host (`DbDataRunner/`): as CODECLEANUP-7; and the Workspace's leftover publisher-key clean-up is deleted: `WorkspaceSecrets.PublisherKeyPrefix`, `PublishTargetsFile` and `ForgetPublisherKeysAsync`, their call in `WorkspaceServer.Build` and their test in `WorkspaceIsolationTests`; `publisher_key` leaves `WorkspaceModule`'s migrations (`Shared/src/DbDataKit.State/Workspace/WorkspaceModule.cs`), edited in place before the first stable release (owner 2026-12-23), with its comment, the README's state paragraph and `StateMoveServiceTests`' dropped-table test (it gets a module of its own); a database already at workspace version 2 is refused naming the module, and the release note says to recreate it | CODECLEANUP-5 | M | no baseline entry under those folders; their suites pass; nothing in the Workspace names a publisher key |
| CODECLEANUP-9 | The Gateway (`DbDataGateway/`): as CODECLEANUP-7 | CODECLEANUP-5 | M | no baseline entry under `DbDataGateway/`; its suite passes |
| CODECLEANUP-10 | Sync, Build and Store (`DbDataSync/` outside `architecture/`, `DbDataBuild/`, `DbDataStore/`): as CODECLEANUP-7, except the projects CLI-6 deletes (Build's command line with its TUI, `DbDataSync.Cli`, and `DbDataStore.Server`, the program `dbdatastore`) and their tests | CODECLEANUP-5 | M | no baseline entry under those folders; their suites pass |
| CODECLEANUP-11 | Everything else (`docs/`, `dist/`, `scripts/`, `testenv/`, `.github/`, root files): as CODECLEANUP-7; then the baseline is empty and is deleted, and the check refuses any reference | CODECLEANUP-7 to CODECLEANUP-10, CLI-6 | S | the baseline file is gone and the check passes with no exceptions |

| CODECLEANUP-12 | Docs describe the product, not decisions: the dated owner entries left in `docs/` (8 in `serving-layer.md`, a few in six other pages; the decision tables of `architecture.md` are gone, their facts written where each part is described) rewritten as how the product works, with the skill `product-docs`; an entry that is no longer true is listed for the owner instead of rewritten; an entry that is a direction not yet built (or built in part) goes to "Planned architecture changes" of `docs/architecture.md`, marked Planned or In progress, with the subject that carries it (`planning/ROLES.md`, "Architecture directions"); the open subjects that change the architecture and have no entry there yet get one; the code comments that cite a decision of the old architecture tables (`D<n>`, `13c D<n>`; the tables are gone) point at `Design: docs/<path>.md#<anchor>` | CODECLEANUP-5 | M | a repository check fails on a decision table, "Decided (owner", "(owner, <date>)" or "Default taken" under `docs/` and on `13c D<n>` in code, and passes on the repository |
| CODECLEANUP-13 | The old "unit" name of Sync's state table is gone: the position log is the only name. Delete the check for a table under the old name (`TargetPositionLog.OldQualified`, its exists query and the refusal that names it), its test in `TargetPositionLogTests.cs`, and the history in `DbDataSync/docs/replication-concepts.md` ("it was the 'unit' table"); no code, doc or message says "unit" for the state table (the `docs/ci-lessons.md` entry that names it is reviewed in CODECLEANUP-14) | none | S | `git grep -i "unit table\|dbdatasync.unit\|SYNC_UNIT\|OldQualified"` finds only that ci-lessons entry; Sync's driver tests pass |
| CODECLEANUP-14 | Names that the environment variable rename (prefixes `DBDATASYNC_`, `DBDATABUILD_` and the others to `DBDATAKIT_`) rewrote but that are not environment variables: the list is CODECLEANUP-P11, and the editors' theme name is fixed. Left: the owner answers each item of CODECLEANUP-P11, and the items the owner names are fixed | none | S | the owner has answered each item of CODECLEANUP-P11; the fixes' tests pass |
| CODECLEANUP-18 | **Facts that are copied instead of defined once** (`docs/code-standards.md`, "One definition per fact"): sweep the repository for sets of known values written as bare literals in more than one place, as the database engine names were before `EngineNames` (`DbDataKit.Dialect.Abstractions`) and `scripts/check_engine_names.py`. Start with the likely ones: service and program names and their ids, ports (beyond what `check_default_ports.py` covers), roles, release channels, run and task states, host and container file locations, format ids, and the option values of the command lines that stay (CLI, "The commands"). For each set found, the report names where its definition is (or should be), how many copies exist in product code and in tests, and whether a check already covers it; each set worth fixing becomes a task in the subject that owns it (or here when no subject does), with a repository check that refuses new copies. This task fixes nothing itself | none | S | the report lists every set found with those counts, the new tasks are written into their subjects, and `check_plans.py` passes |

## Proposed decisions

### CODECLEANUP-P11: the names the environment variable rename rewrote that are not environment variables (awaiting the owner)

The rename of every product prefix to `DBDATAKIT_` was a text replacement, and `scripts/check_env_names.py` refuses an old prefix anywhere, so a
few names that are not variables took the new prefix. A search of the rename's commits and of the names that have the prefix today found these.
Each item has options and a recommendation.

1. **Sync's position log on an Oracle target** is the table `DBDATAKIT_SYNC_POSITION_LOG` (`TargetPositionLog.Qualified`,
   `Shared/src/DbDataKit.Sync.Drivers.Abstractions/TargetPositionLog.cs`). It was `DBDATASYNC_UNIT`, then `DBDATAKIT_SYNC_UNIT` to pass the check,
   then the position log. On SQL Server and PostgreSQL the table is `dbdatasync.position_log`. Oracle keeps a replication's state on the Runner only
   (`DbDataSync/docs/replication-concepts.md`), so no pass creates this table today.
   - A (recommended): keep `DBDATAKIT_SYNC_POSITION_LOG`. The name carries the suite's name, nothing creates it, and the check needs no exception.
   - B: `DBDATASYNC_POSITION_LOG`, matching the schema `dbdatasync` of the other engines; `check_env_names.py` then needs an exception for it.
   - C: delete the Oracle and MySQL parts of `TargetPositionLog`, since those engines never keep the position log; the name goes with them.
2. **The editors' colour theme** in the web shell was the constant `DBDATASYNC_THEME` with the Monaco theme name `dbdatasync`; the rename made the
   constant `DBDATAKIT_SYNC_THEME`. Every editor of the console and the Workspace uses it, not only Sync's.
   - A (built, recommended): the constant is `EDITOR_THEME` and the theme name `dbdatakit` (`Shared/web/shell/src/components/code/monacoSetup.ts`).
     Nobody sees the name; the colours are unchanged.
   - B: put back `DBDATAKIT_SYNC_THEME` and `dbdatasync`.
3. **An example in the update tools' README** fills `DBDATAKIT_SIGNING_KEY` from the GitHub secret `secrets.DBDATAKIT_SIGNING_KEY`
   (`Shared/src/DbDataKit.Update.Tools/README.md`); it was `secrets.DBDATA_SIGNING_KEY`. The secret's name in GitHub is the reader's choice.
   - A (recommended): keep it; the example names the secret after the variable it fills.
   - B: name it for what it is, `secrets.RELEASE_SIGNING_KEY`.
4. **The `docs/ci-lessons.md` entry on `test_check_env_names`** says "the table is now `DBDATAKIT_SYNC_UNIT`"; that table is gone, and the Oracle
   table is `DBDATAKIT_SYNC_POSITION_LOG`. Its advice, to name such an identifier `DBDATAKIT_<what>`, holds while the check exists.
   - A (recommended): change only the parenthesis to "(the Oracle table of Sync's position log is `DBDATAKIT_SYNC_POSITION_LOG`)". Entries in that
     file are added to, never rewritten by others, so this one needs the owner's word.
   - B: keep the entry as it is, as the record of what happened.
5. **Whether `scripts/check_env_names.py` and its tests are still needed.** An old name stays only in the files the check exempts (release notes,
   the table of old test variables, the rename scripts).
   - A (recommended): keep it. It takes about a second, and it stops an old name from coming back from an old branch, a copied example or an
     agent's memory.
   - B: delete it with its tests and its entry in CLAUDE.md's "before you push" list.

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
- `DbDataKit.slnx` (removed test files only), `scripts/old_plan_refs_baseline.txt`, `scripts/product_name_baseline.txt` and `scripts/check_docs_commands.py` if `DbDataSync/architecture/` goes.
