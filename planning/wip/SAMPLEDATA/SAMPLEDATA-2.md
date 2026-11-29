# SAMPLEDATA-2 (work in progress)

## Built so far

- Nothing yet: started from `origin/work/sampledata` (SAMPLEDATA-1 in PR #512, not yet on `main`).

## Plan

- Delete `SeedSet.cs`, `SeedRun.cs`, `SeededData.cs`, `SampleGenerator.cs` of `DbDataBuild.Sample`; Build uses `TableQueryLoader`, `TableQuerySet`,
  `TableQueryRunner`, `TableQueryData`, `LoadedTable`, `SampleGenerator` and `SampleDataException` of `DbDataKit.SampleData` directly.
- Keep in Build only what is Build's: the mapping of a declared model to a `TableShape` (grain as key), the "not a mapped model" refusal and the
  `--data` way out for a type with no generator (`SampleShapes`).
- Renames: `SeedCommand` to `SampleDataCommand`, `LoadSeedsCommand` to `LoadSampleDataCommand`, `BuildOperations.Seed` to `BuildOperations.SampleData`,
  `SeedInput` to `SampleDataInput`, `SeedJob` to `SampleDataJob`, `SampleOptions.Seeds` to `SampleOptions.SampleQueries`, `LoadSeedsTests` to
  `LoadSampleDataTests`.

## Open questions

- None yet.

## Defaults taken

- None yet.
