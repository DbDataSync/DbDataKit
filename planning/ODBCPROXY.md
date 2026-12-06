# ODBCPROXY: the Windows ODBC proxy

## Goal

Windows-only and 32-bit ODBC drivers are read through a proxy that runs as a Windows service, paired with a console on any machine and configured by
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

## Open designs

- Native AOT for the proxy, so no 32-bit .NET runtime is deployed. Not needed for the first release.
- Pass-through credentials (an end user's own database login, as the Gateway takes them for an ODBC source today) through the proxy. The first
  release serves stored logins only.

## Needs from other subjects

- SEMANTICS-6, -8 and -9: the SSAS executor, by ODBCPROXY-P1.

## Proposed decisions

### ODBCPROXY-P1: SSAS is read through the Windows proxy (default, awaiting the owner)

**Context.** The Gateway runs semantic models on SSAS through ADOMD.NET, which runs only on Windows. A Gateway in a Linux container cannot load it.

**Scenario.** Lena's company keeps its sales cube in SSAS. After the move to containers, a person opens a page whose semantic model runs on that
cube. The Gateway in its Linux container has no ADOMD.NET to call.

**Options.**

1. The proxy serves SSAS through an ODBC driver for SSAS installed beside it, as any other ODBC source: MDX, DAX (`EVALUATE`) and the
   `$SYSTEM` DMV queries are reads, so the proxy's read-only rule accepts them for an SSAS source. Microsoft ships OLE DB (MSOLAP) and ADOMD.NET for
   SSAS, not an ODBC driver, so this needs a driver the owner already has or buys (a third-party one), or SQL Server's `OPENQUERY` through a linked
   server. The SSAS executor moves from ADOMD.NET's objects to rows over the proxy.
2. The proxy runs the SSAS executor's queries with ADOMD.NET itself and returns Arrow batches; the Gateway's SSAS connection names the proxy. No
   extra driver; a second client kind in the proxy.
3. The Gateway reaches SSAS over HTTP (`msmdpump.dll` on IIS) with an XMLA client written for Linux. A large client to write and keep.
4. SSAS is no longer supported from containers.

**Recommendation.** Option 1 where an ODBC driver for SSAS is available (the owner's ODBC route), with option 2 as the fallback; either keeps the
Windows-only client on the proxy and reuses its pairing, protocol, audit and install. The spike (CTRIMAGE-1) runs an MDX, a DAX and a DMV query
through the ODBC driver the owner names. A task is added to this subject when the owner answers.

## Shared areas touched

- `DbDataGateway.Worker`, `DbDataGateway.Core` (worker protocol), the pairing code, `DbDataKit.Connections*`, `DbDataKit.Semantic.Ssas`, `dist/`
  (Scoop), `docs/ui-editors.md`.
