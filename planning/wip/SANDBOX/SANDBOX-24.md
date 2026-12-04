# SANDBOX-24 (resumed 2026-12-04)

Owner's answers of 2026-12-04: P68 (a)+(c), P69 as built, P70 (b). Recorded: P68 to P70 removed, outcomes in the Jobs.Api README,
docs/integrations.md section 4 and the release notes.

## Built so far

- Every service a job calls is in `DbDataKit.Jobs.Api`, namespace `DbDataKit.Jobs.Api`, no type forwards.
- Contract test: references, kinds of public types (interface, record, enum, plain exception), namespace, RunnerJob's members typed by the contract.
- Suites run without engines: all pass (Jobs.*, Quality.*, Runner.*, State, Lineage, DataModel, Authoring.Server, DbDataRunner, DbDataStore,
  Sync TaskRunner, Build unit). With SQL Server and PostgreSQL: Jobs.Tests and Quality.Runner.Tests pass; the rest running.

## Left

- Engine runs of Runner.Execution, Landing, Outbound, Runner.Tests, State.Tests.
- Defaults below become proposals P71 to P73; remove the SANDBOX-24 row; clear SANDBOX-24 from the SANDBOX-18 row.
- checks.py --tests; delete bin/obj.

## Defaults taken

- D1 (P71): the run's calls are members of `IRun` (steps, units, counts, status, answer, refused records, saving progress), not separate
  interfaces; the job library's implementing classes are internal, so a job sees only the interfaces. Example: a helper that saves progress
  after each page takes `IRun run` and calls `run.SaveProgressAsync(ct)`; a test fakes `IRun`.
- D2 (P72): `TaskFailureKind` (all seven values, including those only the Runner sets) and the tracking and quality interfaces with their
  records move into the contract; `DbDataKit.State` and `DbDataKit.Runner.Abstractions` reference `DbDataKit.Jobs.Api`. Example: Build's
  `TrackingFollower` (in DbDataKit.State) writes `TrackingRow`s of the contract namespace.
- D3 (P73): `Step.Value`, `Step.Stream` and `Unit.Of` stay in `DbDataKit.Jobs` (static classes, with the name and key checks); the records
  `ValueStep`, `StreamStep` and `Unit<T>` have public constructors, so `new ValueStep<DateOnly, string>("pack", d => ...)` works with no check
  until first use; the analyzer counts both forms. `TrackingStream` keeps its validating constructor and `TrackingDivergence` its constants and
  `IsOpen`.
