# SAMPLEDATA-9: pasted Store rows update rows whose key exists (work in progress)

Drafting pass of 2026-12-03: `tsc -p Shared/web/store-ui` is clean and `src/paste.test.ts` ran (6 tests passed); no other suite ran.

## Built so far

- `Shared/web/store-ui/src/fields.ts`: `pastedRows` (pasted cells read per attribute), `pastedKeys` (the keys to look up), `pastePlan` (a row
  whose key is stored becomes an update on the version read, with only the attributes that differ; a new key is an insert; a row equal to the
  stored one writes nothing; counts of inserts, updates and unchanged rows).
- `Shared/web/store-ui/src/controls.tsx` `PasteRows`: looks up each pasted key (`client.row`, 8 at a time, 250 ms after the last edit), shows
  "Add 2 rows, update 3 rows" on the button and "1 row is the same as stored", and sends every change in one `apply`. The Store already applies a
  mixed batch in one transaction and refuses a stale version with `VersionConflictException`, which names the key (`Shared/src/DbDataKit.Store/ModelWriter.cs`).
- Unit tests in `Shared/web/store-ui/src/paste.test.ts` (3 new, passing).
- `Shared/web/store-ui/README.md` ("The grid and pasted rows") and `docs/release-notes-pending.md` say what a paste now does.

## Left

- Run the store-ui tests; the "Done when" Store UI test (paste with some existing keys, one row changed meanwhile refused naming its key).
- A key lookup per row costs one request per pasted row; a batch read of rows by keys on the Store's API would be one. Not built.
- The README states the defaults below as how it works; they stay proposals until the owner answers (reword the README if the answer differs).
- A component test of `PasteRows` (lookup, the button's words, the one `apply` with inserts and updates).
- Remove the task's row from `planning/SAMPLEDATA.md` when finished.

## Defaults taken (to become proposals)

- **An empty pasted cell clears the value of an existing row.** Example: a person copies `EU | Europe | (empty) | TRUE` over a stored row whose
  tier is `gold`; the update sets tier to null, as clearing the field in the row's form does. The other choice is "an empty cell leaves the stored
  value", which makes pasting a few columns safe but makes a value impossible to clear by paste. Columns the grid does not show are never touched.
- **A pasted row equal to the stored row is skipped and counted** ("1 row is the same as stored"), not sent as an update.
- **A row whose key the grid does not show, or whose key cell is empty, is an insert** (the Store may refuse it).
