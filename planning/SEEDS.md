# SEEDS: reference data kept in a project and deployed with its version

## Goal

Real rows that every channel needs (country codes, units of measure, a status list, a mapping table) are kept in a project under version control,
published with its version and loaded by the Runner into the target when the version is deployed, the same in every channel, `prod` included. They are
not sample data (SAMPLEDATA): sample data is made up for authoring and testing and is never published. The two are built the same way (answer from the
owner, 2026-11-28: "Yes to the reference data subject, but I'd like to make sure it doesn't change designs significantly from the sample data, since
implementation overlaps considerably. We should also call it seeds for consistency"): the same query format, the same layout and the same shared runner,
so a seed differs from a sample only in where it lives and that it is published and deployed.

## What exists today

- Nothing deploys rows with a project. Build's `seeds/` folder today holds sample queries; it becomes SAMPLEDATA's `samples/` folder as a clean break
  with no message (answer from the owner, 2026-11-28: "Clean break, there are no real projects yet"), and `seeds/` then means reference data.
- SAMPLEDATA's format and layout, which seeds share: one DuckDB query per table at `<folder>/<schema>/<table>.sql`, the variables `seed` and `scale`,
  the macros `rnd` and `pick` in `<folder>/macros.sql`, or a table's rows in the table file
`<folder>/<schema>/<table>.yaml` (SAMPLEDATA, "The table file"), data files of any format DuckDB reads under `<folder>/files/`, a query reading them by a
  relative path; the runner moves to `Shared/` (SAMPLEDATA).
- **The seed loader** (`Shared/src/DbDataKit.SampleData/README.md`, "Seeds"): `Seeds.Load` and `Seeds.Run` read and run a project's `seeds/` in
  DuckDB under the sample run's settings (no extension, no file outside `seeds/`, a warning for a file over 10 MB) and refuse, naming the file, a
  seed that reads `seed` or `scale`, a table file with `hints:`, a seed whose table is not in the model or has no key there, a query whose columns
  differ from the model, and repeated or missing keys. `SeedTarget.PlanAsync` counts a load's inserts, updates and deletes per table without
  changing the target (what SEEDS-4 shows); `SeedTarget.ApplyAsync` makes the target tables match by key in one transaction, through the caller's
  `WriteGate`, on DuckDB, SQL Server and PostgreSQL. A load that would delete more of a table's rows than the seed's delete guard allows (by default half;
  `seeds/delete-guards.yaml` sets a seed's guard in the shape of Sync's reconcile guard) is refused, naming the seed's file, its table and the counts,
  unless the caller names the seed as confirmed. The caller passes the model's tables as `TableShape`s, a gate over the target's connection and
  its dialect; the target tables already exist. It reuses SAMPLEDATA's loader and runner (`TableQueryLoader`, `TableQueryRunner.SettingsFor`,
  `TableQueryData`, `TableFile`) and Transfer's staging, `key_reconcile_delete` and the staged update and insert of `ScopedStatements`. Seed
  queries are author SQL, contained by DuckDB's own settings as sample queries are, with no SANDBOX step: in our own DuckDB, with external access
  and extensions off, file reads limited to `seeds/`, the settings locked, and no login or address of the target.
- **Build projects** (`DbDataBuild/src/DbDataBuild.Sample/SeedLoad.cs`): a seed fills a mapped model (its declared columns, and its grain as the key).
  `SeedLoad.Run` refuses a seed of a table that is no mapped model and runs the seeds; `SeedLoad.On` keeps the seeds of one connection (the mapped
  model's `connections`, else the project's defaults); `SeedLoad.LoadAsync` takes them, the mapped models and a write gate on the connection, creates
  a seed table the connection lacks from its mapped model, and loads with `SeedTarget`. The operations package carries `seeds/` and has a manual
  task `seeds` (input `connection`, dry-run capable; `SeedsJob`) that calls it in the task process with the slot's write login and the project's
  `seeds/delete-guards.yaml`. Nothing starts it
  when a version is deployed (under "Needs from other subjects"). `SeedsOnRunnerConformanceTests` loads two published versions on SQL Server and
  PostgreSQL.
