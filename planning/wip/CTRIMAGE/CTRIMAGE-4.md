# CTRIMAGE-4: work in progress

The task was found to be far larger than M and was split on `main`: CTRIMAGE-4 is now "every suite's state on PostgreSQL" (L), and the
engine's removal is CTRIMAGE-8 (M, on its own branch `backup/ctrimage-8`, started once this one is ready).

## The audit (origin/main at d29022705)

- 437 files outside Markdown and 107 Markdown files mention SQLite; 1,521 lines.
- 129 calls of the SQLite constructors (`new StateDatabase(<file>, ...)`, `StateDatabase.OpenModules`), all but four in tests.
- Test projects whose tests keep state on SQLite (files, of all tests in the project): DbDataGateway.Tests 54 (868 tests), DbDataRunner.Tests 38
  (188), DbDataKit.Server.Tests 26 (462), DbDataKit.Server.Servers.Tests 7 (28), DbDataWorkspace.Tests 7 (212), Apps.Host 13 (120),
  Views.Hosting 13 (116), State 32 (494), State.Engines 10 (71), State.Cli 5 (44), State.Api 8 (57), Runner 3 (150), Jobs 4 (97),
  Identity 4 (102), Web 4 (252), Delivery 6 (91), Knowledge.Cli 6 (57), and about 15 more with one to three files each; Sync's TaskRunner and
  State tests (Sync's own run state, which stays).
- Five copies of a scratch-database helper: `StateEngines` (State.Tests, Runner.Tests), `ScratchStateDatabase` (Gateway, console, Workspace,
  Build), `TestEngines` (Sync).
- The Windows legs (Shared, console, Gateway, Runner, Workspace) start no engine: a test that needs PostgreSQL skips there until CTRIMAGE-5
  removes those legs.

## Found by the audit, for CTRIMAGE-8

1. **Sync's run state is built on the SQLite dialect of `DbDataKit.State`.** `DbDataSync.State.StateDatabase` derives from
   `DbDataKit.State.StateDatabase`, opens `SqliteStateDialect` through the SQLite constructor, and runs the shared `scheduling` module's stores on
   it. "Sync's run state stays as it is" therefore keeps the SQLite dialect, the SQLite branches of the module templates, the attached-file
   namespaces and the SQLite lock handling in `DbDataKit.State`. What CTRIMAGE-8 can remove is SQLite as an engine a *configuration* can name (services,
   command lines, `state move`, the console's state connections), not the dialect, unless Sync's run state moves first.
2. **`RunSimulator` (`DbDataKit.Jobs.Testing`)**, the library a package author uses to test a job without a runner, runs over the real stores on a
   temporary SQLite file. Removing SQLite makes an author's unit test need a PostgreSQL server.
3. **The Build command line** (`dbdatabuild connection refresh --results <dir>`) keeps the results of the models' checks in a SQLite
   `state.db` in that directory by default (`BuildState`). Removing SQLite makes that command need a server engine.
4. Behaviour tied to "SQLite is one instance's state": the Gateway and the Runner refuse a second instance on SQLite and treat every other
   engine as a group (`GatewayState.IsGroup`, `RunnerNames.IsGroup`, `ServingInstanceLease`, `RunnerHost`); the console's activity reads
   "shared" from the engine (`ConsoleActivitySource`); the console's knowledge index has a SQLite path (`ConsoleKnowledgeIndex`). With SQLite
   gone every state is a group's.
5. Other places CTRIMAGE-8 changes: the console's state connections page and API (`StateConnections.tsx`, `stateApi.ts`, `StateConnectionsController`,
   `ConsoleStateConnections`), `state move --to-sqlite` and the API's `sqlite_path`, `StateEndpoint.SqliteFile`, `EngineSupport` (SQLite 3.35),
   the four `dist.json` notes and `scripts/check_dist_state.py`, `dist/README.md`, `scripts/affected.py`'s SQLite patterns, the Playwright story
   `runner.spec.ts` that writes the Runner's `state.db` (CI-24), the quickstart (`dist/compose/quickstart.yml`, `gateway.yml`: the console and
   the Gateway on SQLite today).

## Built so far

- `Shared/src/DbDataKit.Testing.State` (with its tests): `TestStateDatabase` makes a database of its own per test on the PostgreSQL (or SQL Server)
  the test environment names, with the password as an `env:` reference, a `state:` section (`Yaml`), settings, an environment reader that names
  it to a product's command line (`DBDATAKIT_STATE_ENGINE`, `DBDATAKIT_STATE_CONNECTION`) and drops it at the end; `TestStateDatabases` holds
  several by name. It skips without the engine, and fails with `DBDATAKIT_TEST_REQUIRE_POSTGRES=true`.
