# SEEDS-5: a delete guard on seed loads (work in progress)

Drafting pass of 2026-12-03: `DbDataKit.SampleData` and its tests compile; `SeedTargetTests` ran on DuckDB only (8 passed, 16 skipped for
SQL Server and PostgreSQL, which were not set up).

## Built so far

- `SeedTarget.PlanAsync` / `ApplyAsync` overloads with `SeedLoadOptions` (guards by table, confirmed tables). The staged counts plus the target's
  row count are checked with the guard before any delete; a refused seed throws `SeedDeleteGuardException` (file, table, counts), nothing changes.
  `SeedChanges` gained `TargetRows` and `GuardRefuses`. The old overloads now apply the default guard (0.5).
- `SeedGuards` reads `seeds/delete-guards.yaml` (`table: {mode: none|ratio, maxRatio}`); `Seeds.Load` leaves that file out of the seeds.
- Tests: an emptied seed refused, then loaded once confirmed; `mode: none` loads with no confirmation; two older tests now confirm the seed they
  shrink. README's Seeds section updated.

## Left

- The deploy's review (SEEDS-4's screen) highlights a seed with `GuardRefuses` and asks for its confirmation; a deploy by command takes the
  confirmation as an option. No caller of `SeedTarget` exists yet outside tests (SEEDS-2 and SEEDS-4 build them).
- Run the tests on SQL Server and PostgreSQL.
- `docs/formats.json` entry for `seeds/delete-guards.yaml` (a new file format) and its `docs/ui-editors.md` row.

## Defaults taken (to become proposals)

- **Where a seed's guard is set: `seeds/delete-guards.yaml`, one entry per table**, because a seed written as a query has no YAML file of its own.
  Example: `ref.country: {mode: ratio, maxRatio: 0.2}`; a load of `ref.country` that would delete 30 of its 100 rows is refused. Other
  choices: a `deleteGuard:` key inside the seed's table file (only for `.yaml` seeds), or a key on the model.
- **The guard's type is Transfer's `DeleteGuard`, read from Sync's YAML shape**, not Sync's `DeleteGuard` records and `DeleteGuardYamlConverter`:
  those live in `DbDataKit.Sync.Core`, which `DbDataKit.SampleData` does not reference. The row asks to reuse the converter; doing so needs the
  guard types moved to a shared library both reference (`DbDataKit.Transfer.Abstractions` holds Transfer's already).
- **An empty table (0 rows) passes any guard**, as Sync's and Transfer's guards do.
- **The default guard applies to every load**, including the overloads with no options (a load that empties a table now needs a confirmation).
