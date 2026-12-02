# SANDBOX-4 (work in progress)

The owner answered SANDBOX-P20 to P25 on 2026-12-02. This branch records the answers and builds what they ask for.

## Built so far

- P23, P24, P25 recorded (planning, `docs/integrations.md`, "Hosted connections").
- P20, P21: the `connections:` section of the Runner's `server.yaml` (`audit: all|refusals`, `max_connections`, `max_data_handles`),
  `HostedConnectionSettings` in `DbDataKit.Runner.Connectors`, read at the folder step and by `RunnerServer.Build`; docs in the Runner README,
  "Hosted connections".

## Not built yet

- P22: polyglot-sql's managed facade in a shared library, Build on an adapter, the read-only check of the connector runtime with it, the native
  library in the Shared and Runner CI jobs and in the Runner's release.

## Open questions

- none yet

## Defaults taken

- The key names and range of the limits: `max_connections` and `max_data_handles`, each a whole number from 1 to 4096. Example: Ana writes
  `connections: { max_data_handles: 200 }` in the Runner's `server.yaml`; a job that opens 200 files at once runs, the 201st is refused with
  `handle-limit`; `max_data_handles: 5000` stops the start naming the file and the line.
