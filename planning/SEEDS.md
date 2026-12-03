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

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| SEEDS-2 | Build projects: publishing a version includes `seeds/`, and deploying it on a Runner loads them with the seed loader (`Seeds` and `SeedTarget` in `DbDataKit.SampleData`). | none | M | a test deploys a version, then a second one with a row added, one changed and one removed, and the target matches each time, in CI |
| SEEDS-3 | Store projects: the same for a store project's entities. | none | M | the same test as SEEDS-2 on a store project, in CI |
| SEEDS-4 | An editor screen: a Seeds tab in the build and store project Designers lists each seed with its table and rows (in `@dbdatakit/data-grid`'s grid, a `.yaml` seed edited with its table-file editor, as the Workspace's Files opens it), runs a seed to preview what a deploy would load, and shows the deploy's planned inserts, updates and deletes against a channel. | SEEDS-2, SEEDS-3 | M | a browser story adds a seed, previews it and sees the planned changes, in CI |
| SEEDS-5 | **The seed delete guard on the deploy's screen and command (low priority):** the deploy's review (SEEDS-4) highlights a seed whose load the guard refuses (`SeedChanges.GuardRefuses` from `SeedTarget.PlanAsync` with `SeedLoadOptions`) and asks for a confirmation of that seed, the same in every channel, and passes it as `SeedLoadOptions.Confirmed`; a deploy by command (SEEDS-2) takes the confirmation as an option. The guard itself is built: `SeedGuards` reads `seeds/delete-guards.yaml`, and a load past a guard throws `SeedDeleteGuardException` naming the file, the table and the counts (`Shared/src/DbDataKit.SampleData/README.md`, "Seeds") | SEEDS-2, SEEDS-4 | S | SEEDS-4's screen test shows the highlight and loads the seed once confirmed; a deploy by command with the option loads a seed its guard refuses |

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

### SEEDS-P6: every seed load applies the default guard (default, awaiting the owner)

**Context.** `SeedTarget.ApplyAsync` has overloads with and without `SeedLoadOptions`.

**Scenario.** A deploy that passes no options loads a seed emptied to its header row by mistake into a table of 250 rows.

**Options.**

1. As built (the default): the overloads with no options apply the default guard (half of a table's rows), so the load is refused, naming the
   seed's file, the table and the counts, and a load that empties a table needs a confirmation in every caller.
2. The overloads with no options load with no guard, and only a caller that passes options gets one.

**Recommendation.** Option 1: a caller cannot forget the guard.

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

## Shared areas touched

- The shared sample runner (SAMPLEDATA), the publishing of a project's version (PUBLISHING), the Runner's deployment of a version (RUNNER), Build's
  `DESIGN.md` 15.6.