- **Store projects**: a model's package carries `seeds/<model>/`, `seeds/macros.sql`, `seeds/delete-guards.yaml` and `seeds/files/` under `files/seeds/`
  (`ModelSeeds.FilesOf`, written by the Workspace's store kind). The model's `deploy` task loads them after it creates or expands the tables, through
  the loader the `dbdatastore` runtime sets (`StoreSeeds`, `DbDataStore/src/DbDataStore.Server`), and its report's `seeds` lists what each seed
  changed. The loader applies the project's delete guards and keeps the target's version column (`SeedLoadOptions`). The Store's runtime and zip carry the DuckDB engine.
  `StoreSeedsDeployTests` loads two versions on SQL Server and PostgreSQL. The Workspace's Deploy tab of a store project shows nothing of
  `deploy-report.seeds` yet (SEEDS-4).
- On SQL Server the staging table takes the target columns' collations, so a Build table (`Latin1_General_100_CI_AS`) loads without a collation
  conflict against `tempdb`'s default.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| SEEDS-4 | An editor screen: a Seeds tab in the build and store project Designers lists each seed with its table and rows (in `@dbdatakit/data-grid`'s grid, a `.yaml` seed edited with its table-file editor, as the Workspace's Files opens it), runs a seed to preview what a deploy would load, and shows the deploy's planned inserts, updates and deletes against a channel. | none | M | a browser story adds a seed, previews it and sees the planned changes, in CI |
| SEEDS-5 | **The seed delete guard on the deploy's screen and in the `seeds` task (low priority):** the deploy's review (SEEDS-4) highlights a seed whose load the guard refuses (`SeedChanges.GuardRefuses` from `SeedTarget.PlanAsync` with `SeedLoadOptions`) and asks for a confirmation of that seed, the same in every channel, and passes it as `SeedLoadOptions.Confirmed`; the operations package's task `seeds` (`SeedsJob`) takes the confirmation as an input naming the confirmed seeds' tables, and the Store model's `deploy` task the same. The guard itself is built: `SeedGuards` reads `seeds/delete-guards.yaml`, and a load past a guard throws `SeedDeleteGuardException` naming the file, the table and the counts (`Shared/src/DbDataKit.SampleData/README.md`, "Seeds") | SEEDS-4 | S | SEEDS-4's screen test shows the highlight and loads the seed once confirmed; a run of the task `seeds` with that input loads a seed its guard refuses, on SQL Server and PostgreSQL |

## Proposed decisions

### SEEDS-P3: a seed's delete guard is set in `seeds/delete-guards.yaml` (default, awaiting the owner)

**Context.** A seed is a `.sql` query or a `.yaml` table file, so a query has no YAML file of its own to hold a guard.

**Scenario.** Ana wants the load of `ref.country` refused when it would delete more than a fifth of its 250 rows.

**Options.**

1. As built (the default): one file for the project's seeds, `seeds/delete-guards.yaml`, one entry per table:
   `ref.country: {mode: ratio, maxRatio: 0.2}`. A load that would delete 60 of the 250 rows is refused.
2. A `deleteGuard:` key inside the seed's table file: only `.yaml` seeds can have a guard other than the default.
3. A key on the table in the model (a build project's source, a store project's entity).

**Recommendation.** Option 1: every seed, query or rows, sets its guard the same way, and the model formats do not change.

### SEEDS-P4: the seed guard reuses Transfer's guard type and reads Sync's YAML shape with its own reader (default, awaiting the owner)

**Context.** The task asked to reuse the guard's types and YAML converter. Sync's `DeleteGuard` records and `DeleteGuardYamlConverter` live in
`DbDataKit.Sync.Core`, which `DbDataKit.SampleData` does not reference; Transfer's `DeleteGuard` is in `DbDataKit.Transfer`, which it does.

**Scenario.** Ana writes `ref.status: {mode: none}` in `seeds/delete-guards.yaml`, as she would write a replication's reconcile guard in Sync.

**Options.**

1. As built (the default): the file has Sync's YAML shape, read by `SeedGuards` (about 40 lines) into Transfer's `DeleteGuard`. Sync's converter
   and the seed reader may drift apart.
2. Move Sync's guard records and converter to a shared library both reference (beside Transfer's guard, `DbDataKit.Transfer.Abstractions`), and read
   the seed file with them: one reader, one set of messages.

