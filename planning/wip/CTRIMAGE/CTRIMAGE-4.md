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

## Built in the third session (the design of 2026-12-07: TEST-STATE-EXAMPLES.md)

- `DbDataKit.Testing.State` is the one place a test's state engine is chosen: `ITestStateEngine` with `PostgresTestEngine`, `MsSqlTestEngine`
  (both also for the older releases, `postgres16`, `mssql2022`) and `SqliteTestEngine` (a temporary folder per database, or a service folder's own
  `state.db`); `TestEngines` (`RunVariable` = `DBDATAKIT_TEST_STATE_ENGINE`, default postgres; `RequireVariable` =
  `DBDATAKIT_TEST_REQUIRE_STATE_ENGINE`; `All`, `Servers`, `OlderServers`, `Sqlite`, `AnyServer`, `For(name)`); `TestStateDatabase.Create(engine?)`
  and `CreateFor(folder, engine?)`; `Scalar`/`Execute` with parameters, `Tables`, `OpenConnection`, `ChildVariables`; `Dispose` clears the pool of
  that one database. The eight engine branches and the "SQLite is refused" test are gone; the library's tests run each case on all three engines.
- `TestRunStates` is now `TestFolderStates`: `Release(folder)` drops the databases of a folder and the folders under it; a background sweep (every
  5 s, started from `For`) drops the database of a folder that existed and was deleted. `TestFolders.Delete` (the console's suites) releases.
- Harnesses take the run's engine: `RunnerHarness(engine = null)` (the database is the harness directory's, so SQLite is its `state.db`),
  `WorkspaceHarness.StartAsync(engine = null)`, `ViewsHarness`, `DeliveryHarness`, the Jobs `Harness`, `ExecutorHarness`, the ReportCatalogs and
  Views store helpers. The ~190 `StateEngineIds.Postgres` arguments are gone from the Runner's suite and the Shared suites (the State suites keep
  theirs: they are about the engines).
- Folded into the library: the State suite's `StateEngines` (linked by 14 projects) is an adapter over `TestStateDatabase` (its `Location` wraps
  one); `JobsEngines`, `ExecutionEngines` and the Runner suite's `StateEngines` (deleted) likewise. Engine theories use `TestEngines.Servers`.
- Provider types removed from the Gateway's tests on the state database: `ModuleAccessRig`, `ModuleAccessModules`, `EntityRowRulesEngineTests`,
  `CacheSafetyConformanceTests`, `GroupStateTests`, `AccessExplainTests`, `AccessRowRulesTests` (each now `Execute`/`OpenConnection` of the test
  database), and their `ClearAllPools` calls.
- Asserts compare with the database's engine (`StateTests`, the Runner's `StateApiTests`).
- `TestConsole`'s Workspace path keeps a `state:` section that names an engine (it overwrote a SQLite one); `RealProcess.Start` gives a program
  `TestFolderStates.ChildVariables`; `SingleServerSetupTests` gives `ConsoleSingleServer` the console folder's state variables.
- CI: `testenv/testenv.sh up state` starts the engine `DBDATAKIT_TEST_STATE_ENGINE` names (nothing for sqlite), and `env` prints that variable and
  `DBDATAKIT_TEST_REQUIRE_STATE_ENGINE=true` when it is set (`testenv/selftest.sh` checks both). The Runner's, Workspace's, console's, Gateway's and
  Shared jobs set the variable once on their start step. A new Runner job, `state-engines`, runs the suite with the state on `mssql` and `sqlite`.

## Built in the second session (the Gateway, the console, the Servers suite)

- `DbDataKit.Testing.State` gained `TestRunStates` (a PostgreSQL database per service directory for the whole run, dropped by an xunit assembly
  fixture, so a restart and a command on the same directory find the same state), `TestStateDatabases.Add(name, engine)` and
  `TestStateDatabase.PasswordOnly` (an environment that answers the password alone, for the tests of which layer names the state). PostgreSQL
  connection strings of the library close idle connections after 2 seconds, so a suite that keeps hundreds of databases stays below the server's
  100 connections.
- The Gateway's suite: `Support/TestGateway.cs` builds every host through `GatewayHost.Build` and names the directory's database when nothing in the
  test's settings names a state; `StateOf`, `WriteState` and `StateArguments` give store tests, the command line's verbs and `server run` the same
  database. `Config/ScratchStateDatabase.cs` is gone; `Hosting/StateVerbDatabases.cs` keeps only the engine list and the file search; the
  housekeeping, group and MCP tests' own copies of a scratch database are replaced by the library. Engine theories lost their SQLite rows.
