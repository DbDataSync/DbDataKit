# CTRIMAGE-14 (work in progress)

## Built so far

- `StateEngines` replaced at its call sites in the 14 Shared projects and the State suite (TestStateDatabases.Create, TestEngines.Servers/All/OlderServers,
  StateTestClock moved into the library); `StateEngines.cs` deleted; opens that took the install's scope by default name `StateScope.Install`.
- The Servers suite's four tests reach their database through the library (`Login`, `Execute`, `OpenConnection`).
- `StateCliHarness` and the State API's `ScratchDatabases` keep only their verbs' and hosts' helpers; `StateVerbDatabases` (both copies) deleted,
  `EverythingUnder` is `TestFiles.EverythingUnder`; `ServiceScratch` (State.Engines) makes its server databases with the library.
- `ConsoleStateConnectionsTests` and the Gateway's `GroupStateTests` (its eight theories over mssql and postgres, now facts) take `TestEngines.AnyServer`.
- `scripts/check_test_state_access.py` with its test and baseline (SyncOnRunner: data databases).
- The core without xunit: `DbDataKit.Testing.State.Core`; the xunit v3 package keeps `TestEngines`. Sync's `RunnerRig` uses the core.
  Build's `ScratchStateDatabase` had no caller left (the Build server is gone): deleted.

## Not built yet

- the Gateway's suite run with `DBDATAKIT_TEST_STATE_ENGINE=mssql` and `=sqlite`, and its group tests on `AnyServer` where they fail
- CI: the console's `test` job time, the Runner's `state-engines` job

## Open questions

## Defaults taken

- Sync's `StateEngineFixture` is left as it is. Example: `CrossEngineStateTests` on SQL Server makes its database on `DBDATAKIT_TEST_MSSQL` and
  its PostgreSQL one on the `postgres-logical` server, and opens Sync's own run state through the driver libraries Sync installs. Moved to the
  core, it would register the SqlClient and Npgsql factories directly and use the plain `postgres` server, so the test would no longer cover the
  library-installed drivers.
- The check counts only the server providers' types and their `ClearAllPools`. Example: `ConsoleScaleOutTests` calls
  `SqliteConnection.ClearAllPools()` before it deletes the folder of a SQLite state it moves; the check passes it.