**Recommendation.** Option 2 as its own task in the subject that owns Sync's guard, with option 1 until then.

### SEEDS-P5: an empty target table passes any seed guard (default, awaiting the owner)

**Context.** The guard compares the rows a load deletes with the rows the table holds.

**Scenario.** A deploy loads `ref.country` into a new channel whose table is empty, then a later deploy loads a seed with fewer rows.

**Options.**

1. As built (the default): a table with no rows passes any guard, as Sync's and Transfer's guards do; the first deploy loads with no confirmation.
2. The same, and a seed that would empty a table that holds rows is always refused until confirmed, whatever its guard says (`mode: none` included).

**Recommendation.** Option 1: the guard means the same in the three places it is used.

### SEEDS-P7: a Build project's seeds load as a task of their own, after the plan is applied (default, awaiting the owner)

**Context.** A version whose only change is a seed row plans nothing, so no plan is applied.

**Scenario.** Version 12 adds `MX` to `seeds/ref/country.yaml`. The deployer runs `apply_plan` ("Nothing to do"), then `seeds`, which inserts `MX`.

**Options.**

1. As built (the default): the operations package's task `seeds` loads the seeds and nothing else; `apply_plan` does not load them. A failed seed
   load leaves the structure as the apply left it; the load itself is one transaction.
2. `apply_plan` also loads the seeds after a successful apply, and when nothing is planned.

**Recommendation.** Option 1, with the deploy flow (AUTHORING-1) running `seeds` after `apply_plan`, so a person can also reload the seeds alone.

### SEEDS-P8: a seed table the connection lacks is created by the seed load (default, awaiting the owner)

**Context.** Build's deploy does not create mapped models: they are tables that exist. The subject says a seed table "is created by the same deploy
that creates the project's other tables".

**Scenario.** `ref.country` is a mapped model with a seed and no table yet. `seeds` runs `CREATE SCHEMA ref` and `CREATE TABLE ref.country (...)` from
the mapped model, then inserts 250 rows. A table that exists is not altered: a column the model added is a failed insert naming the seed.

**Options.**

1. As built (the default): the seed load creates a missing seed table from its mapped model; the planner never plans it.
2. The planner plans a mapped model that has a seed as it plans a built table (create, expand), and the seed load only loads rows.

**Recommendation.** Option 2 in the long run, since a model change then reaches the seed table through the reviewed plan; option 1 until then.

### SEEDS-P9: a Build seed belongs to the connections of its mapped model (default, awaiting the owner)

**Scenario.** `ref.country` is a mapped model with `connections: [sqlserver]`. `seeds` with `connection: postgres` loads nothing and says "No seed
fills a table on `postgres`". Every seed of the project still runs and is checked on every load, whichever connection, so a seed may read another.

**Options.**

1. As built (the default): the mapped model's `connections`, else the project's default connections.
2. A seed names its connections itself (a key in its table file, or a file beside the seeds).

**Recommendation.** Option 1: the table is where its model is.

### SEEDS-P10: a dry run of `seeds` without the write login lists the seeds (default, awaiting the owner)

**Scenario.** A dry run of `seeds` on a channel whose slot has no write login runs and checks the seeds and lists each with its rows. With the login,
it counts the inserts, updates and deletes in a transaction it rolls back, and a table it would create counts every row as an insert.

