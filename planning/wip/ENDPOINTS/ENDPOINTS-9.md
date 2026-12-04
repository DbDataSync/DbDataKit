# ENDPOINTS-9: Flight SQL's listener is `flightsql.listen` (draft)

## Built

- `GatewayOptions.Listen` is gone; `GatewayOptions.FlightSql` (`FlightSqlListenerOptions`, `flightsql:` in `server.yaml`) holds `Listen`. Every caller
  moved: `GatewayListeners` (choose, pin as `flightsql.listen`, the group's shared listeners, all addresses), `GatewayHost`, `HealthCheck`,
  `ServiceCli`, `Cli` (port check), `GatewayConfigValidator` (key `FlightSql.Listen`), `GatewayActivity` (the overview's `listen` field keeps its
  name and now reads `flightsql.listen`).
- Refusal: `GatewayRetiredListeners.FindTopLevelListen`, run by `GatewayConfig.Load` before the binder: a top-level `listen` (scalar or list) in
  `server.yaml`, the environment or the command line is refused naming `flightsql.listen`. The file is named by its file name only
  (`server.yaml`), never an absolute path (ERRORDETAILS-11). The old `listen: { address, port }` refusal now proposes `flightsql: { listen: ... }`.
- Every caller of the old spelling moved: Gateway tests (command-line, environment, YAML and JSON text, golden inputs), the console's
  `DbDataKit.Server.Servers.Tests`, `playwright.config.ts`, the interop scripts, `DbDataGateway/Dockerfile` (`DBDATAKIT_Gateway__FlightSql__Listen`),
  `dist/tests/test_dist.py`, `config.example/server.yaml`, `DbDataGateway/README.md`, `docs/install.md`, `docs/suite-listeners-and-auth.md`, and an
  entry in `docs/release-notes-pending.md`.
- New tests in `ListenerPinningTests`: `A_top_level_listen_is_refused_naming_flightsql_listen` (scalar and list),
  `A_top_level_listen_flag_is_refused_naming_flightsql_listen`, `A_Gateway_with_flightsql_listen_listens_there`.

## Left

- Run so far: `ListenerPinningTests` (with the three new tests), `GroupListenersTests`, `GatewayConfigTests`, `ManagementDefaultTests`,
  `PublicListenerTests`, `ConfigWatchTests`: 43 passed. Not run: the rest of the Gateway suite (`ConfigHostTests`, `ManagementTests`,
  `AppsModuleTests`, `IdentityModuleTests`, `HostingEndpointTests` and the golden tests had their text moved and are not run), the console's
  `DbDataKit.Server.Servers.Tests` and the Playwright config (they start Gateways with `--Gateway:FlightSql:Listen=`; not compiled here),
  the interop scripts. `python3 -I -m unittest discover -s dist/tests` passed (with the Dockerfile test).
- `GatewayConfigTests.Existing_pascal_case_files_without_a_version_keep_working_unchanged` was moved to `FlightSql.Listen`; its name no longer
  says what it proves (an earlier file with a top-level `Listen` is now refused). Rename or reword it.
- `docs/ci-lessons.md` line "a job that starts a real Gateway ... DBP-106" gives `--Gateway:Listen=https://127.0.0.1:<port>` as the fix; it is a
  shared file edited by adding entries, so it was left alone. Add a line, or ask the reviewer.
- The planning line under "Needs from other subjects" in `planning/ENDPOINTS.md` names `listen` among the settings the join hands over; it should
  name `flightsql.listen` when the task leaves the table.

## Defaults taken

- **The join's setting name changes with no bridge.** The first instance of a group reports its Flight SQL port as `flightsql.listen`. Example: a
  group whose first Gateway runs the earlier release reported `listen: [https://0.0.0.0:7821]`; a second Gateway of this release joining it takes
  the public and management ports but not 7821, and chooses a free port of the block for Flight SQL. The release note says so. Option: read the old
  `listen` key in `TakeGroup` too. Recommendation: no bridge (heavy development, clean break), as built.
- **A pinned `listen:` written by an earlier start is refused like a hand-written one.** Example: a Gateway that pinned `listen: https://0.0.0.0:7821`
  at its first start stops after the upgrade with the refusal naming `flightsql.listen`; the administrator moves the line. Option: move the pinned
  line automatically at start. Recommendation: refuse (no silent rewrite), as built.
- **The management overview keeps its field name `listen`** (now `flightsql.listen`'s addresses), so the console's Gateway screen reads it unchanged.
