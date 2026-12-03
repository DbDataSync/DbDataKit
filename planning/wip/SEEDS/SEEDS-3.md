# SEEDS-3: a Store project's seeds published with each model's package and loaded by its deploy task (draft)

Drafted on `backup/draft-seeds`; compiled, two test classes run (below). Not ready.

## Built

- `Shared/src/DbDataKit.SampleData/SeedTarget.cs`: `SeedLoadOptions(VersionColumn)` and overloads of `PlanAsync`/`ApplyAsync` that take it.
  With a version column, the column is staged with 1 for every seed row and inserted with it; before the staged update, one statement raises by
  one the version of each target row a changed seed row matches (`seed:<table>:version`; T-SQL `UPDATE tgt ... FROM`, elsewhere
  `UPDATE <t> AS tgt`); an unchanged row keeps its version. A seed that returns the version column itself is refused. README updated.
- `Shared/src/DbDataKit.DataModel.Runner/ModelSeeds.cs` (new): `IModelSeedLoader`, `ModelSeedChange`, `ModelSeeds.Loader` (set by the runtime),
  `ModelSeeds.FilesOf(projectRoot, model)` (`seeds/<model>/**.sql|.yaml|.yml`, plus `seeds/macros.sql` and `seeds/files/**` when the model has a
  seed) and `ModelSeeds.Has(packageRoot, model)`. This library still references no SampleData/DuckDB: `DbDataKit.Authoring.Server` (a serving
  module, `ModuleReferenceRulesTests`) references it, so the loader that runs the seeds lives in the runtime.
- `ModelDeployPackage`: `BuiltModelPackage.Seeds`; `Write` copies them under `files/seeds/`. `StoreProjectKind.ProduceAsync`
  (`Shared/src/DbDataKit.Authoring.Server/StoreProjectKind.cs`) passes `ModelSeeds.FilesOf(root, model.Name)` for each model.
- `ModelDeployJob`: after create/expand, when nothing is blocked and the package has seeds of the model, calls the loader (a dry run counts);
  the report gets `Seeds` (`List<ModelSeedChange>?`, a new optional field of `ModelDeployReport`, the step `deploy-report`). A package with seeds
  in a runtime with no loader fails the run, saying so.
- `DbDataStore/src/DbDataStore.Server/StoreSeeds.cs` (new), set as `ModelSeeds.Loader` in `StoreRunnerEntry`: picks the model's seeds
  (`<model>.<entity>`), renames them to the deploy's schema when it is not the model's name, refuses a model with `instances` in shared
  tables and an effective-dated entity, makes table shapes from the entities (DuckDB's type of each attribute's canonical type; NOT NULL for a
  required or key attribute; the entity's key), runs `Seeds.Run`, and loads with `SeedTarget` and `ModelStorage.VersionColumn` through a
  `WriteGate` over the task's own connection (a `MemoryStatementLog`). A `SampleDataException` becomes a permanent `TaskFailureException`
  naming the file. `DbDataStore.Server.csproj` references `SampleData` and imports `DuckDb.Native.targets` (the runtime now carries
  `libduckdb`).
- Tests: `DbDataStore/tests/DbDataStore.Tests/StoreSeedsTests.cs` (new, DuckDB in memory with a table shaped as the Store's: a first load, a dry
  run of the second version that changes nothing, the second version inserting one, updating one with its version raised to 2 and deleting
  one; a seed reading `scale` failing the deploy naming its file).
- Runner files touched: none (`DbDataRunner/` and `Shared/src/DbDataKit.Runner*` unchanged). `DbDataKit.DataModel.Runner` is the Store's
  package library, not the Runner's.

## Left

- **The "Done when" test**: the same as SEEDS-2's on a store project, in CI: publish a store project with seeds (the Workspace's store kind
  build), stage `model-<name>` on a Runner, run `deploy` (not dry), then a second version with a row added, one changed and one removed, and
  compare the target each time, on SQL Server and PostgreSQL. Not written. `StoreSeedsTests` covers the loader on DuckDB only, and
  `SeedTarget`'s version column has no SQL Server or PostgreSQL run yet (the T-SQL form of the version statement is unrun).
- A test of `ModelSeeds.FilesOf` and of the package written with seeds (`files/seeds/...`), e.g. in the Workspace's store kind tests.
- Packaging: the runtime now needs `libduckdb`; `DbDataStore/scripts/publish-runtime.sh`, `package.sh`, the MSI/Scoop under `dist/` and the CI
  jobs that publish the Store runtime need checking (`scripts/check_duckdb_cache.py` passes).
- The Store's deploy screen (Workspace, Deploy tab of a store workspace) shows nothing of `deploy-report.seeds` yet (SEEDS-4 owns the screen).
- Product docs: the Store's docs on how a seed is written for an entity (folder per model, file per entity) are not written: the shape is a
  default (below). The two READMEs describe the code that exists.

## Defaults taken (each awaiting the owner)

1. **A store project's seeds are `seeds/<model>/<entity>.yaml|.sql`**: the folder is the model's name (the schema it deploys to by default),
   the file the entity's name; each model's package carries its own folder plus `seeds/macros.sql` and `seeds/files/`. Example: `seeds/ref/
   status.yaml` with `columns: [code, label]` fills the entity `status` of the model `ref`. A deploy to another schema (`schema` input, an
   instance in its own schema) loads the same seeds there; a seed query that reads another seed's table by `ref.<entity>` then reads the wrong
   name (only when the schemas differ).
2. **The version column is the target's**: a seed row inserted gets `_version = 1`; a changed row's `_version` goes up by one; an unchanged row
   keeps its version. Example: `done` relabelled `Finished` in version 2 of the project: `_version` 1 to 2.
3. **No audit row and no model rules** for a seed write: the rows go in by key as the project has them, without `_audit` entries and without
   the write path's checks (ranges, patterns, approval). Other option: load through `DbDataKit.Store`'s write path as the actor "deploy",
   which writes the audit rows and checks the rules, at the cost of one write per row.
4. **Refused**: a seed of an effective-dated entity (a key has several rows) and of a model whose instances share tables (`instances: column`,
   every key starts with `_instance`). Example: `seeds/ref/price.yaml` for a dated `price` fails the deploy naming the file.
5. **Seeds load in their own transaction after the tables**, so a failed seed load leaves the created or expanded tables in place and fails
   the run; the report step is not recorded for that run. A blocked deploy (a change it does not make) loads no seed.
6. **The statement log of a seed load is kept in memory** and dropped (the deploy task keeps no statement log today).
