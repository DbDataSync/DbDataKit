# DbDataKit.SampleData

Sample data for the tables of a project: rows that look like the real ones and keep the table's columns, types and key, made the same way for every
kind of project. Build uses it for its sources (`dbdatabuild project sample-data`, `project sample`, `connection sample-data`), and the Workspace for the
entities of a store project (Store models, below). It also loads a project's seeds, the real rows of reference tables,
into a target (Seeds, below).

## Sample queries

A project keeps one DuckDB query per table in its `samples/` folder, at `samples/<schema>/<table>.sql`, and the helpers the queries share in
`samples/macros.sql`. A query returns the rows of its table and is deterministic: it reads the variables `seed` and `scale`
(`getvariable('seed')`, `getvariable('scale')`), so the same two numbers give the same rows on every platform. A query may read the tables of other
queries; they run in the order of the table names each query mentions, and a cycle is refused.

```sql
-- samples/macros.sql
SET VARIABLE scale = coalesce(getvariable('scale'), 100);
CREATE OR REPLACE MACRO rnd(i, salt) AS (hash(i, salt, getvariable('seed')) % 1000000) / 1000000.0;
CREATE OR REPLACE MACRO pick(i, salt, n) AS CAST(floor(rnd(i, salt) * n) AS INTEGER);

-- samples/sales/orders.sql
SELECT i AS order_id, 1 + pick(i, 'customer', getvariable('scale')) AS customer_id
FROM range(1, getvariable('scale') * 5 + 1) AS t(i)
```

- `TableQueryLoader.Load(root)` reads the folder into a `TableQuerySet`: the queries, the table files (below) and a warning for each file over
  10 MB. The folder is a parameter, so another folder of the same layout (`seeds/`) reads the same way.
- `TableQueryRunner.Load(connection, tables, set, only, seed, scale)` runs the set on an open DuckDB connection. Each table is created from the
  `TableShape` the project declares for it (columns, types, NOT NULL) and filled with the query's rows cast to those types. A query that returns
  another column than its table declares, a query for a table the project does not declare and a query DuckDB refuses each fail with a
  `SampleDataException` that names the file. Two sets loaded one after the other on the same connection see each other's tables, so a sample query
  can read a table filled first.
- `TableQueryRunner.WriteFile(path, ...)` writes the tables to a DuckDB file; `TableQueryData.Run(...)` keeps them in memory and reads them back in
  batches (`Batches`), for loading into another engine. Both run under `TableQueryRunner.SettingsFor(set)`: extension loading is off, and a query
  reads only the files inside the set's folder (data files, below). A caller that opens its own connection applies the same settings before
  `Load`.

## Table files

A table's rows can be kept in a table file, `samples/<schema>/<table>.yaml`, instead of a query. `columns` names the columns once; each row of
`rows` is a list of values in that order; `hints` tells the generator how to make more rows. JSON is YAML, so the same block can come as JSON from
an API or a paste.

```yaml
# samples/sales/orders.yaml
columns: [order_id, customer_id, status]
rows:
  - [1, 10, shipped]
  - [2, 10, ~]
hints:
  customer_id: {references: sales.customers, per_parent: [1, 20]}
  status: {values: [shipped, open, cancelled], weights: [80, 15, 5]}
```

How a table file fills its table:

- `rows` and no `hints`: the table holds exactly those rows.
- `rows` and `hints`: the fixed rows load first, then the generator adds rows until the table has `scale` rows (the run's `scale` variable, after
  `macros.sql`; 100 when nothing sets it). A generated row never takes the key of a row already in the table.
- `hints` and no `rows`: every row is generated.

Values are read as text and cast to the column's type. A plain `null`, `~` or empty value is NULL; the quoted text `"null"` is the string. A row
gives every column (`null` where it has none). A value that does not cast, a NULL in a NOT NULL column and two rows with the same key each fail
with the file and the line, such as ``samples/sales/orders.yaml, line 4: `many` is not a value of `order_id` (BIGINT).``

Where the types come from:

- The project declares the table: from its model. `columns` names some or all of the model's columns; a column it leaves out is NULL in the
  fixed rows.
