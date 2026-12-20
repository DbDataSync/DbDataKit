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
| ODBCPROXY-7 | **The proxy's check in the test-domain lab's Analysis Services.** The lab's `ssas1` runs Analysis Services in Tabular mode under a domain account, with a domain user and group for each role and the semantic suite passing against it from `srv1` (`testenv/windows-domain/README.md`, "Analysis Services"). What is left: ODBCPROXY-5's proxy on `srv1` signs in to `ssas1` as `LAB\ssas-proxy` (a member of `ssas-readers`, already made) and runs a query of the lab's model, getting the rows `lab.sh ssas-check` shows for `ssas-reader`; a proxy signed in as `ssas-processor` or `ssas-dbadmin` is refused as SEMANTICS-9 says; the steps go into the lab's README | ODBCPROXY-5 | S | the proxy on `srv1` reads the model's `Budget` rows from `ssas1` as `LAB\ssas-proxy` and refuses `LAB\ssas-processor` and `LAB\ssas-dbadmin` (checked by hand in the lab, since no runner is in a domain) |

## Proposed decisions

### ODBCPROXY-P1: the Analysis Services media of the test-domain lab (awaiting the owner)

The lab's playbook installs Analysis Services on `ssas1` from SQL Server 2022 Developer edition's full media: the ISO `SQLServer2022-x64-ENU-Dev.iso` (1.1 GB) at `download.microsoft.com/download/3/8/d/38de7036-2433-4207-8eae-06e247e17b25/`, the address the Chocolatey package `sql-server-2022` downloads, pinned by its SHA-256 in `lab.conf` (`SSAS_ISO_URL`, `SSAS_ISO_SHA256`). Setup runs with `/IACCEPTSQLSERVERLICENSETERMS`, which accepts the Developer edition's licence terms for the lab (the owner accepted them for the Developer edition before). A person who runs the lab on their own machine accepts the same terms by keeping that address.

Example: a person copies the `ssas1` line and the two `SSAS_ISO_*` settings into their `lab.conf` and runs `lab.sh provision --limit ssas1`; `ssas1` downloads the ISO, the playbook stops when its hash differs from the pinned one, and setup installs only the Analysis Services feature.

- A. Keep the Developer 2022 ISO at this fixed address, pinned by hash (built; recommended). The version is the media you can name, check and rebuild with.
- B. Move to SQL Server 2025 Developer. No fixed full-media address for it was found (the one that resolved is the small Evaluation installer, which hangs when Microsoft stops supporting a version), so the lab would depend on a person downloading the media by hand and naming its path.
- C. Use an Evaluation edition. It needs a licence the owner has not accepted, and it expires.

Recommendation: A.

## Open designs

- Native AOT for the proxy, so no 32-bit .NET runtime is deployed. Not needed for the first release.
- Pass-through credentials (an end user's own database login, as the Gateway takes them for an ODBC source today) through the proxy. The first
  release serves stored logins only.

## Needs from other subjects

- SEMANTICS-6, -8 and -9: their SSAS work is done in the proxy's SSAS executor (ODBCPROXY-5), which the Gateway reaches through the proxy.

## Shared areas touched

- `DbDataGateway.Worker`, `DbDataGateway.Core` (worker protocol), the shared join code (`ServerJoin`), `DbDataKit.Connections*`, `DbDataKit.Semantic.Ssas`, `dist/`
  (Scoop), `docs/ui-editors.md`.
