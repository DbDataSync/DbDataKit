# SAMPLEDATA: sample data for every model, to run transforms, build tests and stand in for real data

## Goal

Every model a person authors can have sample data that looks like its real data and keeps its structure and constraints: the **source** data of a
Build project (the most valuable: it runs the transforms and is what model tests are built from), the entities of a Store model, and the tables of a
sync definition. The same sample data stands in for real data where an agent or a channel must not see it (AGENTTOOLS's permissions model).

## What exists today

- **Build's sample queries** (`DbDataBuild/DESIGN.md`, 15.6): a source table can have `samples/<schema>/<table>.sql`, one deterministic DuckDB
  query (variables `seed` and `scale`, macros `rnd` and `pick` in `samples/macros.sql`); a query may read other queries' tables, in an order found
  from the tables they name. `project sample-data` runs them into `.dbdatabuild/sample-data.duckdb`; `connection sample-data` puts them on a SQL
  Server or PostgreSQL sandbox; the operations package's manual Runner task `sample_data` runs `connection sample-data --apply`.
- **The type-driven generator** (`SampleGenerator`, 15.2): fills a table with no query from its declared columns, deterministic from a seed, with
  the edge cases (NULLs, case, accents, trailing spaces, empty strings, rounding boundaries). `project sample` runs models on sample queries' or
  generated data.
- **The shared library `DbDataKit.SampleData`** (`Shared/src/DbDataKit.SampleData/README.md`) holds the query format, its loader (the folder is a
  parameter), its runner (two sets run one after the other on one connection see each other's tables) and the generator, over a table shape of its
  own (columns, types, NOT NULL, key). DbDataBuild reaches it through forwarding types in `DbDataBuild.Sample` (`SeedSet`, `SeedLoader`, `SeedRun`,
  `SeededData`, `SampleGenerator`, `SampleException`) that map a mapped model to the shape and the shared errors to Build's.
- **Build's model tests** run in DuckDB on given rows.
- Nothing for Store models, sync definitions or agents.
- Not built from the design below: data files under `samples/files/` and the warning for a file over 10 MB; a sample run that reads only files
  inside `samples/` (sample queries run with external access off, so they read no file).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| SAMPLEDATA-2 | DbDataBuild calls `DbDataKit.SampleData` directly: the forwarding types `SeedSet`, `SeedLoader`, `SeedRun`, `SeededData`, `SampleGenerator` and `SampleException` of `DbDataBuild.Sample` are deleted, and the Build names that still say seed for sample data (`SeedCommand`, `LoadSeedsCommand`, `BuildOperations.Seed`, `SeedInput`, `SeedJob`, `SampleOptions.Seeds`, `LoadSeedsTests`) are renamed. | none | S | Build's sample tests pass with the forwarding types gone, in CI |
| SAMPLEDATA-3 | A store project has sample data per entity, from its queries in `samples/` or from the generator: a Sample command and a Sample button in the store project's Designer that shows the rows. | none | M | A browser story runs Sample on a two-entity model and sees the same rows on two runs with the same seed, in CI |
| SAMPLEDATA-4 | A sync project has sample data per source table, and a replication runs on it with no live system: sample source tables in, target rows out. | none | M | A test runs a replication on sample data and checks the target rows, in CI |
| SAMPLEDATA-5 | Sample deployments: deploying a version can choose "with sample data", a seed number and a scale; it loads the version's `samples/` into the source tables and the seeds as usual, and when the tables already hold rows it warns plainly and asks for a second confirmation, in every channel. | SEEDS-2 | M | a test deploys a demo build project with sample data, and a browser story sees the warning and the second confirmation, in CI |
| SAMPLEDATA-6 | Table files in the shared library: seeds and samples read `<schema>/<table>.yaml` (`columns`, `rows`, and `hints` for samples), a table with both a query and rows is refused naming the two files, and a sample's fixed rows are topped up by the generator at the run's `scale`; the format is registered in `docs/formats.json`. Data files of any format DuckDB reads go under `samples/files/`, a query reading them by a relative path; a sample run reads only files inside `samples/`, through DuckDB's allowed directories as `DbDataKit.Connections.DuckDb` sets them; a file over 10 MB gets a warning, not a refusal. | none | M | the library's tests cover each case: rows typed by the model, typed `columns` with no model, NULL rules, both files refused, fixed rows plus generated, a query that reads a file in `samples/files/`, a query refused reading a file outside `samples/`, a file over 10 MB warned about, in CI |
| SAMPLEDATA-7 | The grid editor, built from Store's grid: `GridView` and the cell parsing of `fields.ts` move from `@dbdatakit/store-ui` into a shared web package `@dbdatakit/data-grid`, which gains editable cells, paste from Excel and a check of each cell against its type; it edits table files (columns from the model or from `columns:`), the Seeds tab (SEEDS-4) and the sample views use it, Store's UI uses it through an adapter and gets paste in its entity grid, and `docs/ui-editors.md` has its row. Adapter removed by SAMPLEDATA-8. | SAMPLEDATA-6 | M | a browser story pastes three rows from a spreadsheet into a table file, sees a bad date flagged, fixes it and saves, and Store's UI tests pass unchanged, in CI |
| SAMPLEDATA-8 | `@dbdatakit/store-ui` calls `@dbdatakit/data-grid` directly and the adapter of SAMPLEDATA-7 is deleted. | SAMPLEDATA-7 | S | Store's UI tests pass with the adapter gone, in CI |

## Proposed decisions

### SAMPLEDATA-P1: the names of Build's sample data commands (default, awaiting the owner)

**Scenario.** An author of a build project wants the sample queries of `samples/` in a DuckDB file to look at, then on a sandbox SQL Server.
Today (the default taken when `seeds/` became `samples/`) they run `dbdatabuild project sample-data`, which writes `.dbdatabuild/sample-data.duckdb`,
then `dbdatabuild connection sample-data sandbox --apply`; a person who asks a Runner for it starts the operations package's task `sample_data`. The
JSON document of `project sample-data` lists each table's `sample_file` and the `declared_models_without_a_sample`. The old names (`project seed`,
`connection seed`, the task `seed`) are gone with no message, as the folder is.

**Options.**
1. Keep `sample-data` for both commands and `sample_data` for the task (the default): one noun for the files and for the commands that run them,
   and clearly apart from `project sample`, which runs models.
2. `project samples` and `connection samples`: shorter, but one letter away from `project sample`, which does something else.
3. A group of its own, `project sample-data run` and `connection sample-data load`: room for more verbs (a later "infer hints from a profile"
   command), at the cost of a longer name for the one thing people do today.

**Recommendation.** Option 1; a later command that writes hints can be `project sample-data hints` without renaming these.

## Open designs

### Sample data by query, per model

**What.** A sample data query per Store entity model or per Build model (its sources first), in DuckDB, as Build's seeds are today; later, a query may
read files attached to the model (a CSV or Parquet file kept with the project). **Why:** an author knows what realistic data looks like (a few real
product codes, the shape of an address) better than any generator. Example: a Store model `customer` has a query that makes 1,000 customers from a list
of city names and a pattern for account numbers, deterministic for a given seed. **The format is Build's seed format as it is** (answer from the owner,
2026-11-28: "Yes, keep Build's seed format as the shared one"): one DuckDB query file per table, the `seed` and `scale` variables, the `rnd` and `pick`
macros; reading a CSV file is a `read_csv` in a seed query. **Every project kind keeps them the same way** (answer from the owner, 2026-11-28: "Yes to the
seeds layout", then the folder renamed by "Yes, split them that way", below): a `samples/` folder at the project root, one query per table at
`samples/<schema>/<table>.sql`, the macros in `samples/macros.sql`; in a store project the table is the entity's table (`samples/mdm/customer.sql`),
in a sync project a source table of a replication (`samples/sales/orders.sql`). Build's `seeds/` folder becomes `samples/` as a clean break with no
message (answer from the owner, 2026-11-28: "Clean break, there are no real projects yet"); `seeds/` then means reference data (SEEDS). **Attached files are project files** (answer from the owner, 2026-11-28: "Agreed, but I don't want to specify csv. there's no reason it couldn't be
JSON, parquet or any other format DuckDB supports"): a data file of any format DuckDB reads (CSV, JSON, Parquet and the rest) is kept under
`samples/files/` and versioned in git with the project like any other file; a sample query reads it by a relative path
(`read_parquet('samples/files/products.parquet')`), a sample run reads only files inside `samples/`, and a file over a set size (10 MB) gets a
warning, not a refusal. **Sample data is for authoring and testing** (answer from the owner, 2026-11-28: "Yes, split them that way"): it runs
transforms, builds model tests and fills a sandbox database in the Workspace and on the command line, and a normal deployment never loads it. Real rows
deployed with a project are reference data, the subject SEEDS, built the same way. The one deployment that loads it is a sample deployment, below.

### Sample deployments

**What.** A deployment chosen when deploying a version, which loads the version's `samples/` into its source tables in place of real data (and its
seeds as usual, SEEDS), with the `seed` and `scale` of that deployment (answer from the owner, 2026-11-28: "Yes, record it as a sample deployment").
The sample queries are published with the version for it; a normal deployment ignores them. **Why:** a demo project of the suite, or a project under
test, is deployed and run end to end on generated data, and `seed` and `scale` belong to that deployment rather than to any file. Example: deploy
version 12 of a demo build project to `test` with sample data, seed 7, scale 10; its sources hold the generated rows, its models build on them, and
its `ref.country` seed holds the real 250 rows. **Open questions:** how a channel shows that it holds sample data, so nobody reads it as real. **A sample deployment may replace a
channel's real data** (answer from the owner, 2026-11-28: "yes you can overwrite a target with sample data with a very clear warning and extra
confirmation"): the deployment says plainly that the channel's real rows in those tables will be replaced by generated ones, and asks for a second,
explicit confirmation before it runs, in every channel, `prod` included.

### The table file: one YAML shape for a table's rows

**What.** One file format for a table's rows wherever the suite keeps them (answer from the owner, 2026-11-28: "I agree to simplifying to one yaml
file format, I'd like to consider the array version instead of the object rows", then "Yes, the array version looks right"; it replaces a separate JSON
rows format). `columns` names the columns once and each row is a list in that order; values are read as text and cast to the column's type, with
Build's rules for NULL today (a plain `null`, `~` or empty value is NULL, the quoted text `"null"` is the string; a value that does not cast fails
naming its line). JSON is YAML, so the same block comes as JSON from an API or a paste. **Why:** seeds, samples, test rows and ad hoc tables are all a
table's rows, and one shape means one reader, one writer and one grid editor that takes a paste from Excel or values typed by hand. **Where it is used:**

