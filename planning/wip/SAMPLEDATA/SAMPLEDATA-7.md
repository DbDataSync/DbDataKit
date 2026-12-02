# SAMPLEDATA-7: the grid editor (work in progress)

## Built so far

- `Shared/web/data-grid` (`@dbdatakit/data-grid`): cell parsing and checks (`parseCell`, `checkCell`, `gridProblems`, `kindOfType`), clipboard
  (`parseClipboard`, paste placement), the read-only `GridView` (moved from store-ui, with a class and test id prefix), the editable `EditGrid`, and
  the table file's reader, writer and `TableFileEditor` (entry `@dbdatakit/data-grid/table-file`). Tests: 30 in vitest.

## Not built yet

- Store's adapter (views.tsx GridView, fields.ts parsing) and paste in the entity grid.
- The Workspace: `samples/` and `seeds/` table files open in the grid, typed by a build project's mapped model.
- Browser story, docs (data-grid README, store-ui README, Workspace README, ui-editors, ui-coverage), CI step, affected.py.

## Defaults taken (to become proposals)

## Open questions
