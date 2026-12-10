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

- (see the report; filled in as they are decided)
