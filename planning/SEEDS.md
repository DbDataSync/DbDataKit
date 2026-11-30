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
  `WriteGate`, on DuckDB, SQL Server and PostgreSQL. The caller passes the model's tables as `TableShape`s, a gate over the target's connection and
  its dialect; the target tables already exist. It reuses SAMPLEDATA's loader and runner (`TableQueryLoader`, `TableQueryRunner.SettingsFor`,
  `TableQueryData`, `TableFile`) and Transfer's staging, `key_reconcile_delete` and the staged update and insert of `ScopedStatements`. Seed
  queries are author SQL. Until a SANDBOX task covers the DuckDB queries of samples and seeds (none names them yet), they run as sample queries
  run: in our own DuckDB, with extensions off and file reads limited to `seeds/`, and no login or address of the target.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| SEEDS-2 | Build projects: publishing a version includes `seeds/`, and deploying it on a Runner loads them with the seed loader (`Seeds` and `SeedTarget` in `DbDataKit.SampleData`). | none | M | a test deploys a version, then a second one with a row added, one changed and one removed, and the target matches each time, in CI |
| SEEDS-3 | Store projects: the same for a store project's entities. | none | M | the same test as SEEDS-2 on a store project, in CI |
| SEEDS-4 | An editor screen: a Seeds tab in the build and store project Designers lists each seed with its table and rows, runs a seed to preview what a deploy would load, and shows the deploy's planned inserts, updates and deletes against a channel. | SEEDS-2, SEEDS-3 | M | a browser story adds a seed, previews it and sees the planned changes, in CI |

## Proposed decisions

### SEEDS-P1: a load that deletes most of a seed's table (default, awaiting the owner)

**Scenario.** An author empties `seeds/ref/country.csv` by mistake (or keeps only its header) and deploys the version to `prod`, where
`ref.country` holds 250 rows that the models join to.

**Options.**
1. (Built) The load deletes the 250 rows, as for any other change to the seed: the seed owns the whole table, and `SeedTarget.PlanAsync` gives the
   counts a screen shows before the deploy (SEEDS-4). No delete guard runs (Transfer's `key_reconcile_delete` is called with `DeleteGuard.None`).
2. The deploy warns when a seed deletes more than half of its table's rows (or all of them), naming the table and the counts, and loads anyway.
3. Transfer's ratio guard refuses the load until the author confirms.

**Recommendation.** 1: an empty seed is a valid seed (a status list that is retired), the planned counts are on the deploy's screen, and a refusal
in one channel would make `prod` differ from the others. 2 is cheap to add if the owner wants a warning in the deploy's log.

### SEEDS-P2: what counts as a changed row (default, awaiting the owner)

**Scenario.** `seeds/ref/country.csv` changes `Canada` to `CANADA`, or `"Canada "` with a trailing space, and the version is deployed to a SQL Server
target whose database collation ignores case (the default), and to a PostgreSQL target.

**Options.**
1. (Built) A row is unchanged when every column is equal to the target's (compared with `INTERSECT`, so NULL equals NULL); on SQL Server text is
   compared by a binary collation (`Latin1_General_100_BIN2`), so `Canada` to `CANADA` is an update on every engine. A trailing space is still
   ignored on SQL Server, as SQL Server compares text. The key is matched as the target's collation matches it.
2. Compare by the target's own collation everywhere: on a case-insensitive SQL Server, a change of case is not loaded.
3. Update every row whose key matches, changed or not: the counts then say "matched" rather than "changed".

**Recommendation.** 1: a seed's text is what the target should hold, so a change of case reaches every channel, and the counts on the deploy's
screen say what really changes.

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
