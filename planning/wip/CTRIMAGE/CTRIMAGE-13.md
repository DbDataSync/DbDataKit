# CTRIMAGE-13: the product ids renamed to the programs' names (work in progress)

## Built so far

- Every old server id (`dbdatagateway`, `dbdatarunner`, `dbdataworkspace`) as a word of its own is renamed to the program's name across the
  products, the web apps, the tests, the docs, the compose files and testenv (`testenv/env/dbdatakit-gateway.map`).
- The console's id `dbdatakit` is `dbdatakit-console` (`ConsoleSettings.Product`, its MCP server name, the monitoring rows, the CI check of `/version`).
- `SuiteService.ReleaseName` and `ConsoleUpgrades.ReleaseName` are gone; callers use `Program`.
- `StateTopology.ServiceOf` is the program itself; a service name may hold dashes (they become underscores in a schema name, as before).
- `scripts/check_program_names.py` finds an old server id as a word of its own, and the console's old id as a quoted product.

## Not built yet

- Release note; builds and suites; the development instance run.

## Defaults taken

- D1 The console's default folders under `%LOCALAPPDATA%` keep their last part: `dbdatakit-console\console` and `dbdatakit-console\identity`
  (the Runner's and the Workspace's are `<program>\server`). Example: `dbdatakit-console server run` with no `--repo` on a laptop uses
  `%LOCALAPPDATA%\dbdatakit-console\console`. Other option: `dbdatakit-console\server`, like the others.
- D2 The console's web brand (`PRODUCT` in `ConsoleShell.tsx`, the "Sign in to dbdatakit" heading) stays `dbdatakit`: it is shown text, not an id.
- D3 testenv's `dbdatakit` profile (the console's and the shared state suites') keeps its name; only the Gateway's profile is renamed.
- D4 CLAUDE.md names `testenv.sh env dbdatagateway`; it changes only with the owner's word, so it is in `scripts/program_names_baseline.txt`.
- D5 A server that announces itself under an old id is refused as an unknown product ("the product is not one this console manages"); no
  message naming the new id is added.
- D6 The MSI job still registers the Gateway's Windows service as lower-case `dbdatagateway` (marked), since that matrix row tests that Windows
  takes it for `DbDataGateway`.
- D7 Names derived from the ids are renamed with them: the MCP `serverInfo` names, the Gateway's config schema kind, the group key check texts, the
  Workspace's commit e-mail domain (`dbdatakit-workspace.local`).
- D8 A service name may hold dashes in `state init --topology install` (they become underscores in the schema name, as they already did).
