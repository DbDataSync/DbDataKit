# @dbdatakit/data-grid

A grid of a table's rows that works like a spreadsheet: a person types in the cells or pastes a range copied from Excel, LibreOffice or Google
Sheets, and each cell is checked against its column's type as it changes. The Store's controls (`@dbdatakit/store-ui`) draw their entity grid with
it, and the Workspace edits table files with it (the rows of a project's samples and seeds, `samples/<schema>/<table>.yaml` and
`seeds/<schema>/<table>.yaml`).

The package knows nothing of a server. It takes columns and rows as props and hands the changed rows back.

## What it holds

- `GridView`: a page of rows, read only, with the selected row marked and a pager. `prefix` sets the first part of its class names and test ids
  (`dg-grid`, `dg-row`), so the Store's controls keep their `sui-` names. With `onPaste`, the grid takes the focus when clicked and hands a pasted
  range to the host.
- `EditGrid`: rows edited cell by cell. Every cell is text, and an empty cell is NULL (it shows `null` in grey). A cell whose text does not fit its
  column is marked and listed under the grid, such as "Row 2, Joined on: A date as YYYY-MM-DD." A key repeated in a later row is marked too. Enter
  and the arrow keys move between rows; Enter on the last row adds one. A host marks cells for reasons of its own with `problems` (by `cellId`).
- `parseCell(column, text)`: what a cell's text means for a column of its kind (a whole number, a number, a date, a time, a date and time, true or
  false, a GUID, JSON), or a sentence saying what it should be. `checkCell` adds NULL where the column takes none and a value outside the column's
  list. `kindOfType` gives the kind from a type as written: `BIGINT`, `DECIMAL(14, 2)`, `TIMESTAMP`, or the table file's names `string`, `integer`,
  `number`, `boolean`, `date` and `datetime`. A type it does not know leaves the cells unchecked.
- `parseClipboard` and `pasteInto`: the cells of a copied range and where they land.
- `@dbdatakit/data-grid/table-file`: `readTableFile`, `writeTableFile` and `TableFileEditor` for the table file. They are a separate entry so a host
  that only shows rows does not load a YAML parser.

The reader of the data is still the authority: the Store's rules for an entity, DuckDB's cast for a table file. The grid's checks tell the person
early; they never decide what is stored.

## Pasting from a spreadsheet

A spreadsheet puts a copied range on the clipboard as tab-separated text. Pasting it into a cell fills the cells from there down and to the right:

- The range is longer than the grid: rows are added below.
- The range is wider than the grid: the values past the last column are left out, and the note under the grid counts them.
- The first row names the columns it lands on (by name or title, in any case): it is the spreadsheet's header and is left out.
- A cell of the range is empty: the grid cell is NULL.
- The text has no tab and no line break: it is one cell, and the input takes it as typed text.

A range pasted while the grid has the focus but no cell does (an empty grid) goes under the last row.

## The table file

`TableFileEditor` shows a table file's `rows` in the grid and writes them back into the text, one row per line (`- [1, Ada, 2024-01-05]`, NULL as
`null`). It leaves the rest of the file as it is: the typed columns, the `hints` for generated rows and the comments outside `rows`. The columns
and the hints are edited in the YAML.

Values are read as text, as `DbDataKit.SampleData` reads them: a plain `null` (any case), `~` or empty value is NULL, and quoted text is text, so
`"null"` is the word. `01234` stays the text `01234`. When the grid writes a text the reader would take for NULL, it quotes it.

The columns' types come from the table's model when the host passes it (`model`), and from the file's typed `columns` (`{name, type}`) otherwise. A
column the model does not have is named above the grid. A new, empty file of a table the model declares offers **Start from the model's columns**.

```tsx
import { TableFileEditor } from '@dbdatakit/data-grid/table-file'
import '@dbdatakit/data-grid/styles.css'

<TableFileEditor text={text} onText={setText} model={[{ name: 'customer_id', kind: 'int64', type: 'BIGINT', key: true }, { name: 'joined_on', kind: 'date', type: 'DATE' }]} />
```

## Look and tests

`styles.css` holds the look; every colour is a `--dg-*` variable a host sets on a parent, and the defaults follow the system's light or dark
setting. `@dbdatakit/store-ui/styles.css` imports it.

`npm test -w @dbdatakit/data-grid` runs the tests: the cell checks, the clipboard, the table file's reader and writer, and the editor in happy-dom
(a paste, a bad date flagged and fixed). The console's Playwright stories `workspace-table-file.spec.ts` and `workspace-rows-paste.spec.ts` run it in
a browser. Test ids: `dg-edit`, `dg-edit-row`, `dg-cell` (with `data-row`, `data-column` and `data-problem`), `dg-problems`, `dg-problem`,
`dg-add-row`, `dg-remove-row`, `dg-paste-note`, `dg-table-file`, `dg-file-problems`, `dg-use-model`.
