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
  own (columns, types, NOT NULL, key). DbDataBuild calls it directly; its `SampleShapes` maps a mapped model to the shape (the grain as the key) and words Build's
  two refusals (a sample query or table file for a table that is no mapped model; a type with no generator, with the way out `--data`).
- **Build's model tests** run in DuckDB on given rows.
- **Store models** (`Shared/src/DbDataKit.SampleData/README.md`, "Store models"): each entity of a store project is the table
  `<model>.<entity>`, filled from `samples/<model>/<entity>.sql` or `.yaml` or by the generator. `dbdatastore project sample` runs them on a
  folder, and the Workspace's Sample tab of a store project runs that command on a copy of the draft (`DbDataWorkspace/README.md`, "A store
  project's sample rows").
- Nothing for sync definitions or agents.
- **Table files and data files** (`Shared/src/DbDataKit.SampleData/README.md`, "Table files" and "Data files"): a table's rows in
  `<folder>/<schema>/<table>.yaml` (`columns`, `rows`, `hints`; the format `table-file` in `docs/formats.json`), typed by the model or by typed
  `columns`; with `hints`, the generator adds rows up to `scale` with keys unique. The hints built are `values` (with `weights`) and `references`
  (with `per_parent`). A query reads files under `samples/files/` by a relative path and nothing outside `samples/`; a file over 10 MB is warned
  about. Build's `project sample-data`, `project sample` and `connection sample-data` read them.
- **The grid editor** (`Shared/web/data-grid/README.md`, `@dbdatakit/data-grid`): a grid that takes a paste from a spreadsheet and checks each
  cell against its column's type, and the table file's reader, writer and editor. The Workspace opens `samples/` and `seeds/` table files in it
  (`DbDataWorkspace/README.md`, "A table's rows in the grid"), typed by a build project's model; Store's entity grid draws with it and takes pasted
  rows, and the Sample tab of a store project shows each entity's sample rows in its `GridView`. Consumer to come: the Seeds tab (SEEDS-4).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| SAMPLEDATA-4 | A sync project has sample data per source table, and a replication runs on it with no live system: sample source tables in, target rows out. The source tables of a replication's mappings are typed by the draft's `catalog-cache.yaml` (each native type read by the source engine's reader, the cache's key columns as the key) and filled from `samples/<schema>/<table>.sql` or `.yaml` or by the generator into a DuckDB file; the replication then runs with its source connection replaced by a `duckdb` connection on that file and its target by a second DuckDB file, the engine's `RunExecutor` with a SQLite state in a temporary folder (as `DbDataSync/tests/DbDataSync.TaskRunner.Tests/RunExecutorTests.cs` builds one), and the target's rows are read back. It runs in `dbdatasync` (a command such as `replication sample-run <name>`), which the Workspace runs as a child program for a sync draft, as it runs `dbdatastore project sample` for a store draft, so no DuckDB runs in `DbDataKit.Authoring.Server`. A first draft of the source half (`SyncSamples`) is in this subject's history at commit `91ea836c6`; it ran DuckDB in `DbDataKit.Authoring.Server` and was removed. A mapping's `filter` and a query-only or multi-source mapping are not sampled by that draft. | none | M | A test runs a replication on sample data and checks the target rows, in CI |
| SAMPLEDATA-5 | Sample deployments: deploying a version can choose "with sample data", a seed number and a scale; it loads the version's `samples/` into the source tables and the seeds as usual, and when the tables already hold rows it warns plainly and asks for a second confirmation, in every channel. | SEEDS-2 | M | a test deploys a demo build project with sample data, and a browser story sees the warning and the second confirmation, in CI |

## Proposed decisions

### SAMPLEDATA-P8: an empty pasted cell clears the value of a row that is updated (default, awaiting the owner)

**Context.** Rows pasted into a Store entity's grid update the rows whose key exists (`Shared/web/store-ui/README.md`, "The grid and pasted rows").
An update sends every shown attribute whose pasted value differs from the stored one, and an empty cell reads as no value.

**Scenario.** The entity `territory` holds `EU | Europe | gold | TRUE`. Ana copies `EU | Europe | (empty) | TRUE` from a spreadsheet and pastes it.

**Options.**

1. As built (the default): the update sets `tier` to null, as clearing the field in the row's form does. A value can be cleared by paste; a person
   who pastes a few filled columns over many rows clears the empty ones.