- No model declares it (an ad hoc table): from `columns` written as `{name, type}`, with `key: true` on the key columns and `nullable: false` where
  NULL is not allowed. `string`, `integer`, `number`, `boolean`, `date` and `datetime` are the descriptor's names; any other type is DuckDB's
  (`DECIMAL(10,2)`). `TableFile.Shape(name, null)` makes the table shape from them.

The hints of a column:

- `values: [a, b]` picks from the list; `weights: [80, 20]` (one number per value) makes some values more frequent. A `~` in the list is NULL.
- `references: sales.customers` picks a key of that table, which the run fills first; the table needs a key of one column.
- `per_parent: [1, 20]` with `references` gives each row of the referenced table 1 to 20 rows of this one, and sets the row count instead of
  `scale`. One column of a table can have it.

A table has a query or a table file, never both: `samples/sales/orders.sql` beside `samples/sales/orders.yaml` fails naming the two files. A table
file for a table the project does not declare fails as a query for one does.

`TableFile.Read(text, file, diagnostics)` gives each problem as a diagnostic with its line, for an editor; `TableFile.Parse` throws them as one
`SampleDataException`. `TableRows.InsertFixed` and `TableRows.TopUp` load a parsed file into a DuckDB table of its shape, for code that keeps rows
in the same format elsewhere.

Build's model tests write each `given` table and `expect` as the same block inside the test file: `columns` and `rows`, with no `hints`
(`DbDataBuild/DESIGN.md`, 9.8). Build turns each block into a `TableFile` and loads it with `TableRows.InsertFixed`, so its values follow the rules
above and a value that does not cast names its block and line.

`TableFile`, `TableShape` and `SampleDataException` are in the library `DbDataKit.SampleData.Format`, which this one references. It reads a
table file without DuckDB, so a library that must not open a data source can read table files with it.

The semantic layer's ad hoc table document carries the same block as JSON: `columns` with a descriptor type each, and `rows` as lists
(`docs/semantic/combine.md`, "Registering ad hoc tables"). The engine reads the block with `TableFile.Read`, so a NULL and a row's length follow
the rules above, and checks each value against its column's type in its own code.

## Store models

The entities of a store project have sample rows too. Each entity of each model in `models/` is the table `<model>.<entity>`: the model's name is
the schema, and the entity's attributes are the columns, each in the DuckDB type that holds its values, NOT NULL for a required or key attribute.
`samples/<model>/<entity>.sql` or `samples/<model>/<entity>.yaml` fills a table as a query or a table file fills a build project's source, and the
generator fills an entity that has neither, `scale` rows of it.

- `ModelSamples.Run(root, seed, scale, limit)` runs a folder's samples in an in-memory DuckDB under the settings above and returns each entity's
  table, the file that made its rows (none when the generator did), its columns, its row count and its first `limit` rows, ordered by the key and
  then every column. A file that does not load stops the run with its `SampleDataException`, which names the file. A file of `models/` that
  does not load as a model adds no entities.

The Workspace's Sample tab calls `ModelSamples.Run` in the Workspace server's own process, on the draft as it is, and writes nothing. For a
project with the model `mdm` and the file `samples/mdm/territory.yaml`, seed 7 and scale 20 give:

```
mdm.territory: 2 rows, from samples/mdm/territory.yaml
mdm.customer: 20 rows, generated from its attributes
```

## Sync projects

The source tables of a sync project's replications have sample rows too. Each table that a mapping of a replication reads is the table
`<schema>.<table>`, with the schema and name as the draft's `catalog-cache.yaml` spells them. Its columns are the cached columns, each in the DuckDB
type that holds what the source engine's reader reads from the native type, NOT NULL for a key column or a column the cache marks so, and the
cache's key columns are its key. `samples/<schema>/<table>.sql` or `.yaml` fills a table as it fills a build project's source, and the generator
fills a table that has neither, `scale` rows of it.

- `ModelSamples.Run(root, shapes, seed, scale, limit, only)` runs the samples of any tables given as shapes, with the same settings and answer as a
  store project's run. With `only`, the files of the other declared tables are not refused and do not run, so `samples/` can hold the files of
  every replication while one is sampled.
- The Workspace reads the tables with `SyncSampleSources` (`DbDataKit.Authoring.Server`) and runs them in its own process, on the draft as it is,
  writing nothing in the draft (`DbDataWorkspace/README.md`, "A sync project's sample source tables").
