# CONNECTIONS-5 (work in progress)

## Built so far

- `EngineNames` (names, aliases, `Canonical`, `TryAlias`) in `DbDataKit.Dialect.Abstractions`; `ProviderRegistry` takes its aliases from it.
- State: ids are the engine names (`sqlite`, `sqlserver`, `postgres`); `mssql` and the other aliases are refused naming the name to write
  (state sections, host.yaml, the console's state connections, `state` commands).
- `scripts/check_engine_names.py`; product code and tests use the constants.

## Not yet

- build and test runs; docs, formats, release notes; check tests.

## Defaults taken

- The constants live in `DbDataKit.Dialect.Abstractions` (it already holds `EngineId`, has no dependencies), not `DbDataKit.Connections.Abstractions`.
- The state refuses every alias (`postgresql` too, accepted before), not only `mssql`.