2. An empty cell leaves the stored value: pasting a few columns is safe, and a value cannot be cleared by paste (the row's form clears it).
3. As option 1, and the button says how many values the paste clears ("Update 3 rows, clearing 2 values") before anything is sent.

**Recommendation.** Option 3: a paste is the same edit as the form, and the person sees the cleared values before sending. Columns the grid does not
show are never touched in any option.

### SAMPLEDATA-P9: a pasted row equal to the stored row is skipped (default, awaiting the owner)

**Context.** Each pasted row whose key exists is compared with the stored row, attribute by attribute, before the write is made.

**Scenario.** Ana pastes ten rows; four of them hold exactly what the entity already holds for their keys.

**Options.**

1. As built (the default): those four write nothing. They are counted beside the button ("4 rows are the same as stored"), and the button counts
   only the rows that change. A paste where every row is the same sends nothing.
2. Each of them is sent as an update with no changed values, so it gets a new version and a history entry, and a row changed meanwhile is refused
   for it too.

**Recommendation.** Option 1: an update that changes nothing would add history entries that say nothing.

### SAMPLEDATA-P10: a pasted row with no key is added (default, awaiting the owner)

**Context.** A pasted row's key is looked up only when the grid shows every key attribute and none of them is empty.

**Scenario.** Ana pastes rows into a grid that shows `name` and `tier` but not the key `code`, or a row whose `code` cell is empty.

**Options.**

1. As built (the default): the row is an insert; the Store refuses it when the key is required and has no default, naming the row, and nothing of
   the write is applied.
2. The grid refuses such a row before sending (the cell is marked "the key is needed to add or update a row").

**Recommendation.** Option 1 for a key the Store fills (a default or a generated key); option 2 when the key has no default, so the person sees
the problem on the cell instead of after sending.

### SAMPLEDATA-P11: an entity's sample table is `<model>.<entity>` (default, awaiting the owner)

**Context.** A store project's sample files sit in `samples/<schema>/<table>.*`, the layout every project kind shares, and an entity has no schema of
its own.

**Scenario.** The model `mdm` (in `models/mdm.yaml`) has the entity `territory`. Ana wants its sample rows in a table file.

**Options.**

1. As built (the default): the model's name is the schema and the entity's name the table: `samples/mdm/territory.yaml`. The grid types the file
   from `models/mdm.yaml`; a model kept in a file of another name types its table files by their own `columns` in the grid (the Sample run still
   finds the model, because it reads every model file).
2. The folder is the model's file name (`models/master.yaml` gives `samples/master/territory.yaml`) rather than its `name`, so the grid always finds
   the model, and two files that hold one model name are kept apart.
3. The entity's name alone, `samples/territory.yaml`, which breaks when two models have an entity of the same name.

**Recommendation.** Option 1: it names the schema and table the Runner's `deploy` creates when it keeps its default schema (the model's name).

### SAMPLEDATA-P12: the Sample tab's defaults (default, awaiting the owner)

**Context.** The Sample tab and `dbdatastore project sample` take a seed, a scale and how many rows to show.

**Scenario.** Ana opens the Sample tab and clicks **Sample** without changing anything.

**Options.**

1. As built (the default): seed 1, scale 100 (1 to 10,000 allowed), the first 50 rows of each entity shown with no paging, ordered by the key and
   then every column. The count says how many rows the entity has.
2. The same, with paging through every row of an entity, which keeps the run's rows on the server between pages.

**Recommendation.** Option 1: a sample is read to check its shape, and a later task can add paging if authors ask for it.

### SAMPLEDATA-P13: Sample is a tab of the store draft (default, awaiting the owner)

**Context.** The task asked for "a Sample button in the store project's Designer".

**Scenario.** Ana edits `models/mdm.yaml` and wants to see its sample rows.

**Options.**

1. As built (the default): a **Sample** tab beside **Rows** and **Deploy** shows every entity of every model of the draft.
2. A **Sample** button in the model editor that shows the rows of that model's entities only.

**Recommendation.** Option 1, with option 2 added when the store project has a model form of its own.

### SAMPLEDATA-P14: the Workspace runs `dbdatastore` for a store draft's samples (default, awaiting the owner)

**Context.** The sample run needs DuckDB. The library that serves the Workspace's routes (`DbDataKit.Authoring.Server`) is also hosted by the
console and may not reach a data source by itself, so DuckDB cannot run in it.

**Scenario.** An administrator installs the console without the Store program, and Ana clicks **Sample** on a store draft.

**Options.**

1. As built (the default): the Workspace runs `dbdatastore project sample` on a copy of the draft as a child program, as it runs `dbdatabuild`
   and `dbdatasync`. `dbdatastore` ships the DuckDB engine beside it. Without the program, Sample answers "the program dbdatastore is not beside
   it or on its PATH. Install Store (the suite package has it)".
2. A library outside the serving modules runs the sample in the host's process, through an interface the host fills; the console and the
   Workspace server then ship the DuckDB engine themselves.

**Recommendation.** Option 1: one way to run a product's tools from the Workspace, and a command line that does the same on a folder.

### SAMPLEDATA-P15: a sync replication's sample source tables are typed by the catalog cache (default, awaiting the owner)

**Context.** SAMPLEDATA-4 makes a replication's source tables from the draft, offline.

**Scenario.** The replication copies `sales.orders` from SQL Server; the draft's `catalog-cache.yaml` says `order_id int NOT NULL key,
status nvarchar(20)`.

**Options.**

1. The draft's first approach (the default): the sample table is `sales.orders (order_id INTEGER NOT NULL, status VARCHAR)`, from the cache. A
   draft with no cache gets "refresh the catalog" and no sample. Two mappings that read one table share one sample of it, and the sample file is
   `samples/sales/orders.yaml`, the source schema as the cache spells it.
2. The types come from a live read of the source on a Runner each time.

**Recommendation.** Option 1: it runs offline, like every other check of a sync draft.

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

- The result stage of an operation's pipeline (`IOperationResultStage` in `Shared/src/DbDataKit.Operations`) is where sample data replaces real rows for an agent; it gets the output with its closed schema and the whole caller (channel, model provider or MCP client).

## Shared areas touched

Build's seeds and `SampleGenerator` (moved to `Shared/`, the folder renamed `samples/`), the Store's and Build's model formats (`docs/formats.json`) if hints
are written there, the Workspace's project Designers.
