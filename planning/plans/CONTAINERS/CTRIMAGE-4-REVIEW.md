# CTRIMAGE-4: review of the move of the tests to PostgreSQL

A read-only review (2026-12-07) of the branch `backup/ctrimage-4` at 5b487cfe4. It checks the branch against the owner's goal:

- the tests are largely independent of the state engine;
- all housekeeping lives in shared code that can switch to SQL Server, or back to SQLite where that suits a test better: creating, naming,
  cleaning up and dropping test databases, connection strings, passwords, settings sections, variables for child programs, and skipping or failing
  when an engine is missing.

Items marked (inferred) are reasoning, not observation.

## Verdict

The branch is about a third of the way there. It replaces one hard-coded engine with another rather than making the tests independent of the
engine. The new library `DbDataKit.Testing.State` is a sound start for the housekeeping: creating, naming and dropping databases, the password
as an `env:` reference, the `state:` section, the variables, and skipping or failing. It lacks four things:

- an engine interface;
- SQLite as an engine;
- a choice of engine for a whole run;
- the folding in of about ten older helpers that each make their own databases.

## What it found

### The library

- **No single place chooses the engine.** `Create()` means PostgreSQL (`TestStateDatabase.cs:64`), and no variable changes it.
- **SQLite is refused.** `Create("sqlite")` throws, and a test asserts it does.
- **Engine knowledge is not behind an interface.** It sits in eight `EngineId == MsSql ? … : …` branches in one class, so a third engine means
  editing each one.
- **It uses xunit v3's skip,** so Build and Sync, which test on xunit v2, cannot use it yet.

### The tests

- **About 190 test lines name PostgreSQL where any engine would do,** such as `new RunnerHarness(StateEngineIds.Postgres)`: 110 in the Runner's
  suite, 52 in Views.Hosting, 15 in Delivery, and some in Jobs, Runner.Execution, Agents, Backlog, Quality.Runner and ReportCatalogs. They are a
  1:1 rename of the SQLite lines.
- **Harness defaults name it too,** such as `WorkspaceHarness` with `engine = "postgres"`.
- **Asserts check the engine's name where any server engine would do**, for example `DbDataGateway.Tests/StateTests.cs:20` and `:72`.
- **Provider types are opened directly on the state database:**
  - `GroupStateTests` opens `NpgsqlConnection`;
  - `CacheSafetyConformanceTests` appends `SSL Mode` to a connection string and calls `ClearAllPools`;
  - `ModuleAccessRig` and `EntityRowRulesEngineTests` do the same.
- **About ten older helpers each make and drop their own databases**, with their own variable reads and skips: the State suite's `StateEngines`
  (shared by 14 projects), `JobsEngines`, `ExecutionEngines`, `StateApiHarness`, `StateCliHarness`, `ServiceTestSupport`, Build's
  `ScratchStateDatabase`, Sync's `RunnerRig` and `StateEngineFixture`, and the Runner's `StateEngines`. `StateVerbDatabases.cs` is identical in
  the Gateway's and the console's suites.
- **Fine as they are:** the tests that are about an engine on purpose, namely the engine theories, the State suites, the snapshot-move tests, and
  the SQLite-only tests kept under the owner's approved default.

### Product helpers

- **Generic, and belonging in the library:**
  - the "state of a folder" helpers in `TestGateway` and `TestConsole`, which are duplicated and already differ;
  - the variables `RealProcess` hands a child program;
  - `RunnerHarness.StateVariables`, a third copy of the library's environment;
  - `--repo` sniffing, `EverythingUnder`, and the assembly fixture line.
- **Truly product-specific, and staying:** the products' configuration keys, their host builders, their `State.Open` calls and their settings file
  names.
- **One blocker:** `TestConsole` silently overwrites a SQLite state that a settings file names, which would stop a test from choosing SQLite.

### CI

No variable chooses the engine. Each workflow types `testenv up postgres` and adds `mssql` when it needs it. With only SQL Server up, the tests skip
or fail; they do not switch engines.

### Speed and robustness

- **`ClearAllPools()` on every test's `Dispose`** is process-wide. In a parallel suite it evicts every other test's idle connections, which is a
  likely part of the console suite's 1,240 s against about 690 s on SQLite (inferred). `ClearPool` for that one database is enough.
- **`TestRunStates` drops its databases only at the end of the run,** so their number grows with the suite.
- **The console's `test` job is already over its limit:** `timeout-minutes: 20` is 1,200 s, against the 1,240 s measured on a loaded machine.
- **The idle close (2 s) is set for PostgreSQL only.** On SQL Server many pools would stay open (inferred).
- **The `shm_size: 256mb` fix for testenv's PostgreSQL crash is untested.**

## Changes, ranked

1. **One place chooses the engine.** An `ITestStateEngine` covers creating and dropping, the connection string with its `env:` password, a raw
   connection, the settings, and the server and require variables. It has implementations for PostgreSQL, SQL Server and SQLite (a temp folder per
   test). `TestStateDatabase.DefaultEngine` reads `DBDATAKIT_TEST_STATE_ENGINE`, which defaults to `postgres`. The eight branches and the
   "SQLite is refused" test go.
2. **Harnesses take no engine by default.** `RunnerHarness`, the views, delivery, jobs, executor and Workspace harnesses take `engine = null`,
   meaning the library's default, so the 190 literals go.
3. **Speed, before the branch merges:** `ClearPool` in place of `ClearAllPools`, `TestRunStates` dropping a folder's database when its host
   ends, a re-measure of the console suite, and its job's limit raised or the suite split.
4. **The older helpers fold into the library,** with one list of server engines for theories in place of five.
5. **The folder helpers move into the library,** so `TestGateway`, `TestConsole` and `RealProcess` keep only their products' keys and builders.
6. **A raw-access API,** `database.Execute(sql)` and `database.OpenConnection()`, so no test opens `Npgsql` or `SqlConnection` on the state
   database.
7. **CI chooses the engine with one variable per job,** driving both `testenv up` and the required engines.
8. **Asserts compare with the database's engine** instead of a name.

Items 1, 2 and 3 are needed before the branch is ready; otherwise the 190 lines are rewritten a second time.

Items 4 to 7 fit the same task, or a follow-up if it grows too large.

Can wait:

- an xunit-free core for Build and Sync;
- Sync's own fixtures;
- a schema-per-test option;
- a pool lifetime for SQL Server;
- item 8.