**Options.**

1. As built (the default).
2. A dry run without the write login fails, naming the missing login.

**Recommendation.** Option 1: the seeds are checked before anyone binds a login.

### SEEDS-P11: a Build seed load writes no tracking record (default, awaiting the owner)

**Scenario.** `seeds` loads three rows into `ref.country`. The run's log and the statement log (in the run's scratch folder) show it; Build's
tracking tables (`migration_log`, `ddl_log`) have no row of it, and the table it created is in no `ddl_log` row.

**Options.**

1. As built (the default): no tracking record.
2. A seed load writes an event in the tracking tables, as an apply does, naming the person the run is for, the version and the counts.

**Recommendation.** Option 2 as a later task, so the console's history of a connection shows when its reference data changed.

### SEEDS-P12: a store project's seeds are `seeds/<model>/<entity>.yaml|.sql` (default, awaiting the owner)

**Scenario.** `seeds/ref/status.yaml` with `columns: [code, label]` fills the entity `status` of the model `ref`. Each model's package carries its
own folder plus `seeds/macros.sql` and `seeds/files/`. A deploy to another schema (the `schema` input, an instance in its own schema) loads the same
seeds there; a seed query that reads another seed's table as `ref.<entity>` then reads the wrong name.

**Options.**

1. As built (the default): the folder is the model's name, the file the entity's name.
2. The folder is the schema the model deploys to.

**Recommendation.** Option 1: a model's name does not change with where it is deployed.

### SEEDS-P13: a seed write keeps the Store's version column (default, awaiting the owner)

**Scenario.** Version 2 of the project relabels `done` as `Finished`. The deploy updates the row and its `_version` goes from 1 to 2; an inserted row
gets `_version = 1`; an unchanged row keeps its version.

**Options.**

1. As built (the default).
2. Every row a seed load writes gets a new version, changed or not.

**Recommendation.** Option 1: a reader that caches by version refetches only what changed.

### SEEDS-P14: a seed write has no audit row and no model rules (default, awaiting the owner)

**Scenario.** A seed loads `status` rows. No `_audit` row is written, and the write path's checks (ranges, patterns, approval) do not run.

**Options.**

1. As built (the default): the rows go in by key as the project has them.
2. Load through `DbDataKit.Store`'s write path as the actor "deploy", which writes the audit rows and checks the rules, at the cost of one write per row.

**Recommendation.** Option 1: the project's history is the record of a seed's change.

### SEEDS-P15: seeds of a dated entity, or of a model whose instances share tables, are refused (default, awaiting the owner)

**Scenario.** `seeds/ref/price.yaml` for an effective-dated `price` (a key has several rows) fails the deploy, naming the file. A model with
`instances: column` (every key starts with `_instance`) fails the same way.

**Options.**

1. As built (the default): both refused.
2. A dated entity's seed supplies every dated row; an instance's seeds are loaded once per instance.

**Recommendation.** Option 1 until a project needs either.

### SEEDS-P16: a store model's seeds load in their own transaction after its tables (default, awaiting the owner)

**Scenario.** A deploy creates `ref.status`, then a seed row breaks a constraint. The table stays created, the run fails, and its report step is not
recorded. A deploy that is blocked (a change it does not make) loads no seed.

**Options.**

1. As built (the default).
2. Tables and seeds in one transaction, so a failed seed load also undoes the create or expand.

**Recommendation.** Option 1: a large expand does not wait on the seeds, and a deploy run again loads them.

### SEEDS-P17: the statement log of a Store seed load is kept in memory only (default, awaiting the owner)

**Scenario.** A deploy loads seeds. The statements go to an in-memory log that is dropped when the task ends; the run's report has the counts only.

**Options.**

1. As built (the default): the deploy task keeps no statement log today.
2. The statement log is written to the run's scratch folder, as Build's `seeds` task writes it.