- A seed, `seeds/ref/country.yaml`, types from the model:
  ```yaml
  columns: [code, name]
  rows:
    - [US, United States]
    - [CA, Canada]
  ```
- A sample, `samples/sales/orders.yaml`, with fixed rows and the generator's hints:
  ```yaml
  columns: [order_id, customer_id, status]
  rows:
    - [1, 10, shipped]
    - [2, 10, cancelled]
  hints:
    customer_id: {references: sales.customers, per_parent: [1, 20]}
    status: {values: [shipped, open, cancelled], weights: [80, 15, 5]}
  ```
- A table with no model (the semantic ad hoc table, `docs/semantic/combine.md`): `columns` carries the types,
  `- {name: territory, type: string}`.
- Build's model tests: each `given` table and the `expect` block are the same block (`columns`, `rows`, and `ordered: true` for `expect`), a new
  version of the build model format with a clean break.
- API answers that return rows, such as Sync's preview, already send `{"columns": [...], "rows": [[...]]}`.

A row cannot leave a column out (it writes `null`). **A table has a query or rows, never both** (answer from the owner, 2026-11-28: "Yes, record it
that way"): a table with both `<table>.sql` and `rows:` in `<table>.yaml` is refused, naming the two files. A seed is one or the other. A sample's
fixed rows may come with `hints:`: the fixed rows load first, then the generator adds the rest at the run's or the deployment's `scale`, keeping keys
unique, so a few hand-written edge cases sit beside generated volume.

### A generic sample data builder from structure and hints

**What.** A builder that makes rows matching a structure (columns and types, keys, uniqueness constraints, references between tables) from hints per
column: example values or a value list, a pattern, a range, a distribution, a cardinality (how many distinct values, how many children per parent),
the share of NULLs. **Why:** a model with no query still gets data that respects its keys and references, so transforms and tests run on it. Example:
`orders.customer_id` references `customers`, 1 to 20 orders per customer, `status` from three values with 80% `shipped`. **The hints are a file beside the sample
queries** (answer from the owner, 2026-11-28: "Yes, put the hints in a yaml beside the queries"): `samples/<schema>/<table>.yaml`, under `hints:` in the table file
(below), so the model formats do not change and everything about sample data stays in `samples/`. **Open questions:** it extends Build's `SampleGenerator` once that is in `Shared/`; how uniqueness across a composite key and references are kept at scale; **Hints can be inferred from a real table's profile**, a later
task (answer from the owner, 2026-11-28: "Yes, a later task, and fix the prod wording"): a command reads a table's profile (row count, distinct values
per column, the share of NULLs, children per parent; counts only, never values) from any channel the person can read, `prod` included, and writes a
starting `samples/<schema>/<table>.yaml` the author then edits.

### From sample source data to unit tests

**What.** A model test built from sample source data: run the transforms on the sample, review the output, keep it as the expected rows. **Why:** it is
what makes sample source data more valuable than sample output. **A changed output fails with a diff and is
accepted in one step** (answer from the owner, 2026-11-28: "Yes, fail with a diff and accept in one step"): when a transform changes, the test fails
and shows the kept rows against the new output; the author accepts the new output with Accept in the build project's Designer or `--accept` on the
command, and nothing is refreshed silently.

### Sample data in place of real data

**What.** The result treatment AGENTTOOLS's permissions model names: an agent in a channel, through a model provider, gets sample rows instead of real
ones for an operation that reads data. **Open questions:** whether the substitute is drawn from the version's published sample queries (as a sample deployment runs them)
or generated per call from the model's structure; how a person sees that an answer was sample data.

## Needs from other subjects

- AGENTTOOLS-2: the result stage of the pipeline, where sample data replaces real rows for an agent (its requirement R6).

## Shared areas touched

Build's seeds and `SampleGenerator` (moved to `Shared/`, the folder renamed `samples/`), the Store's and Build's model formats (`docs/formats.json`) if hints
are written there, the Workspace's project Designers.