- On PostgreSQL (and SQL Server where a suite has engine theories), each run here with both engines required: the Runner's suite (302 pass),
  the Workspace's (249: 237 pass, 12 skip, the Bun app builds), and the Shared suites Agents (250), Apps.Host (148), Apps.Instances (31),
  Authoring (29), Backlog (61), Delivery (170), Identity (123, 1 Windows-only skip), Jobs (220, 1 skip), Knowledge.Cli (72), Knowledge.Onnx (8,
  4 skip without the model), Lineage (72), Quality.Runner (45), ReportCatalogs (50), Runner (284, 2 skip), Runner.Connectors (21),
  Runner.Execution (86, 2 skip), Scheduling (168), Views (837), Views.Hosting (132, 9 skip; with `scripts/fetch-fonts.sh` run), Web (380),
  Testing.State (5).
- CI: the Runner's and the Workspace's test jobs and every Linux leg of the Shared job start PostgreSQL; `testenv/env/dbdatakit.map` requires
  PostgreSQL whenever it is up.
- Measured on this machine (4 cores, load 7 to 10, main at d29022705): the State suite's PostgreSQL rows take 0.79 s a test on average, SQLite's
  0.20 s, SQL Server's 2.08 s.

## Left to do

- The Gateway's suite: 57 files (868 tests) start a host on the default state, call `GatewayState.Open(directory)` or name `sqlite`; its
  `Config/ScratchStateDatabase.cs`, `Hosting/StateVerbDatabases.cs` and `Support/PostgresEnv.cs` overlap `DbDataKit.Testing.State`. Its Linux
  CI job (`dbdatagateway-ci.yml`, `linux`) already starts PostgreSQL.
- The console's suites: `DbDataKit.Server.Tests` (66 files build `ConsoleSettings` with no state or open `ConsoleState.Open(directory)`; its
  `ScratchStateDatabase` and `StateVerbDatabases` overlap the library) and `DbDataKit.Server.Servers.Tests` (19 files; the Servers suite joins
  real servers on each engine). The console's `test` and `servers` jobs start PostgreSQL already when engines run; the `test` job needs it always.
- Build: 6 files in `DbDataBuild/tests` (`ScratchStateDatabase`, `BuildState` on SQLite in a results directory); Build tests on xunit v2, so
  `DbDataKit.Testing.State` (xunit v3 skips) does not fit them as it is.
- Sync's `DbDataSync.TaskRunner.Tests`: 12 files mention SQLite; to sort which open the suite's state (moved) and which open Sync's own run
  state (stays).
- The Shared suites outside the State suites that still mention SQLite do not open a state (ODBC data sources, an in-memory SQLite in
  Jobs.Outbound, comments).
- The State suites (State, State.Engines, State.Cli, State.Api, Scheduling) keep their SQLite rows for CTRIMAGE-8 (default 2).

## Defaults taken

1. **Tests of what only SQLite does stay on SQLite until CTRIMAGE-8 removes the behaviour with the engine.** Example: the Runner's
   `GroupTests.SQLite_refuses_a_second_server_naming_the_first...` and `RunnerServerTests.A_restart_marks_the_runs_a_dead_process_left...`
   (a group clears a dead instance's row by its lease, not at the start), the Runner's `StateApiTests` dry run of a move to a SQLite file. They
   are the only tests outside the State suites that still open a SQLite state; CTRIMAGE-8 deletes them.
2. **The state library's own suites keep their SQLite rows until CTRIMAGE-8.** `StateEngines.Engines` (linked by 14 Shared test projects) holds
   SQLite only where the project sets `SQLITE_STATE_ROWS` (State and Scheduling); every other project runs its store theories on SQL Server and
   PostgreSQL. Example: Identity's `ModuleHomeStoresTests` ran three rows and now runs two.
3. **The Windows legs start no engine**, so a test that needs PostgreSQL skips there until CTRIMAGE-5 removes the Windows runs of the four
   services' suites. Example: the Runner's `windows (servers-1)` job runs `RunnerServerTests` and reports them skipped.
4. **A database per test** (`CREATE DATABASE`, dropped with `FORCE`), not a schema per test: the state layer's names are per module and per scope
   already, and a database keeps a test's leftovers from reaching another's.
5. **The Shared job starts PostgreSQL on every Linux leg**, so the tests that skipped there without engines (Connections.Postgres, the semantic
   engine's PostgreSQL rows) now run on every pull request that selects them; a pull request's Shared jobs may take a few minutes longer.