**Recommendation.** Option 2, together with the Store deploy's own statements.

### SEEDS-P18: the Store's seed loader lives in the `dbdatastore` program beside the runtime's entry (default, awaiting the owner)

**Context.** `dbdatastore` is removed as a program (`docs/architecture.md`, "Planned architecture changes"); CLI-4 replaces its runtime entry with a
task host. The loader, `StoreSeeds`, is in `DbDataStore/src/DbDataStore.Server`, beside `StoreRunnerEntry` and `StoreGrantConnections`, because
`DbDataKit.DataModel.Runner` is referenced by the Workspace's serving module and must not reach DuckDB (`ModuleReferenceRulesTests`).

**Options.**

1. As built (the default): the loader moves with the runtime's entry when CLI-4 builds the task host.
2. Move it now to a library of its own under `Shared/src` (`DbDataKit.DataModel.Seeds`, referencing `DataModel.Runner` and `SampleData`).

**Recommendation.** Option 1: one move for the runtime's code, made by CLI-4.

## Open designs

### Seeds, deployed with the project

**What.** A project has a `seeds/` folder in SAMPLEDATA's layout: `seeds/<schema>/<table>.sql`, `seeds/macros.sql`, `seeds/files/`. Publishing a
version includes it; deploying the version to a channel runs each seed query and loads its rows into the target table. Example: a build project keeps
`seeds/ref/country.sql` as `select * from read_csv('seeds/files/country.csv')` (250 rows); publishing version 12 with a new row and deploying it to
`prod` loads that row, and a model that joins to `ref.country` reads the same rows in every channel. **The seed owns the whole table** (answer from
the owner, 2026-11-28: "Yes, the seed owns the whole table"): a deploy makes the target table match the seed exactly, inserting new rows, updating
changed ones by key and deleting rows no longer in the seed; the project is the one source of truth for a seed table, and a table people also edit in
the target is Store data, not a seed. **The structure comes from the model** (answer from the owner,
2026-11-28: "Yes, structure comes from the model"): a seed only supplies rows; its table's columns, types and key are the project's model (a build
project's source with its declared columns and grain, a store project's entity, a sync project's replication target table), so the key of the match
is always known and the table is created by the same deploy that creates the project's other tables. A deploy fails, naming the table and the
column, when the query's columns differ from the model, and refuses a seed with no table in the model. **A seed query does not read `seed` or `scale`**: one that does is refused, naming the file. A demo project deployed to try or test the
product makes its generated rows through a sample deployment (SAMPLEDATA, "Sample deployments"), which loads the version's `samples/` and takes
`seed` and `scale` when deploying (answer from the owner, 2026-11-28: "Yes, record it as a sample deployment", replacing the earlier answer "I think
we should allow them but warn. They would be useful for sample projects that can be deployed and used for testing the product"). **Build and store projects have seeds, sync projects do not** (answer from the owner, 2026-11-28: "That seems reasonable"): a sync
project's tables are filled by its replication, which owns their rows, so a seed owning the whole table would fight it; reference data a replication
needs comes from its source system or from a build or store project. **A sample query may read a seed table** (answer from the owner, 2026-11-28:
"Yes, sample queries can read seed tables"): the sample runner loads the seeds first, then the samples, so generated orders pick real country codes
from `ref.country` and never fail a join on a code that does not exist.

## Needs from other subjects

- SAMPLEDATA: the shared runner, format and layout in `Shared/` (its move of Build's seeds and generator).
- AUTHORING-1: when the control service deploys a Build version to a channel, it runs the operations package's task `seeds` after `apply_plan` (also
  when nothing is planned), and the Runs tab offers `seeds` with its input `connection`. Today nothing runs the seed load when a version is deployed.

## Shared areas touched

- The shared sample runner (SAMPLEDATA), the publishing of a project's version (PUBLISHING), the Runner's deployment of a version (RUNNER), Build's
  `DESIGN.md` 15.6.