- The console's suite: `TestConsole.cs` (namespace `DbDataKit.Server`, linked into the Servers suite as `TestFolders.cs` is) does the same for the
  console, the identity host and a Workspace in the process; `TestConsole.RunAsync` gives the command line the state variables of the directory
  `--repo` names; `PairedRunner` and the relay's runner open their state there too. `ScratchStateDatabase.cs` is gone; `StateVerbDatabases.cs`
  keeps only the engine list and the file search. The snapshot verb tests and the settings-precedence tests were rewritten so every verb runs on
  PostgreSQL or SQL Server (the precedence is shown with the connection, on three databases of one engine).
- The Servers suite: `RealProcess.Start` gives a program run on a directory (`--repo`, `--Gateway:DataDirectory=`) the state variables of that
  directory's database unless the test names a state; the hosts in the process go through `TestConsole`; `ProvisionAsync` is backed by the library.
- CI: the console's `test` job and the Gateway's `linux` job start PostgreSQL always (SQL Server when the engines changed).
- The Gateway's `ManagementTests` start eight tests on SQLite (`Alone`), each of what a gateway alone does: a published data source written
  into its configuration folder stamped with its owner (`A_publishing_client_creates_data_sources...`, `..._cannot_touch_what_was_made_by_hand...`,
  `An_administrator_can_hand_a_data_source...`, `An_administrator_hands_what_a_workspace_key_published...`,
  `A_publishing_client_publishes_a_data_source_through_the_shared_api...`, `A_republish_with_another_grant_list...`,
  `A_workspace_publishes_a_build_projects_data_source_and_model...`) and the secrets overview's `updated` date
  (`The_secrets_overview_says...`). A group writes the published file to `group/connections/` and keeps the secret in its state. CTRIMAGE-8
  rewrites them for a group or deletes them with the single-instance path.
- The tests that stay on SQLite under default 1 in these suites (CTRIMAGE-8 deletes or changes them): the Gateway's
  `GroupStateTests.A_second_instance_against_a_sqlite_state_is_refused...` and `GatewayStateSettingsTests.Nothing_named_is_sqlite...` (built
  with `GatewayHost.Build` itself, so no test database is named); the console's `ConsoleStateEngineTests.Nothing_named_is_sqlite...`,
  `ConsoleStateSettingsFileTests.Nothing_named_is_sqlite...` and `State_init_for_a_service...`, `ConsoleActivityTests.On_its_own_sqlite_file...`,
  `ConsoleScaleOutTests` (the scale-out from SQLite that `DbDataKit/docs/scale-out.md` describes) and
  `ConsoleStateSnapshotVerbTests.On_sqlite_an_export_is_refused_while_another_process_holds_the_file...` (a file lock and a move to the same file).
  `ConfigHostTests` sets `DBDATAKIT_STATE_ENGINE=sqlite` among the suite's variables but only builds the host, which opens no state.

## Runs (this machine: 4 cores, load 6 to 10, shared with other workers)

