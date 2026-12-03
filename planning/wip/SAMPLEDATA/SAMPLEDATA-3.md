# SAMPLEDATA-3: a store project's sample data per entity (work in progress)

Drafting pass of 2026-12-03 (compile-only): the C# compiles (`DbDataKit.Authoring.Server`), the web code typechecks (`tsc -b` of the console,
which takes in `@dbdatakit/workspace`); `storeTableModel.test.ts` ran (2 passed) and
`Shared/tests/DbDataKit.Authoring.Server.Tests/ProjectSamplesTests.cs` ran (2 passed: a two-entity store model, same seed same rows; a sync
replication's source written to DuckDB). No suite, no browser story.

## Built so far

- `Shared/src/DbDataKit.Authoring.Server/StoreSamples.cs`: each entity of each model in `models/` is the table `<model>.<entity>`, typed by its
  attributes (canonical type to a DuckDB type; NOT NULL for required and key attributes). `samples/<model>/<entity>.sql` or `.yaml` fill it through
  `TableQueryRunner.Load` (same settings: no extension, no file outside `samples/`); an entity with neither gets `SampleGenerator.Rows` at `scale`.
  Reads each table's count and first rows ordered by key, then every column.
- `POST /api/v1/projects/{project}/workspaces/{id}/store-sample` (`WorkspaceManagement.cs`): `{seed, scale, limit}` in, per entity
  `{table, file, count, columns: [{name, type, nullable}], rows}` out; values as text the grid reads.
- `Shared/web/workspace/src/pages/StoreSamplePanel.tsx`: a Sample tab in the store project's page (seed, scale, a Sample button), each entity's
  rows in `@dbdatakit/data-grid`'s `GridView`. `workspaceApi.storeSample` in `api.ts`.
- Store table files typed by their entity (SAMPLEDATA-P1's answer): `storeModelPathOf` and `storeEntityColumns` in `tableModel.ts`;
  `TableFilePanel.tsx` uses them for a store project's `samples/` and `seeds/` files.

## Left

- A Sample command on the command line (`dbdatastore sample <folder>`?): not built. `StoreSamples` sits in `DbDataKit.Authoring.Server`; a command
  line needs it in a shared library (`DbDataKit.DataModel` would then reference DuckDB, so probably a small `DbDataKit.DataModel.Samples`).
- **The hosts do not ship the DuckDB engine**: `DbDataWorkspace.Server` and the console's host (`DbDataKit.Server`) do not import
  `Shared/build/DuckDb.Native.targets`, so the Sample tab fails with `DllNotFoundException` at run time until they do (and their CI jobs and
  Dockerfiles fetch DuckDB through `.github/actions/duckdb-cache`, `scripts/check_duckdb_cache.py`). The test project imports it.
- Tests: a vitest of `StoreSamplePanel`; the browser story of "Done when".
- Docs: `DbDataWorkspace/README.md` (the Sample tab), `Shared/src/DbDataKit.SampleData/README.md` (store projects). `docs/ui-editors.md`'s
  table-file row and the release notes are written.
- The panel shows the first 50 rows only; no paging.
- References between entities are not followed by the generator (a reference attribute gets unrelated values unless a table file's
  `references` hint says so).

## Defaults taken (to become proposals)

- **The table of an entity is `<model>.<entity>`** (the model's name as the schema): `samples/mdm/territory.yaml` is the entity `territory` of the
  model `mdm`. The model's file is found as `models/<model>.yaml`; a model whose file has another name types its table files by their own
  `columns` in the grid editor (the server reads every model file, so the Sample run still finds it).
- **Default scale 100, seed 1, first 50 rows shown**; scale limited to 10,000 on the API.
- **The Sample is a tab beside Rows and Deploy**, not a button inside the model editor.
