# SAMPLEDATA-4: a sync project's sample data per source table (work in progress)

Drafting pass of 2026-12-03: `DbDataKit.Authoring.Server` compiles; one test ran (`ProjectSamplesTests`, the sync case: sources from the cache, 10 generated rows written to DuckDB).

## Built so far

- `Shared/src/DbDataKit.Authoring.Server/SyncSamples.cs`:
  - `Sources(root, replication)`: the source tables of a replication's mappings (one source table each; a query-only or multi-source mapping is
    skipped), typed by the draft's `catalog-cache.yaml`: each native type read by the connection's engine reader (`SyncOfflineCheck.TypesOf`),
    held in DuckDB's type for it (`StoreSamples.DuckDbType`), the cache's key columns as the key. A table or type the cache does not know is a
    problem naming the mapping file.
  - `WriteSource(root, replication, duckDbPath, seed, scale)`: `samples/<schema>/<table>.sql` or `.yaml` fill a table (`TableQueryRunner.WriteFile`),
    the generator fills the rest, into one DuckDB file.

## Left (most of the task)

- **The run on the sample**: the replication runs with its source connection replaced by a `duckdb` connection on the file `WriteSource` wrote and
  its target by a second DuckDB file (or the target engine's sandbox), the engine's `RunExecutor` with a SQLite state in a temporary folder (as
  `DbDataSync/tests/DbDataSync.TaskRunner.Tests/RunExecutorTests.cs` builds one), then the target's rows read back. Where it lives is open: a
  `dbdatasync replication sample-run <name>` command in `DbDataSync.Cli` (the engine is there; the Workspace runs no engine in its own process
  today) and a button in the sync project's Designer that runs it on a Runner or as a child program. Not started.
- A source column of a type the engine reads but the generator has no values for fails with the generator's message; a mapping's `filter` is not
  applied to the sample (the replication applies it when it reads).
- `SyncSamples` duplicates the few lines of `SyncOfflineCheck` that read a mapping's source side (`connectionName`, `schema`, `table`, inherited
  from `task.yaml`'s `endpoints.source`); share them when the code settles.
- Tests: "Done when" (a replication on sample data, target rows checked, in CI).
- Docs: `Shared/src/DbDataKit.SampleData/README.md` and the sync project's Workspace docs.

## Defaults taken (to become proposals)

- **A source table is typed by `catalog-cache.yaml`**, not by a live read: a draft with no cache gets "refresh the catalog" and no sample.
  Example: a replication of `sales.orders` from SQL Server; the cache says `order_id int NOT NULL key, status nvarchar(20)`, so the sample table
  is `sales.orders (order_id INTEGER NOT NULL, status VARCHAR)`.
- **Two mappings that read one table share one sample** of it.
- **The schema in the sample file path is the source's schema** as the cache spells it (`samples/sales/orders.yaml`), whatever the connection.