- The Gateway's suite, the whole run on PostgreSQL and SQL Server (`DBDATAKIT_TEST_REQUIRE_POSTGRES=true`, `..._SQLSERVER=true`): 1252 tests,
  first run 194 failed (pairing codes, commands on a host's folder, the machine's inotify limit of 128, no unixODBC), fixed; the failed classes
  again: 310 run, the only failures the tests that stay on SQLite while a temporary guard (not committed) refused every SQLite open. The last
  whole run: 76 failed, 70 of them `57P03` while testenv's PostgreSQL recovered from a backend crash (below); the run took 1240 s against 789 s
  for the first (the server's 90 seconds of recovery and two suites at once). To do: one more whole run.
- The console's suite: 810 tests; first run 146 failed, 118 of them `57P03` (the same crash); the failed classes again: 398 run, 1 failed
  (fixed); the whole suite again at 66c895668 plus that fix: 810 passed, 0 failed, 1240 s (a run on SQLite took about 690 s on this machine,
  with other load; the console's `test` job has `timeout-minutes: 20`, to watch).
- The Servers suite (`DbDataKit.Server.Servers.Tests`), first run, stopped when the session ended: of the first results, three failed, all
  `The console did not accept the join`: `GroupJoinByTokenTests.Gateways_of_one_group...` (both engines) made its join tokens with the
  console's command line on the process's environment, so in another state than the console's; fixed (`TestConsole.Environment`), not run
  since. `SingleServerSetupTests.One_run_registers_starts_and_joins...` fails the same way and is not fixed: the single-server setup makes the
  tokens through `ConsoleSingleServer` (`ConsoleState.Resolve(Directory, environment)`), which should get the console's database the same way.
- The guard: `GatewayState.Open` threw on a SQLite state while the whole Gateway suite ran; every test that still reached SQLite failed and
  was moved, except the ones listed under default 1.

## Findings

- testenv's PostgreSQL crashed once under two suites at once (`server process ... was terminated by signal 11` during a `CREATE TABLE`, then
  90 seconds of recovery); one test also hit `53100: could not resize shared memory segment ... No space left on device` (Docker's 64 MB
  `/dev/shm`). `testenv/docker-compose.yml` now gives `postgres` and `postgres16` 256 MB; the running container keeps 64 MB until it is made
  again (other workers use it). Whether the crash recurs with more shared memory is not known.
- On a server engine the console's `state show` makes the console's folder (and its key ring): it opens the secret store to read the password.
  On SQLite it made nothing. `ConsoleCliTests` now checks that no state is made, not that no folder is.
- A gateway on a server engine is a group: published data sources go to `group/connections/` and the state, pairing codes to the state, the
  certificate is the group's. Every test now sees the group's behaviour; the gateway alone is tested only by the tests listed under default 1.

## Runs in the third session (this machine: 4 cores, a fresh testenv with 256 MB of `/dev/shm`, inotify instances 1024)

- The Runner's suite, `DBDATAKIT_TEST_REQUIRE_STATE_ENGINE=true`: on PostgreSQL 302 passed in 616 s; with `DBDATAKIT_TEST_STATE_ENGINE=sqlite`
  302 passed, none skipped, in 669 s; with `=mssql` 302 passed in 801 s (the Done-when's three engines).
- The library's suite: 16 passed (each case on all three engines). The Shared suites on PostgreSQL, all passed: Jobs 220 (1 skip),
  Runner.Execution 86 (2 skip), Knowledge.Cli 72, Delivery 170, Views.Hosting 132 (9 skip), Identity 123 (1 skip), ReportCatalogs 50, Agents 250,
  Backlog 61, Quality.Runner 45, Lineage 72, Web 380, Scheduling 168, Views 837, Knowledge.Onnx 8 (4 skip), Runner 284 (2 skip), Apps.Host 148,
  Authoring 29, Apps.Instances 31, Runner.Connectors 21; State 1280 with 2 failures (the migrator's message named the old helper's database
  prefix; fixed: `StateMigratorTests` 24 passed). The Workspace's suite on PostgreSQL: 249, 12 skipped (no Bun), none failed, 150 s.
- The console's suite on PostgreSQL, alone on the machine: 810 passed in 1326 s. Its slowest class, `ConsoleRunnerTests` (250 tests, a console on a
  new database per test), took 1105 s of it in the full run and 271 s alone. With the relay table's 240 tests on one console per class
  (`ConsoleRunnerRouteTests`): 15 s for the two classes, and the whole suite 810 passed in 734 s (about what SQLite took). The console's `test`
  job keeps `timeout-minutes: 20`.
- The Gateway's suite, one whole run on PostgreSQL (with SQL Server up): 1252 tests in 822 s, 3 failed, 30 skipped (Windows-only, the 32-bit
  ODBC worker, no app store). The three were publishing tests that start alone on SQLite and read the audit from the folder's test database;
  `TestGateway.StateOf` now reads a folder's `state.db` when the gateway made one, and `ManagementTests` and `StateTests` passed again (130).
- The Servers suite, with the programs built: 34 tests in 743 s, 1 skipped (no app store), 2 failed: `GroupJoinByTokenTests` on both engines,
  `The console could not confirm this server at https://127.0.0.2:...`, the cloud session's proxy (`docs/ci-lessons.md` has the row); both
  passed with the proxy unset. `SingleServerSetupTests` passed.
- A finding: a built test executable that runs while the library it loads is rebuilt fails with `BadImageFormatException: Bad binary signature`
  (the build slots hard-link `bin` files, so a rebuild changes the running copy). The runs above were made from a copy of `bin`, or with no build
  at the same time.

## Left to do, proposed as a task of its own (CTRIMAGE-4 stops here at a clean point)

1. The Servers suite's provider-type uses on a test database (`StoreDeployOnRunnerTests`, `CatalogReadFromRunnerTests`,
   `DraftReadBeforePublishTests`, `GroupJoinByTokenTests`) move to the library.
2. The other older helpers fold into the library: `StateCliHarness` (State.Cli), `StateApiHarness` (State.Api), `StateVerbDatabases` (Gateway and
   console, identical: its `EverythingUnder` goes to the library), the State suites' own engine lists; the console's
   `ConsoleStateConnectionsTests` take `TestEngines.AnyServer` and the database's engine in place of `"postgres"`.
3. A check (or a library test that reads the test projects) that no test outside the library opens a provider type on a test database or calls
   `ClearAllPools`.
4. Build's and Sync's tests (xunit v2): an xunit-free core of the library first, then only what opens a service's state moves (the owner's answer
   of 2026-12-06): Build's `ScratchStateDatabase`, Sync's `RunnerRig` and `StateEngineFixture`.
5. CI: the console's job time on a CI runner after the shared relay fixture, and the Runner's new `state-engines` job, seen green on a pull
   request.
