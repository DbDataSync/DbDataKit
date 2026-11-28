# SAMPLEDATA-1: work in progress

## Built so far

- Nothing yet: branch started from origin/main 7b4bea62c.

## Plan

- `Shared/src/DbDataKit.SampleData`: the query format (one DuckDB query per table in a folder, `macros.sql`), its loader (folder name a
  parameter, so `seeds/` can use it later), the runner (variables `seed` and `scale`, order by what reads what, exact columns, cast to the
  declared types), the in-memory result read in batches, and `SampleGenerator`, over a table shape of its own (name, columns, key).
- DbDataBuild keeps its type names (`SeedSet`, `SeedLoader`, `SeedRun`, `SeededData`, `SampleGenerator`, `SampleException`) as thin
  forwarders to the library, so its tests pass with only the folder name changed.
- `seeds/` becomes `samples/` in Build: loader, templates, docs, messages; the commands renamed (defaults below).

## Open questions

## Defaults taken
