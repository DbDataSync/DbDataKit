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

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| SEEDS-1 | The seed loader, in the shared library `DbDataKit.SampleData`: runs a project's `seeds/` queries, checks their columns against the model, refuses a query that reads `seed` or `scale` and a seed with no table in the model (each naming the file), and makes the target table match by key (insert, update, delete). Data files of any format DuckDB reads go under `seeds/files/`, a query reading them by a relative path; a seed run reads only files inside `seeds/`, through DuckDB's allowed directories as `DbDataKit.Connections.DuckDb` sets them; a file over 10 MB gets a warning, not a refusal. | none | M | its tests pass on DuckDB, SQL Server and PostgreSQL, and cover a query that reads a file in `seeds/files/`, a query refused reading a file outside `seeds/`, and a file over 10 MB warned about, in CI |
| SEEDS-2 | Build projects: publishing a version includes `seeds/`, and deploying it on a Runner loads them with the loader of SEEDS-1. | SEEDS-1 | M | a test deploys a version, then a second one with a row added, one changed and one removed, and the target matches each time, in CI |
| SEEDS-3 | Store projects: the same for a store project's entities. | SEEDS-1 | M | the same test as SEEDS-2 on a store project, in CI |
| SEEDS-4 | An editor screen: a Seeds tab in the build and store project Designers lists each seed with its table and rows, runs a seed to preview what a deploy would load, and shows the deploy's planned inserts, updates and deletes against a channel. | SEEDS-2, SEEDS-3 | M | a browser story adds a seed, previews it and sees the planned changes, in CI |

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
