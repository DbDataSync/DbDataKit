# ODBCPROXY: the Windows ODBC proxy

## Goal

Windows-only and 32-bit ODBC drivers, and SSAS through ADOMD.NET, are read through a proxy that runs as a Windows service, joined to a console on any machine and configured by
it, so the suite in its Linux containers can read their data. The proxy is read-only: no Sync target writes through it. The overall design is the
plan [CONTAINERS](plans/CONTAINERS.md) and its [direction](plans/CONTAINERS/DIRECTION.md).

## What exists today

- The Gateway runs `Bitness: x86` ODBC sources in `dbdatagateway-worker.exe` (`DbDataGateway.Worker`, published `win-x86`, framework-dependent). The
  Gateway starts it, talks to it over loopback Arrow Flight guarded by a secret per launch, and restarts it (`DbDataGateway/README.md`, "32-bit ODBC").
- Arrow IPC compresses column buffers with LZ4 or ZSTD.
- Joining a server to the console by the command the console gives (a join token and the console's certificate thumbprint), and Scoop installs of Windows services through the shared service code.
- The proxy's protocol, its server and its client connection: the library `DbDataKit.OdbcProxy` (`docs/odbc-proxy.md`).
- The proxy's two programs, `dbdatakit-proxy-x64` and `dbdatakit-proxy-x32` (`DbDataOdbcProxy/`): each a Windows service installed with Scoop and
  joined to a console by the command the console prints (`docs/odbc-proxy.md`, "The proxy as a Windows service").
- The proxy's sources, published from the proxy's screen in the console, with their logins in the proxy's own store, and its audit of each read
  with the calling group and the run or person the caller names (`docs/odbc-proxy.md`, "Its sources" and "Its audit"). No service reads through it
  yet.
- The SSAS executor (`DbDataKit.Semantic.Ssas`) uses ADOMD.NET, which runs only on Windows; the CI job `semantic-ssas` runs on Windows.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| ODBCPROXY-4 | The Runner and the Gateway read through the proxy: a connection kind that names the proxy and its source, in the Runner's outbound list; Sync sources, Build and integration tasks use it; the connection form (CONNECTIONS-1) offers it | none | M | a Runner task reads rows from a proxy source in a test, and a Sync replication whose target is a proxy source is refused naming the rule |
| ODBCPROXY-5 | SSAS through the proxy: the proxy runs the SSAS executor's queries with ADOMD.NET on Windows and returns Arrow batches over its protocol; the Gateway's SSAS connection names the proxy and its SSAS source; only queries are run (MDX, DAX `EVALUATE`, `$SYSTEM` DMV queries through ADOMD.NET's reader), never an XMLA command that processes or changes a model; a role that can write is refused as SEMANTICS-9 says | none | M | the `semantic-ssas` job (Windows, with SSAS) runs a model's query from a Gateway through the proxy and gets its rows; an XMLA command is refused naming the rule |
| ODBCPROXY-6 | The proxy's sources in the central configuration: the console keeps each source, without its login, in its configuration repository with its history, and publishes it to the proxy, which keeps it as its local copy and serves from it while the console is down; logins stay in the proxy's own store, typed on the proxy's screen as today; the proxy reports the commit it holds, and the console shows a proxy that is behind or whose copy was changed and publishes the repository's version again; a lost proxy gets its sources back from the console and only its logins are typed again | CONFIG-3 | M | integration test: a source published in the console is in the repository's history and reaches the proxy, which serves it with the console stopped; a new proxy joined in place of a lost one receives the sources and refuses a read until its login is typed |

## Open designs

- Native AOT for the proxy, so no 32-bit .NET runtime is deployed. Not needed for the first release.
- Pass-through credentials (an end user's own database login, as the Gateway takes them for an ODBC source today) through the proxy. The first
  release serves stored logins only.

## Needs from other subjects

- SEMANTICS-6, -8 and -9: their SSAS work is done in the proxy's SSAS executor (ODBCPROXY-5), which the Gateway reaches through the proxy.

## Proposed decisions

### ODBCPROXY-P7: the run or person of a read is the caller's word, beside the group its credential proves (as built, awaiting the owner)

**Scenario.** A Runner of `runner-group-1` reads `sales` for run 42. It sends `x-odbc-proxy-for: run:42` with its credential, and the proxy's
audit records the console, `runner-group-1`, the credential's id, `sales`, `source.query`, `for run:42` and `ok`. The credential proves the group;
the run is what the Runner says.

**Options.**

1. As built: an optional header, recorded as the caller states it. The Runner's own run records say which run read what, and the two records can be
   matched by the time and the credential.
2. The console signs a credential per run or per person. The run is then proven, but the console has to be up for every run to start, and the
   credential, which lives up to 366 days today, becomes short-lived.

**Recommendation.** Option 1.

## Shared areas touched

- `DbDataGateway.Worker`, `DbDataGateway.Core` (worker protocol), the shared join code (`ServerJoin`), `DbDataKit.Connections*`, `DbDataKit.Semantic.Ssas`, `dist/`
  (Scoop), `docs/ui-editors.md`.
