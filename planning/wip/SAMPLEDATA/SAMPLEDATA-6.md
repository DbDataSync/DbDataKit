# SAMPLEDATA-6: table files in the shared library (work in progress)

## Built so far

- `TableFile` (read with `DbDataKit.Config.Yaml`'s strict reader), `TableRows` (fixed rows into DuckDB, top-up by the generator with hints),
  the loader reads `<folder>/<schema>/<table>.yaml` and skips `<folder>/files/`, warns over 10 MB; the runner refuses a query and a table file
  for one table, orders table files after the tables their `references` name, and reads only files inside the set's folder.
- Tests: `TableFileTests`, `TableFileRunTests` (61 pass).

## Not built yet

- Build's adapter carrying table files, docs (README, DESIGN 15.6), `docs/formats.json`, `docs/ui-editors.md`, subject file.

## Open questions

## Defaults taken
