# INSTALLER-21: work in progress

## Built so far

- nothing yet

## Plan

- host.yaml `state:` (engine, connection with no login and no password; either refused naming the line)
- host API call `state` answers the engine and the connection to the caller's container
- each service, under the host, with no engine named: asks the host, writes its `state:` section as `state init --topology install` does,
  with its own login and `Password=secret:dbdatakit:server:state:host`; waits at its start for that secret when it is not in its store yet
- container test: DbDataHost/tests/check-state.sh on PostgreSQL and SQL Server, in the images job

## Open questions and defaults

(filled in as they come)