6. Make the branch ready: resolve this file (the defaults become the subject's record with the owner's answer below), run
   `python3 -I scripts/checks.py --tests`.

The testenv state at the end of this session: `dbkit-test-postgres` and `dbkit-test-mssql` up (made before the `shm_size` change, so with 64 MB
of `/dev/shm`; `testenv/testenv.sh down` and `up mssql postgres` gives the new size, when no other worker is using them); unixODBC and the SQL
Server ODBC driver installed (`scripts/install-odbc.sh`); `fs.inotify.max_user_instances` raised to 1024 (the Gateway's suite needs more than
128 instances, as CI's job does). `eval "$(testenv/testenv.sh env dbdatagateway)"` (or `dbdatakit`) sets the variables, both engines required.
- `Support/PostgresEnv.cs` in the Gateway's suite is a data source's connection (the PostgreSQL tests of the Gateway's data sources), not state: it
  stays.
- Owner's answer (2026-12-06, on `main` in CTRIMAGE-8's row): SQLite stays in `DbDataKit.State` for local, single-process uses (Sync's run
  state, `RunSimulator`, `dbdatabuild connection refresh --results`). So in Build's and Sync's TaskRunner tests only what opens a service's state
  moves to PostgreSQL; the tests of Sync's run state, `RunSimulator` and Build's local results stay on SQLite.
- Build: 6 files in `DbDataBuild/tests` (`ScratchStateDatabase`, `BuildState` on SQLite in a results directory); Build tests on xunit v2, so
  `DbDataKit.Testing.State` (xunit v3 skips) does not fit them as it is.
- Sync's `DbDataSync.TaskRunner.Tests`: 12 files mention SQLite; to sort which open the suite's state (moved) and which open Sync's own run
  state (stays).
- The Shared suites outside the State suites that still mention SQLite do not open a state (ODBC data sources, an in-memory SQLite in
  Jobs.Outbound, comments).
- The State suites (State, State.Engines, State.Cli, State.Api, Scheduling) keep their SQLite rows for CTRIMAGE-8 (default 2).

## Defaults taken

Answer from the owner, 2026-12-06: the five defaults below are approved; keeping SQLite where it helps testing, during the transition or even
long term, is fine.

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

## Defaults taken in the third session (not yet answered by the owner)

6. **A folder's database is dropped when its folder is gone.** `TestFolderStates` drops it on `Release(folder)` (the console's `TestFolders.Delete`
   calls it) or, in a sweep every 5 seconds in the background, once the folder existed and has been deleted. Example: a Gateway test deletes its
   data directory in `Dispose`; within seconds its database is dropped, instead of at the end of the run. The other option, dropping it when its
   host stops, breaks the tests that start a host again on the same folder.
7. **Engine theories outside the State suites run on the two servers** (`TestEngines.Servers`), not on all three. Example: the Runner's
   `WebhookTests` run on PostgreSQL and SQL Server; with `DBDATAKIT_TEST_STATE_ENGINE=sqlite` they still run on the servers. The other option is
   `TestEngines.All`, which adds a SQLite row to about 40 theories that lost theirs on this branch.
8. **`TestEngines.AnyServer` on a SQLite run takes PostgreSQL, else SQL Server, else skips** (fails when required). Example: the Gateway's
   `GroupMaskKeyTests` under `DBDATAKIT_TEST_STATE_ENGINE=sqlite` run on PostgreSQL.
9. **The per-engine require variables stay beside the new `DBDATAKIT_TEST_REQUIRE_STATE_ENGINE`.** `testenv/testenv.sh env` still prints
   `DBDATAKIT_TEST_REQUIRE_POSTGRES=true` for a running PostgreSQL, and prints the new one only when the job set `DBDATAKIT_TEST_STATE_ENGINE`.
   Example: the Runner's `engines` job, which starts both servers, requires both, whatever its state engine.
10. **The State suite's `StateEngines` stays as a thin adapter over the library** (the 14 projects that link it keep calling `Provision`), not
    replaced at each call site. Example: `IdentityTests` call `_engines.Provision(engine).Open(...)` as before; the database comes from
    `TestStateDatabase.Create`.
11. **The Runner gets a CI job of its own for the two other engines** (`state-engines`, a matrix of `mssql` and `sqlite`), run when the engines
    changed, as the `engines` job is. The other option is a matrix on the `test` job, which would run three times on every pull request.
12. **Only the Runner's suite is required to pass on SQL Server and SQLite.** On a SQLite run a Gateway is alone, not a group, so the Gateway's
    group tests fail there (they asked for the run's engine). Example: `DBDATAKIT_TEST_STATE_ENGINE=sqlite` on the Gateway's suite is not
    expected to pass; a test about a group would take `TestEngines.AnyServer` in the follow-up task.
13. **The console's job keeps its 20-minute limit**: the suite took 734 s alone here after the shared relay fixture (1326 s before).
