# ODBCPROXY: the Windows ODBC proxy

## Goal

Windows-only and 32-bit ODBC drivers, and SSAS through ADOMD.NET, are read through a proxy that runs as a Windows service, paired with a console on any machine and configured by
it, so the suite in its Linux containers can read their data. The proxy is read-only: no Sync target writes through it. The overall design is the
plan [CONTAINERS](plans/CONTAINERS.md) and its [direction](plans/CONTAINERS/DIRECTION.md).

## What exists today

- The Gateway runs `Bitness: x86` ODBC sources in `dbdatagateway-worker.exe` (`DbDataGateway.Worker`, published `win-x86`, framework-dependent). The
  Gateway starts it, talks to it over loopback Arrow Flight guarded by a secret per launch, and restarts it (`DbDataGateway/README.md`, "32-bit ODBC").
- Arrow IPC compresses column buffers with LZ4 or ZSTD.
- Pairing a server with the console, and Scoop installs of Windows services through the shared service code.
- The SSAS executor (`DbDataKit.Semantic.Ssas`) uses ADOMD.NET, which runs only on Windows; the CI job `semantic-ssas` runs on Windows.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| ODBCPROXY-1 | The proxy's protocol: the worker's Flight calls, read-only, with compressed Arrow batches, over TLS with a pinned certificate; it listens on the machine's address, never relying on wslc's host loopback (which would open every listener on the host to the containers); a caller holds a credential per group and source that the console signs and cannot use itself, in place of the launch secret; a statement runs only as one parsed `SELECT`, with ODBC's read-only access mode set, and the source's login is the real limit; a failure carries its detail to the caller as the worker's does (ERRORDETAILS) | none | M | tests: a query returns compressed batches; a write, a `{call}`, a `SELECT INTO` and a batch are refused; a caller without a credential for the source is refused; the console's own credential reads nothing |
| ODBCPROXY-2 | The proxy as a Windows service: one program built for x64 and x86 (`dbdatakit-proxy-x64` and `dbdatakit-proxy-x32`), installed by Scoop through the service-install command, with its ACLs and event-log source, and paired with a console on another machine; x64 and x86 run as two services of the same code, unless one service with a 32-bit child process proves simpler | ODBCPROXY-1 | M | a Windows CI job installs it with Scoop and pairs it with a console |
| ODBCPROXY-3 | The proxy's configuration published by the console: its ODBC sources (connection string with secret references, bitness), edited on a console screen; the logins are kept in the proxy's own secret store; the proxy keeps a copy and serves from it after a restart; each read is audited with the calling service and the run or person | ODBCPROXY-2 | M | a console test publishes a source and the proxy serves it, also after a restart with the console stopped; a read's audit entry names the caller |
| ODBCPROXY-4 | The Runner and the Gateway read through the proxy: a connection kind that names the proxy and its source, in the Runner's outbound list; Sync sources, Build and integration tasks use it; the connection form (CONNECTIONS-1) offers it | ODBCPROXY-3 | M | a Runner task reads rows from a proxy source in a test, and a Sync replication whose target is a proxy source is refused naming the rule |
| ODBCPROXY-5 | SSAS through the proxy: the proxy runs the SSAS executor's queries with ADOMD.NET on Windows and returns Arrow batches over its protocol; the Gateway's SSAS connection names the proxy and its SSAS source; only queries are run (MDX, DAX `EVALUATE`, `$SYSTEM` DMV queries through ADOMD.NET's reader), never an XMLA command that processes or changes a model; a role that can write is refused as SEMANTICS-9 says | ODBCPROXY-3 | M | the `semantic-ssas` job (Windows, with SSAS) runs a model's query from a Gateway through the proxy and gets its rows; an XMLA command is refused naming the rule |

## Open designs

- Native AOT for the proxy, so no 32-bit .NET runtime is deployed. Not needed for the first release.
- Pass-through credentials (an end user's own database login, as the Gateway takes them for an ODBC source today) through the proxy. The first
  release serves stored logins only.

## Needs from other subjects

- SEMANTICS-6, -8 and -9: their SSAS work is done in the proxy's SSAS executor (ODBCPROXY-5), which the Gateway reaches through the proxy.

## Proposed decisions

## Shared areas touched

- `DbDataGateway.Worker`, `DbDataGateway.Core` (worker protocol), the pairing code, `DbDataKit.Connections*`, `DbDataKit.Semantic.Ssas`, `dist/`
  (Scoop), `docs/ui-editors.md`.
