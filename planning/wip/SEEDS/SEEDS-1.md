# SEEDS-1: the seed loader (work in progress)

## Built so far

- `Seeds` (load, check, run) and `SeedTarget` (plan, apply by key) in `DbDataKit.SampleData`, with tests on DuckDB, SQL Server and PostgreSQL.
- README section "Seeds", a row in `docs/ui-editors.md` naming SEEDS-4.

## Left

- Run every check, the Build build and its unit tests; then resolve this file.

## Defaults taken (written as SEEDS-P1 and SEEDS-P2 in the subject file)

- No delete guard: an empty seed empties its table (SEEDS-P1).
- A change of case is an update on SQL Server too (SEEDS-P2).
