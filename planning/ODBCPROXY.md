# ODBCPROXY: the Windows ODBC proxy

## Goal

Windows-only and 32-bit ODBC drivers are read through a proxy that runs as a Windows service, paired with a console on any machine and configured by
it, so the suite in its Linux containers can move their data. The overall design is the plan [CONTAINERS](plans/CONTAINERS.md) and its
[direction](plans/CONTAINERS/DIRECTION.md).

## What exists today

- The Gateway runs `Bitness: x86` ODBC sources in `dbdatagateway-worker.exe` (`DbDataGateway.Worker`, published `win-x86`, framework-dependent). The
  Gateway starts it, talks to it over loopback Arrow Flight guarded by a secret per launch, and restarts it (`DbDataGateway/README.md`, "32-bit ODBC").
- Arrow IPC compresses column buffers with LZ4 or ZSTD.
- Pairing a server with the console, and Scoop installs of Windows services through the shared service code.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| ODBCPROXY-1 | The proxy's protocol: the worker's Flight calls, read-only, with compressed Arrow batches, signed in by the pairing trust in place of the launch secret; a statement that writes is refused | none | M | tests: a query returns compressed batches; a write is refused; a caller without the pairing trust is refused |
| ODBCPROXY-2 | The proxy as a Windows service: one program built for x64 and x86 (`dbdatakit-proxy-x64` and `dbdatakit-proxy-x32`), installed by Scoop through the service-install command, with its ACLs and event-log source, and paired with a console on another machine; x64 and x86 run as two services of the same code, unless one service with a 32-bit child process proves simpler | ODBCPROXY-1 | M | a Windows CI job installs it with Scoop and pairs it with a console |
| ODBCPROXY-3 | The proxy's configuration published by the console: its ODBC sources (connection string with secret references, bitness), edited on a console screen; the proxy keeps a copy and serves from it after a restart | ODBCPROXY-2 | M | a console test publishes a source and the proxy serves it, also after a restart with the console stopped |
| ODBCPROXY-4 | The Runner and the Gateway read through the proxy: a connection kind that names the proxy and its source; Sync, Build and integration tasks use it | ODBCPROXY-3 | M | a Runner task reads rows from a proxy source in a test |

## Open designs

- Native AOT for the proxy, so no 32-bit .NET runtime is deployed. Not needed for the first release.

## Needs from other subjects

## Proposed decisions

## Shared areas touched

- `DbDataGateway.Worker`, `DbDataGateway.Core` (worker protocol), the pairing code, `DbDataKit.Connections*`, `dist/` (Scoop), `docs/ui-editors.md`.
