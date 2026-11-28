# Known flaky tests

A flaky test fails and then passes on a rerun with no change. This page lists every known one. The reviewer reruns a failed job only when its failure
matches an entry here; a failure that matches nothing is treated as real. A test leaves the list when its fix has merged and it has passed in four
weekly full runs since.

| Test | Signature of the failure | First seen | Fix |
| --- | --- | --- | --- |
| `ConsoleHousekeepingTests.A_console_runs_retention_and_a_snapshot_of_its_state...(engine: "mssql")` (any test that migrates a new state database on the testenv SQL Server) | `SqlException: Execution Timeout Expired` (`Unknown error 258`) at `SqlTransaction.Commit()` in `StateMigrator.InTransaction` | 2026-11-28 | none yet: the SQL Server container was slow to write its log on the runner (`docs/ci-lessons.md`, Infrastructure). Task to file: keep the testenv SQL Server's data and log on `tmpfs` in CI, or limit how many state databases the Server suite creates at once |
| `ConsoleDeployTests.Deploying_a_build_to_prod_runs_its_preflight_on_the_staged_version...` (and any console or Workspace test that runs a staged version's task) | about 2 minutes, then `The preflight (run ...) has not ended after 120 seconds.`, or a staged run that never leaves `Pending` | 2026-11-28 | fix on `backup/syncauthoring-8` (the Runner's loop could forget the package of a run of a version that is not served, queued while it ticked; see `docs/ci-lessons.md`) |
| Runner `SchedulerTests.A_loop_that_stalled_and_wakes_up...(Sqlite)`, Windows | `TimeoutException: Gave up waiting for 1 runs to have started` | 2026-11-26 | cause not found; the test now names the items in flight and each loop's problems when it fails (CI flakes, #492) |
| `workspace-publish.spec.ts:130` | 420 s timeout waiting for `getByTestId('wsp-build')` | 2026-11-24 | fix merged (#492: the Workspace page kept the tab picked while a Delete was refreshing) |
| `DataChangeNotifierTests.The_call_is_signed_as_the_server_itself...` | `ArgumentOutOfRangeException: Index was out of range` | 2026-11-24 | fix merged (#492: the test's fake records calls under a lock) |
| Runner `RunnerDataChangedTests`, Windows | `409 Conflict` on the second `RunReports` | 2026-11-23 | fix merged (#492: the test asks again while the answer is 409) |
| Delivery `ConnectionChannelTests.No_secret_part_of_the_address_is_in_the_failure_the_row_or_the_log(failure: "timeout")`, Windows | the message recorded as `sent` | 2026-11-23 | fix merged (#492: the slow answer never answers) |
| `BuildChildIsolationTests.A_real_child_started_by_the_bundler_sees_none_of_the_hosts_variables`, Linux | `The bundler '/tmp/child-.../fake-bun' could not be started` (ETXTBSY) | 2026-11-25 | fix merged (#492: the fake bundler is written before tests run in parallel) |
| `dotnet build` of the JDBC test projects (`DbDataSync.Drivers.Jdbc.Tests`), for example `Repository checks`, job `solution` | `error MSB3923: Failed to download file "https://repo1.maven.org/maven2/..."`, `Response status code does not indicate success: 429 (Too Many Requests)` | 2026-11-28 | none yet: Maven Central limits the runner's downloads of the test projects' jars. Fix task: CI-8, cache the jars in CI, as `.github/actions/duckdb-cache` does for DuckDB |
