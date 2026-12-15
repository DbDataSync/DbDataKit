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
- The proxy's protocol, its server and its client connection: the library `DbDataKit.OdbcProxy` (`docs/odbc-proxy.md`).
- The proxy's two programs, `dbdatakit-proxy-x64` and `dbdatakit-proxy-x32` (`DbDataOdbcProxy/`): each a Windows service installed with Scoop and
  joined to a console by the command the console prints (`docs/odbc-proxy.md`, "The proxy as a Windows service"). They serve no source yet; their
  configuration and their callers do not exist yet.
- The SSAS executor (`DbDataKit.Semantic.Ssas`) uses ADOMD.NET, which runs only on Windows; the CI job `semantic-ssas` runs on Windows.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| ODBCPROXY-3 | The proxy's configuration published by the console: its ODBC sources (connection string with secret references, bitness), edited on a console screen; the logins are kept in the proxy's own secret store; the proxy keeps a copy and serves from it after a restart; each read is audited with the calling service and the run or person | none | M | a console test publishes a source and the proxy serves it, also after a restart with the console stopped; a read's audit entry names the caller |
| ODBCPROXY-4 | The Runner and the Gateway read through the proxy: a connection kind that names the proxy and its source, in the Runner's outbound list; Sync sources, Build and integration tasks use it; the connection form (CONNECTIONS-1) offers it | ODBCPROXY-3 | M | a Runner task reads rows from a proxy source in a test, and a Sync replication whose target is a proxy source is refused naming the rule |
| ODBCPROXY-5 | SSAS through the proxy: the proxy runs the SSAS executor's queries with ADOMD.NET on Windows and returns Arrow batches over its protocol; the Gateway's SSAS connection names the proxy and its SSAS source; only queries are run (MDX, DAX `EVALUATE`, `$SYSTEM` DMV queries through ADOMD.NET's reader), never an XMLA command that processes or changes a model; a role that can write is refused as SEMANTICS-9 says | ODBCPROXY-3 | M | the `semantic-ssas` job (Windows, with SSAS) runs a model's query from a Gateway through the proxy and gets its rows; an XMLA command is refused naming the rule |

## Open designs

- Native AOT for the proxy, so no 32-bit .NET runtime is deployed. Not needed for the first release.
- Pass-through credentials (an end user's own database login, as the Gateway takes them for an ODBC source today) through the proxy. The first
  release serves stored logins only.

## Needs from other subjects

- SEMANTICS-6, -8 and -9: their SSAS work is done in the proxy's SSAS executor (ODBCPROXY-5), which the Gateway reaches through the proxy.

## Proposed decisions

### ODBCPROXY-P3: the Scoop install opens the Windows Firewall for the proxy on domain and private networks

Awaiting the owner. The console and the services that read through the proxy are on other machines, so the proxy's two ports must be reachable
from the network. Example: an administrator runs `scoop install -g dbdatakit-proxy-x64` on `winsrv01`; a Runner on a Linux host then reads `sales`
through `winsrv01:7881`. Options:

- (a) The install adds an inbound rule named after the service (`DbDataOdbcProxy64`) that allows the program it registered, on the domain and private
  network profiles, and the uninstall removes it. A public network stays closed. This is built (`dist/service-scripts.ps1`, `"firewall": true` in
  `DbDataOdbcProxy/dist-x64.json`).
- (b) The install opens nothing; the administrator adds a rule by hand, and the notes say which. A first read from a Runner fails with a timeout until
  then.
- (c) As (a), on every profile, public included.

Recommendation: (a). The proxy refuses every read without a console-signed credential and the caller's own certificate, and its management API
answers only a paired console's token, so opening it on trusted networks adds no access a caller could use without the console; (b) makes every
install fail its first read for a reason the administrator cannot see from the suite.

### ODBCPROXY-P4: the proxy listens on every address of the machine by default

Awaiting the owner. The other services of the suite default to `localhost` for their management API on Windows installs (the Gateway's is on this
machine only). The proxy is managed and read from another machine, so a loopback default would make every install edit `server.yaml` before the
console can join it. Example: `dbdatakit-proxy-x64 server run` with no `listen:` line takes `https://0.0.0.0:7880` (management) and
`https://0.0.0.0:7881` (Flight). Options:

- (a) Every address by default, pinned in `server.yaml` at the first start; `listen:`, `flight_listen:`, `--listen` and `--flight-listen` narrow it.
  This is built (`ProxyProgram.DefaultListen`).
- (b) `localhost` by default, and the join command takes the address to listen on.

Recommendation: (a), for the reasons in ODBCPROXY-P3: both listeners refuse every caller the console has not vouched for.

### ODBCPROXY-P5: both programs ship self-contained

Awaiting the owner. A machine with only 32-bit drivers needs the 32-bit .NET runtime for `dbdatakit-proxy-x32`, which Windows does not have by default
and the other products never ask for. Example: `scoop install -g dbdatakit-proxy-x32` on a machine with no .NET works at once. Options:

- (a) Each zip carries its own runtime (`--self-contained`), about 70 MB per program, and the program needs nothing installed. This is built (the
  CI job `scoop-windows` of `dbdataodbcproxy-ci.yml` publishes it so).
- (b) Framework-dependent zips, as the other products ship, and the notes ask for the x64 or x86 ASP.NET Core runtime.

Recommendation: (a) until Native AOT (an open design above) makes the programs smaller.

## Shared areas touched

- `DbDataGateway.Worker`, `DbDataGateway.Core` (worker protocol), the pairing code, `DbDataKit.Connections*`, `DbDataKit.Semantic.Ssas`, `dist/`
  (Scoop), `docs/ui-editors.md`.
