# SAMPLEDATA-8 (work in progress)

## Built so far

- `@dbdatakit/store-ui` no longer defines `GridView`, `inputKind`, `parseInput`, `formatCell` or `InputKind`. `EntityGrid` draws data-grid's
  `GridView` with `prefix="sui"` (`columnOf`, `gridRowsOf`, `rowIdOf`, `shownAttributes` in `fields.ts`); `FieldView` and `toInput` call data-grid's
  `inputKind(columnOf(a))`; `HistoryView` and view-app's `parts.tsx` call `formatValue`; `draftChange` and `pastedInserts` call `parseCell`, except
  for an attribute with a list of values, which sends the chosen text.
- view-app depends on `@dbdatakit/data-grid` (package.json and package-lock.json).
- Release notes: the removed exports, and a boolean that is NULL is no longer saved as false.
- The row left the subject; SAMPLEDATA-P5's option (b) no longer names the adapter.
- Passed: store-ui, view-app, data-grid, workspace vitest; console build, vitest; check_plans.
- Not yet: the Playwright specs.

## Open questions

- none

## Defaults taken

- none
