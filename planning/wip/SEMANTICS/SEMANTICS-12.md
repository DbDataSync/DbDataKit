# SEMANTICS-12 (redo)

Built: the change of 3a7aa9a39 applied again on the commit before its merge into next; `TableFile`, `TableShape` and `SampleDataException` moved to
the new library `DbDataKit.SampleData.Format` (references `DbDataKit.Config.Yaml` alone; `DbDataKit.SampleData` references it, same namespace, so
its code and tests are unchanged); `DbDataKit.Semantic` references only the new library and checks the six descriptor types in C#.

Not built yet: the build and the test runs; the wip resolution.

Defaults taken:

- The text each type takes (an agent writes `"yes"` in a `boolean` column: refused; `2025-07-01T10:30:00Z` in a `datetime`: refused): SEMANTICS-P4.
- Error messages name the descriptor type (`(integer)`), not DuckDB's (`(BIGINT)`); a NULL in a `nullable: false` column says `has nullable: false`.
