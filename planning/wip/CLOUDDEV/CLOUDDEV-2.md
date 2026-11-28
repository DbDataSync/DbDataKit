# CLOUDDEV-2: start, stop, status and restart of the development instance

## Built so far

- nothing yet: reading the pairing code and the startup sequence; `prepare` of the four services running in the worktree.

## Plan

- `start [service...]`: prepare, then each service from its build output on `.dev/<data folder>` (the `SuiteServices` folder names, so the logs and
  the startup-failure files land in `.dev/logs`), console first; ports chosen by each service from its sub-block and pinned; a service not yet
  joined gets a join request from `dbdatakit setup invite` + `<program> pair` before its first start.
- `stop [service...]`, `status [service...]`, `restart <service...>` (prepare that service, stop it, start it).

## Open questions

## Defaults taken
