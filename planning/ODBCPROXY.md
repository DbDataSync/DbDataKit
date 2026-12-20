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
| ODBCPROXY-7 | **Analysis Services in the test-domain lab** (owner, 2026-12-20: the lab is the one place with full control of an SSAS for consistent testing). CI's `semantic-ssas` job installs SSAS on a fresh `windows-2022` runner as its local administrator, so it cannot test what depends on a domain. The lab (`testenv/windows-domain`) gets a fourth VM, `ssas1` (Server Core, 2 processors, 4 GB, a domain member), built by the lab's Ansible from scratch: SQL Server 2022 Developer edition's Analysis Services in Tabular mode, its version pinned and defined once; the service under a domain account with its `MSOLAPSvc.3` SPNs, so Kerberos is used and checked with `klist`; CI's conformance model (`Shared/tests/DbDataKit.Semantic.Tests/conformance/ssas/model.tmsl.json`) deployed with the same data, by a reset script that puts the instance back to that known state before each run; domain groups in roles that cover the cases the suite needs: read-only, read with row-level security, one that can process or write (which SEMANTICS-9 refuses), the server's administrators, and a domain user with no role (refused). The semantic suite runs from `srv1` as a domain user with `DBDATAKIT_TEST_SSAS` pointing at `ssas1` and gets the same results as CI; then ODBCPROXY-5's proxy on `srv1` reads from `ssas1` under its own domain account. The steps and the variables go into the lab's README and `docs/semantic/ssas.md` | none | M | the lab's README builds `ssas1` from scratch and the semantic suite with `DBDATAKIT_TEST_REQUIRE_SSAS=true` passes from `srv1` against it under a domain account, each role giving its expected result (checked by hand in the lab, since no runner is in a domain) |

## Open designs

- Native AOT for the proxy, so no 32-bit .NET runtime is deployed. Not needed for the first release.
- Pass-through credentials (an end user's own database login, as the Gateway takes them for an ODBC source today) through the proxy. The first
  release serves stored logins only.

## Needs from other subjects

- SEMANTICS-6, -8 and -9: their SSAS work is done in the proxy's SSAS executor (ODBCPROXY-5), which the Gateway reaches through the proxy.

## Shared areas touched

- `DbDataGateway.Worker`, `DbDataGateway.Core` (worker protocol), the shared join code (`ServerJoin`), `DbDataKit.Connections*`, `DbDataKit.Semantic.Ssas`, `dist/`
  (Scoop), `docs/ui-editors.md`.
