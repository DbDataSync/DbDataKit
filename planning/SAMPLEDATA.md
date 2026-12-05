# SAMPLEDATA: sample data for every model, to run transforms, build tests and stand in for real data

## Goal

Every model a person authors can have sample data that looks like its real data and keeps its structure and constraints: the **source** data of a
Build project (the most valuable: it runs the transforms and is what model tests are built from), the entities of a Store model, and the tables of a
sync definition. The same sample data stands in for real data where an agent or a channel must not see it (AGENTTOOLS's permissions model).

## What exists today

- **Build's sample queries** (`DbDataBuild/DESIGN.md`, 15.6): a source table can have `samples/<schema>/<table>.sql`, one deterministic DuckDB
  query (variables `seed` and `scale`, macros `rnd` and `pick` in `samples/macros.sql`); a query may read other queries' tables, in an order found
  from the tables they name. `project sample-data` runs them into `.dbdatabuild/sample-data.duckdb`; `connection sample-data` puts them on a SQL
  Server or PostgreSQL sandbox; the operations package's manual Runner task `sample_data` runs `connection sample-data --apply`. With
  `--replace` (input `replace`), a sample table that exists and holds rows is dropped only when `--confirm-replace <schema.table>` (input
  `confirm_replace`) names it; otherwise the load lists those tables with their row counts and stops before anything changes.
- **The type-driven generator** (`SampleGenerator`, 15.2): fills a table with no query from its declared columns, deterministic from a seed, with
  the edge cases (NULLs, case, accents, trailing spaces, empty strings, rounding boundaries). `project sample` runs models on sample queries' or
  generated data.
- **The shared library `DbDataKit.SampleData`** (`Shared/src/DbDataKit.SampleData/README.md`) holds the query format, its loader (the folder is a
  parameter), its runner (two sets run one after the other on one connection see each other's tables) and the generator, over a table shape of its
  own (columns, types, NOT NULL, key). DbDataBuild calls it directly; its `SampleShapes` maps a mapped model to the shape (the grain as the key) and words Build's
  two refusals (a sample query or table file for a table that is no mapped model; a type with no generator, with the way out `--data`).
- **Build's model tests** run in DuckDB on given rows.
- **Store models** (`Shared/src/DbDataKit.SampleData/README.md`, "Store models"): each entity of a store project is the table
  `<model>.<entity>`, filled from `samples/<model>/<entity>.sql` or `.yaml` or by the generator (`ModelSamples`). The Workspace's Sample
  tab of a store project runs them in the Workspace server's own process (`DbDataWorkspace/README.md`, "A store project's sample rows").
- **Sync projects' source tables** (`Shared/src/DbDataKit.SampleData/README.md`, "Sync projects"): the source tables of a replication's mappings,
  typed by the draft's `catalog-cache.yaml` (each native type read by the source engine's reader, the cache's key columns as the key), are filled
  from `samples/<schema>/<table>.sql` or `.yaml` or by the generator (`SyncSampleSources` in `DbDataKit.Authoring.Server`, `ModelSamples.Run` over
  the shapes). The Workspace's Sample tab of a sync project runs them for one replication in the Workspace server's own process
  (`DbDataWorkspace/README.md`, "A sync project's sample source tables"). Two mappings that read one table share its sample; a query-only or
  multi-source mapping is listed as not sampled; a mapping's `filter` is not applied to the sample. No replication runs on the sample yet.
- Nothing for agents.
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
| SAMPLEDATA-4 | A replication runs on its sample source tables with no live system: sample source tables in, target rows out. The source tables are filled as the Sample tab of a sync project fills them ("Sync projects' source tables", "What exists today"); the replication then runs with its source connection replaced by a `duckdb` connection on a file of them and its target by a second DuckDB file, the engine's `RunExecutor` with a SQLite state in a temporary folder (as `DbDataSync/tests/DbDataSync.TaskRunner.Tests/RunExecutorTests.cs` builds one), and the target's rows are read back and shown on the Sample tab. Where the engine runs and what writes the DuckDB target wait for SAMPLEDATA-P17. | none | M | A test runs a replication on sample data and checks the target rows, in CI |
| SAMPLEDATA-5 | Sample deployments of a build project: publishing a version from the Builds tab can choose "with sample data", a seed number and a scale. After the deploy it runs the operations package's `sample_data` with `replace` on each connection the project's mapped models are on, and the seeds as usual. A connection whose sample tables hold rows refuses that run with the tables and their counts (`confirm_replace`, "What exists today"); the panel shows that refusal plainly as the warning, asks for a second, explicit confirmation, in every channel, and runs again with those tables in `confirm_replace`. The deploy record keeps that it was a sample deployment with its seed and scale. | AUTHORING-1 | M | a test deploys a demo build project with sample data, and a browser story sees the warning and the second confirmation, in CI |
| SAMPLEDATA-10 | The paste button of a Store entity's grid (`Shared/web/store-ui/README.md`, "The grid and pasted rows") also counts the values the paste clears: an empty cell of a row that is updated clears its value, and the button says so before anything is sent ("Update 3 rows, clearing 2 values") | none | S | a vitest of the paste grid: a paste of `EU \| Europe \| (empty) \| TRUE` over `EU \| Europe \| gold \| TRUE` shows "clearing 1 value"; the browser story of pasted rows checks the button's text, in CI |
| SAMPLEDATA-11 | A pasted row whose key the Store cannot fill is marked before sending: when a key attribute has no default and is not generated, a row that leaves it empty (or a grid that does not show it) has its key cell marked "the key is needed to add or update a row", and the button does not send it; a key the Store fills is sent as it is now (`Shared/web/store-ui/README.md`, "The grid and pasted rows") | none | S | a vitest of the paste grid: an empty key with no default is marked and not sent, an empty key with a default is sent as an insert; in CI |
| SAMPLEDATA-12 | The console's audit trail does not record a store project's Sample tab: `store-sample` joins the last segments of a POST that only checks or previews (`check`, `preview`, `sample` and the others, `ConsoleAuditTrail`), so a run of `POST .../store-sample` (and of a sync project's `POST .../sync-sample`) relayed to the Workspace, which changes nothing in the draft, writes no `relay.write`; the list in `DbDataKit/README.md`, "The audit trail", names it. Example: Ada tries seeds 1, 2 and 3 on the Sample tab of the store project `mdm`, and the console's Audit page shows no entry for them, while her commits and merges are listed | none | S | a console test: a relayed `POST .../store-sample` writes no audit entry and a relayed commit still writes `relay.write`; in CI |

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

## Proposed decisions

### SAMPLEDATA-P17: where a replication runs on sample data, and what writes its DuckDB target (awaiting the owner)

**Context.** The Sample tab of a sync project fills a replication's source tables with sample rows in the Workspace server's process. Running the
replication on them needs two things that do not exist. The engine (`RunExecutor`, in the program `DbDataSync.TaskRunner`, and the drivers it
composes, in `DbDataSync/src`) is a product's code, and the Workspace does not reference a product's assemblies; the rule is that code a second
product needs moves to `Shared/src` first. And Sync's DuckDB driver is a source only: it has a reader and no staging or writer, so a second DuckDB
file cannot be a replication's target today.

**Scenario.** Ana samples the replication `orders` with seed 7 and scale 20 and wants to see the rows its mappings would write into
`dw.public.orders`, with no database opened, before she publishes.

**Options.**

1. Move the engine into `Shared/src` (a library `DbDataKit.Sync.Engine` holding `RunExecutor` and the drivers it composes, the program keeping only
   its entry), give the DuckDB driver the generic staging table and the `ChangeApply` and `DeleteInsert` writers, and run the replication in the
   Workspace's process as the task row says. It follows the architecture's direction (the Workspace calls Sync as a library), and overlaps CLI-4,
   which changes how the Runner hosts the engine. Size: L, a task of its own.
2. Run it on a Runner as a task of the set (`sample-run`, beside `script-test`): the engine stays where it runs today, the package carries
   `samples/`, the task makes the DuckDB source and target in its own folder and answers the target's first rows; the Sample tab starts it through
   the console on a channel that is not production, as a script's Test does. It needs a build and a deploy before each run. Size: M, plus the
   DuckDB writer.
3. Do not run the replication: the Sample tab shows the source tables only, and a mapping's target is checked by the offline check as today.

**Recommendation.** Option 1, after CLI-4: it gives an author the answer in a second on the draft as it is, and a Runner is not needed to try a
mapping. It does not fit within SAMPLEDATA-4 (it moves another product's engine and changes its DuckDB driver), so SAMPLEDATA-4 waits for this answer.

## Needs from other subjects

- AUTHORING-1: the Workspace builds the operations package and the console deploys it beside the refresh package, so a sample deployment of a build project (SAMPLEDATA-5) can run its task `sample_data` after the deploy.
- The result stage of an operation's pipeline (`IOperationResultStage` in `Shared/src/DbDataKit.Operations`) is where sample data replaces real rows for an agent; it gets the output with its closed schema and the whole caller (channel, model provider or MCP client).

## Shared areas touched

Build's seeds and `SampleGenerator` (moved to `Shared/`, the folder renamed `samples/`), the Store's and Build's model formats (`docs/formats.json`) if hints
are written there, the Workspace's project Designers.
