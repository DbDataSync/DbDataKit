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
- The proxy's protocol, its server and its client connection: the library `DbDataKit.OdbcProxy` (`docs/odbc-proxy.md`). A program
  that hosts it, its configuration and its callers do not exist yet.
- The SSAS executor (`DbDataKit.Semantic.Ssas`) uses ADOMD.NET, which runs only on Windows; the CI job `semantic-ssas` runs on Windows.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| ODBCPROXY-2 | The proxy as a Windows service: one program built for x64 and x86 (`dbdatakit-proxy-x64` and `dbdatakit-proxy-x32`), installed by Scoop through the service-install command, with its ACLs and event-log source, and paired with a console on another machine; x64 and x86 run as two services of the same code, unless one service with a 32-bit child process proves simpler | none | M | a Windows CI job installs it with Scoop and pairs it with a console |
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

### ODBCPROXY-P1: a caller's credential is bound to its TLS client certificate (security; awaiting the owner)

A Runner on a Linux machine reads the source `sales` through the proxy on a Windows machine. The console signs it a credential for its group and
`sales`. If that credential leaked (a log, a copied configuration), anyone could read `sales` until it expires.

Options:

1. **Built.** The credential names the SHA-256 fingerprint of the caller's TLS client certificate; the proxy requires a client certificate and
   refuses a credential presented over a connection whose certificate does not match. A leaked credential is useless without the caller's private
   key. A credential lasts at most 366 days. The console cannot use a credential it signed for someone else, since it lacks their key; it could
   still sign one for a key of its own, so the console stays the root of trust, as it is for pairing.
2. A plain bearer credential (no binding), short-lived and renewed by the caller through the console. Simpler, but a leak works until expiry and
   every caller needs the console reachable to renew.
3. Each call signed with the caller's own key (no TLS client certificate). Same protection as option 1, with a signature format of our own to
   keep.

Recommendation: option 1, built as `docs/odbc-proxy.md`, "The caller's credential", describes.

### ODBCPROXY-P2: how the proxy checks that a statement is one `SELECT` (security; awaiting the owner)

A caller sends `SELECT * INTO copy FROM orders` or `SELECT 1; DELETE FROM orders`. The proxy must refuse both before the driver sees them, for
drivers whose SQL dialect the suite does not parse.

Options:

1. **Built.** The shared read-only check the Gateway uses (`ReadOnlyPolicy`): a lexical check that accepts one statement starting with `SELECT`
   or `WITH` and refuses the words that write or call (`INTO`, `CALL`, `EXEC`, ...) outside strings and comments, plus ODBC's read-only access
   mode on the connection; a host may plug in a full parser. It can refuse a read that uses one of those words as a name, which the caller fixes
   by quoting it.
2. A full parser (polyglot-sql) per engine. It has no ODBC dialect and no native library for 32-bit Windows, so it cannot cover the drivers the
   proxy is for.
3. No statement check, relying on the access mode and the source's login alone. Many ODBC drivers ignore the access mode.

Recommendation: option 1, built; the source's login stays the real limit (`docs/odbc-proxy.md`, "What the proxy refuses").

## Shared areas touched

- `DbDataGateway.Worker`, `DbDataGateway.Core` (worker protocol), the pairing code, `DbDataKit.Connections*`, `DbDataKit.Semantic.Ssas`, `dist/`
  (Scoop), `docs/ui-editors.md`.
