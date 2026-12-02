# BUILD-2: model tests on the table block

## Built so far

- Nothing yet: read the loader (`DbDataBuild/src/DbDataBuild.Models/ModelTestFile.cs`), the runner (`DbDataBuild/src/DbDataBuild.Sample/ModelTestRunner.cs`),
  the schema (`DbDataBuild/schemas/model-test.schema.json`), the 37 template test files and the shared table file (`Shared/src/DbDataKit.SampleData`).

## Plan

- Each `given` table and `expect` become a table block (`columns`, `rows` as lists; `ordered: true` in `expect`).
- A file in the old form (rows as mappings) fails naming the file.
- The runner loads the blocks with the shared `TableFile`/`TableRows` (lines in messages).
- Templates converted, schema, DESIGN 9.8, agent kit, formats.json, ui-editors, release notes.

## Defaults taken

(none yet)

## Open questions

(none yet)
