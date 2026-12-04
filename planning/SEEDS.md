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
  changing the target (what a deploy's dry run shows); `SeedTarget.ApplyAsync` makes the target tables match by key in one transaction, through the caller's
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
  `StoreSeedsDeployTests` loads two versions on SQL Server and PostgreSQL. `ModelSeedSet` (`DbDataKit.SampleData`) picks a model's own seeds and
  their tables' shapes, for the deploy and for the Workspace.
- **The Seeds tab** (`DbDataWorkspace/README.md`, "A project's seeds"): a build or store draft's tab lists each seed with its table, row count, key,
  delete guard and first rows in the grid, run in the Workspace server as a deploy runs them (`WorkspaceSeeds`, route `POST .../{id}/seeds`, relayed
  by the console), and adds a seed for a table of the model. A store project's model `deploy` dry run on a Runner's channel lists each seed's planned
  inserts, updates and deletes there and on the Deploy tab. A build project's planned changes are not shown yet (SEEDS-4).
- On SQL Server the staging table takes the target columns' collations, so a Build table (`Latin1_General_100_CI_AS`) loads without a collation
  conflict against `tempdb`'s default.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| SEEDS-4 | The Seeds tab shows a build project's planned inserts, updates and deletes against a channel (a store project's are shown: the model's `deploy` dry run lists `deploy-report.seeds` on the Seeds and Deploy tabs). It needs the operations package built and deployed by the Workspace and the console (AUTHORING-1), a run of its task `seeds` as a dry run from the console (`/api/deploys/{id}/runs` passes no dry run to the Runner today), and a step from `SeedsJob` that records each seed's counts (it logs them only as lines today); the tab then starts that dry run on a channel and lists the counts as the store project's does | AUTHORING-1 | M | the browser story `workspace-seeds.spec.ts` gains a build project that previews a seed and sees its planned changes on a channel, in CI |
| SEEDS-5 | **The seed delete guard on the deploy's screen and in the `seeds` task (low priority):** the deploy's review (SEEDS-4) highlights a seed whose load the guard refuses (`SeedChanges.GuardRefuses` from `SeedTarget.PlanAsync` with `SeedLoadOptions`) and asks for a confirmation of that seed, the same in every channel, and passes it as `SeedLoadOptions.Confirmed`; the operations package's task `seeds` (`SeedsJob`) takes the confirmation as an input naming the confirmed seeds' tables, and the Store model's `deploy` task the same. The guard itself is built: `SeedGuards` reads `seeds/delete-guards.yaml`, and a load past a guard throws `SeedDeleteGuardException` naming the file, the table and the counts (`Shared/src/DbDataKit.SampleData/README.md`, "Seeds") | SEEDS-4 | S | SEEDS-4's screen test shows the highlight and loads the seed once confirmed; a run of the task `seeds` with that input loads a seed its guard refuses, on SQL Server and PostgreSQL |
| SEEDS-7 | One reader for a delete guard's YAML: the mapping of a guard (`{mode: ratio, maxRatio: 0.2}`, `{mode: none}`) moves next to `DeleteGuard` in `DbDataKit.Transfer`, read with `StrictYamlReader` (`DbDataKit.Config.Yaml`); `SeedGuards` (`DbDataKit.SampleData`) reads `seeds/delete-guards.yaml` with it, and Sync's reconcile guard uses it in place of its own `DeleteGuardYamlConverter` (`DbDataKit.Sync.Core`), so the two files read the same way with the same messages | none | S | the seed guard tests and Sync's configuration tests pass on the shared reader; `DeleteGuardYamlConverter` is removed; in CI |
| SEEDS-8 | **Later:** the planner plans a seed's table like a built table: a mapped model that has a seed is created and expanded by the reviewed plan (`apply_plan`), and the `seeds` task only loads rows (today the seed load creates a missing table itself and never alters one: `DbDataBuild/docs/operations.md`, "The `seeds` task") | none | M | a plan of a project whose mapped model has a seed creates the table, and a model change expands it through the plan; `seeds` then loads rows only; in CI |
| SEEDS-9 | **Later:** a Build seed load writes a tracking record: an event in the tracking tables, as an apply does, naming the person the run is for, the version and the counts, so the console's history of a connection shows when its reference data changed | none | S | a test runs `seeds` and finds the event with the person, version and counts in the tracking tables; in CI |
| SEEDS-10 | The statement log of a Store seed load goes to the run's scratch folder, as Build's `seeds` task writes it, together with the Store deploy's own statements (today the deploy keeps no statement log) | none | S | `StoreSeedsDeployTests` finds the seed load's statements in the run's scratch folder; in CI |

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

### Seeds of effective-dated entities and of models whose instances share tables

A store project's seeds of an effective-dated entity (a key with several rows) and of a model with `instances: column` are refused today, naming the file (`Shared/src/DbDataKit.DataModel.Runner/README.md`). The owner, 2026-12-03, kept this as built, "with an open design question (seeds for dated entities / shared-table instances)". Open: whether a dated entity's seed supplies every dated row of a key, and whether an instance's seeds load once per instance (and from which folder).

## Proposed decisions

### SEEDS-P19: the Seeds tab sits beside Files, because build and store projects have no Designer

Default, awaiting the owner. The task asked for a Seeds tab "in the build and store project Designers", but only a sync project has a Designer; a
build or store draft has Files with a row of tabs under it (Changes, History, Check, and its kind's tabs such as Models, Sample and Deploy). The tab
was added to that row: Ana opens a store draft, clicks **Seeds** next to **Sample** and **Deploy**, and a seed's file opens in Files above the tab.

- Keep it there (recommended): it is where a store project's Sample and Deploy tabs already are, and it needs no Designer.
- Move it into a Designer once build and store projects have one (no subject plans one today).

### SEEDS-P20: the Workspace runs a draft's seeds with no time limit

Default, awaiting the owner. **Preview** runs the seeds in the Workspace server's own process, in an in-memory DuckDB reading only `seeds/` and
`models/`, as the store Sample tab does, with no time limit. A seed query that reads a 50 MB CSV under `seeds/files/` keeps the call open until
DuckDB finishes; Build's engine calls stop after 120 seconds (`build_time_limit_seconds`).

- Leave it as the Sample tab is (recommended for now): a seed reads only its own files, and the server warns for a file over 10 MB.
- Give both the seeds and the samples the Build engine's time limit, as one change to both routes.

## Needs from other subjects

- SAMPLEDATA: the shared runner, format and layout in `Shared/` (its move of Build's seeds and generator).
- AUTHORING-1: when the control service deploys a Build version to a channel, it runs the operations package's task `seeds` after `apply_plan` (also
  when nothing is planned), and the Runs tab offers `seeds` with its input `connection`. Today nothing runs the seed load when a version is deployed.
- AUTHORING-1: the Workspace builds the operations package, so the Seeds tab can run its task `seeds` as a dry run on a channel (SEEDS-4).

## Shared areas touched

- The shared sample runner (SAMPLEDATA), the publishing of a project's version (PUBLISHING), the Runner's deployment of a version (RUNNER), Build's
  `DESIGN.md` 15.6.