- The replication then runs on those rows. `ModelSamples.Run` with `file` writes the tables into a DuckDB file in a temporary folder, and
  `WorkspaceSyncRun` copies the replication into a configuration whose source is that file and whose target is a second DuckDB file, with external
  access off on both. Sync's engine (`RunExecutor`, its state in SQLite) runs each mapping with the `BatchReload` reader and the `StagingTable`
  cache. Where the target has a key it writes with `ChangeApply`, else with `DeleteInsert`, which empties the table and fills it again.
- Each target table has the mapped columns, each in the type of the source column that feeds it, and the key of the mapping (`primaryKey`, else the
  source's cached key). The mappings that write one table share it.
- The copy takes the table names, the column mappings, the source filter and the key. The filter and the column expressions are SQL in the source's
  dialect, and DuckDB runs them here as it runs a sample query: with external access off, so they read no file or address. Each is first tried on
  the source table; one DuckDB refuses (`ISNULL(x, '')` of SQL Server, `read_text('/etc/passwd')`) is left out, and the target table's answer gives
  DuckDB's message. A column with an expression takes the type DuckDB gives the expression.
- The draft's scripts and hooks are never copied, because they would run in the Workspace's process. Columns that come from a relationship are left
  out, because the joined table has no sample rows. Another writer than `ChangeApply` or `DeleteInsert` is not run, so a table of versions or of
  deletion flags has only its mapped columns. Each target table's answer lists what was left out.

For a replication `orders` whose mappings read `dbo.orders` (cached as `id int` key, `status nvarchar(20)`) and `dbo.customers`, with the file
`samples/dbo/customers.yaml`, seed 7 and scale 20 give:

```
dbo.customers: 2 rows, from samples/dbo/customers.yaml
dbo.orders: 20 rows, generated from its columns (id INTEGER NOT NULL, status VARCHAR)
public.customers: 2 rows after the run
public.orders: 20 rows after the run
```

## Data files

A query can read a data file of any format DuckDB reads (CSV, JSON, Parquet and the rest) kept under `samples/files/`, by a path relative to the
project: `SELECT * FROM read_parquet('samples/files/products.parquet')`. The files are versioned in git with the project. A run reads only the files
inside `samples/` (DuckDB's `allowed_directories`, set as `DbDataKit.Connections.DuckDb` sets them); any other path fails with DuckDB's
`Permission Error`, `samples/../secret.csv` included. A file in `samples/` over 10 MB is listed in `TableQuerySet.Warnings`: the repository keeps
every version of it, so each clone gets slower. The run still reads it.

A set made in memory (`new TableQuerySet(...)`, no `Root`) reads no file at all.

## Seeds

Seeds are the real rows of reference tables (country codes, units of measure, a status list) that a project keeps in its `seeds/` folder and
loads into a target, the same in every channel. They use the layout of sample data: `seeds/<schema>/<table>.sql` (a query) or
`seeds/<schema>/<table>.yaml` (a table file of rows), `seeds/macros.sql`, and data files under `seeds/files/`, read by a path relative to the
project.

```sql
-- seeds/ref/country.sql
SELECT code, name FROM read_csv('seeds/files/country.csv')
```

A seed supplies rows only. The table's columns, types and key come from the project's model, and the target table already exists when the seeds
are loaded. A seed owns its whole table: after a load, the table holds exactly the seed's rows.

- `Seeds.Load(root)` reads `seeds/` as `TableQueryLoader.Load` reads `samples/`, with the same warning for a file over 10 MB.
- `Seeds.Run(set, tables)` runs the seeds into an in-memory DuckDB under the same settings as a sample run: no extension, and no file outside
  `seeds/`. It fails with a `SampleDataException` that names the file when a seed reads the variable `seed` or `scale` (a seed's rows are the same
  on every deploy), when a seed's table file has `hints:` (a seed is its rows only), when a seed's table is not in the model or has no key there, when a query returns other columns than its table, and when two
  rows have one key or a row has no key.
- `SeedData.Only(keep)` is a view of the same rows with only the tables `keep` takes, for a load into one target of a project whose seed tables
  are in several. The seeds still run and are checked together, so a seed may read the table of another.
- `ModelSeedSet.Of(set, model, schema)` keeps the seeds of one store model's entities (`seeds/<model>/<entity>.*`) and names their tables in the schema
  the model is deployed to, and `ModelSeedSet.Shapes(model, schema)` gives those tables' columns and keys. They refuse a model that keeps its
  instances in shared tables and an entity that keeps dated versions, because a seed holds one row per key. The Store's deploy and the Workspace's Seeds tab both use them, so the tab
  shows the rows the deploy would load.
- `SeedTarget.PlanAsync(gate, dialect, data)` counts, per table, the rows a load would insert, update and delete, and leaves the target as it was.
- `SeedTarget.ApplyAsync(gate, dialect, data)` makes each table match its seed by key. A row whose key the table lacks is inserted. A row whose key
  the table holds with other values is updated. A row of the table whose key the seed does not have is deleted. All tables change in one
  transaction, so a load that fails changes nothing. `PlanAsync`'s counts are how a deploy shows that before it loads.
- Each seed has a delete guard, so a seed emptied by mistake does not empty its table. Every load checks it, a call without `SeedLoadOptions`
  included. By default one load may delete at most half of a table's rows; a seed that would delete more is refused with a `SeedDeleteGuardException` naming its file, its table and the counts, before anything
  changes. A table that holds no rows passes any guard, as Sync's and Transfer's guards do, so the first load into a new channel needs no
  confirmation. `SeedLoadOptions.Confirmed` names the seeds a person confirmed, which load past their guard. `PlanAsync` with options marks such a
  seed (`GuardRefuses`), so a deploy can ask for the confirmation first. A project sets a seed's guard in `seeds/delete-guards.yaml`, in the shape
  of Sync's reconcile guard (`SeedGuards.Load`):

  ```yaml
  ref.country: {mode: ratio, maxRatio: 0.2}   # at most a fifth of its rows
  ref.status: {mode: none}                    # no check
  ```

Both take `SeedLoadOptions` for a target whose tables keep a version column beside the model's columns: with `VersionColumn` set, an inserted row
gets 1 in that column and an updated row its version plus one, and an unchanged row keeps its version. A seed that supplies that column itself is
refused, naming its file.

Both run every statement through the caller's `WriteGate` from `DbDataKit.Transfer`, on DuckDB, SQL Server or PostgreSQL. For example, a target
whose `ref.country` holds `US`, `CA` and `XX`, loaded from a seed with `US` (a new population), `CA` (unchanged) and `MX`:

```
ref.country: 3 rows, 1 inserted (MX), 1 updated (US), 1 deleted (XX)
```

The comparison is done by the database, not by this library: the seed's rows are streamed into a temporary staging table in the target, one
statement marks the staged rows the table already holds unchanged (`EXISTS (SELECT <target's columns> INTERSECT SELECT <staged columns>)`, so
NULL equals NULL), and Transfer's set-based statements delete, update and insert. A row is changed when any column differs in its exact value, on
every engine: on SQL Server text columns are compared under `Latin1_General_100_BIN2` and by their byte length (`DATALENGTH`), so `Canada` to
`CANADA` and `Canada` to `"Canada "` are both updates, as on PostgreSQL, whatever the database's collation. The key is matched as the target's
collation matches it.
On SQL Server the staging table is made in `tempdb`, under its default collation. Before the rows are loaded, each text column of the staging
table takes the collation of the target's column, so a target whose columns name another collation than the database's loads the same way. For
example, Build creates text columns as `Latin1_General_100_CI_AS` unless the project sets another collation.

A load fails, naming the seed's file and its table, when the target has no table for a seed or the target refuses a row (a constraint the model
does not know, for example).

## The generator

`SampleGenerator.Rows(shape, count, seed)` fills a table with no query from its columns alone: SQL literals, the same for the same table name,
columns, count and seed. The values are awkward on purpose: NULLs in nullable columns, strings that differ only by case, accent or trailing space,
empty strings and quotes, decimals on rounding boundaries, doubles whose decimal text is not exact, month-end dates. Key columns are unique (a
composite key as a combination, its first columns repeating so joins and GROUP BYs find matches). A type it has no values for throws
`UnsupportedSampleTypeException` with the table, the column and the type, and the caller tells its user how to supply the rows.
