# CTRIMAGE-4: work in progress

The task was found to be far larger than M. The session splits it into CTRIMAGE-4a (every suite's harness opens PostgreSQL, a database per
test, and each CI job that runs those suites gets the engine) and CTRIMAGE-4b (the engine removed, `engine: sqlite` refused naming the setting).
This branch builds 4a first.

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

## Found by the audit, for 4b (not in the session's split yet)

1. **Sync's run state is built on the SQLite dialect of `DbDataKit.State`.** `DbDataSync.State.StateDatabase` derives from
   `DbDataKit.State.StateDatabase`, opens `SqliteStateDialect` through the SQLite constructor, and runs the shared `scheduling` module's stores on
   it. "Sync's run state stays as it is" therefore keeps the SQLite dialect, the SQLite branches of the module templates, the attached-file
   namespaces and the SQLite lock handling in `DbDataKit.State`. What 4b can remove is SQLite as an engine a *configuration* can name (services,
   command lines, `state move`, the console's state connections), not the dialect, unless Sync's run state moves first.
2. **`RunSimulator` (`DbDataKit.Jobs.Testing`)**, the library a package author uses to test a job without a runner, runs over the real stores on a
   temporary SQLite file. Removing SQLite makes an author's unit test need a PostgreSQL server.
3. **The Build command line** (`dbdatabuild connection refresh --results <dir>`) keeps the results of the models' checks in a SQLite
   `state.db` in that directory by default (`BuildState`). Removing SQLite makes that command need a server engine.
4. Behaviour tied to "SQLite is one instance's state": the Gateway and the Runner refuse a second instance on SQLite and treat every other
   engine as a group (`GatewayState.IsGroup`, `RunnerNames.IsGroup`, `ServingInstanceLease`, `RunnerHost`); the console's activity reads
   "shared" from the engine (`ConsoleActivitySource`); the console's knowledge index has a SQLite path (`ConsoleKnowledgeIndex`). With SQLite
   gone every state is a group's.
5. Other places 4b changes: the console's state connections page and API (`StateConnections.tsx`, `stateApi.ts`, `StateConnectionsController`,
   `ConsoleStateConnections`), `state move --to-sqlite` and the API's `sqlite_path`, `StateEndpoint.SqliteFile`, `EngineSupport` (SQLite 3.35),
   the four `dist.json` notes and `scripts/check_dist_state.py`, `dist/README.md`, `scripts/affected.py`'s SQLite patterns, the Playwright story
   `runner.spec.ts` that writes the Runner's `state.db` (CI-24), the quickstart (`dist/compose/quickstart.yml`, `gateway.yml`: the console and
   the Gateway on SQLite today).

## Built so far

Nothing yet.

## Open questions

## Defaults taken
