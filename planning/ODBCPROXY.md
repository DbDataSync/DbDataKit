# ODBCPROXY: the Windows ODBC proxy

## Goal

Windows-only and 32-bit ODBC drivers, and SSAS through ADOMD.NET, are read through a proxy that runs as a Windows service, joined to a console on any machine and configured by
it, so the suite in its Linux containers can read their data. The proxy is read-only: no Sync target writes through it. The overall design is the
plan [CONTAINERS](plans/CONTAINERS.md) and its [direction](plans/CONTAINERS/DIRECTION.md).

## What exists today

- The Gateway's 32-bit ODBC worker (`DbDataGateway.Worker`, `dbdatagateway-worker.exe`) and its Windows CI job are still in the repository, though
  no release carries them; the 32-bit proxy replaces them, and CI-45 deletes them.
- Arrow IPC compresses column buffers with LZ4 or ZSTD.
- Joining a server to the console by the command the console gives (a join token and the root's fingerprint), and Scoop installs of Windows services through the shared service code.
- The proxy's protocol, its server and its client connection: the library `DbDataKit.OdbcProxy` (`docs/odbc-proxy.md`).
- The proxy's two programs, `dbdatakit-proxy-x64` and `dbdatakit-proxy-x32` (`DbDataOdbcProxy/`): each a Windows service installed with Scoop and
  joined to a console by the command the console prints (`docs/odbc-proxy.md`, "The proxy as a Windows service").
- The proxy's sources, published from the proxy's screen in the console, with their logins in the proxy's own store, and its audit of each read
  with the calling group and the run or person the caller names (`docs/odbc-proxy.md`, "Its sources" and "Its audit").
- A database connection of engine `odbc` with an `odbc_proxy` section (the proxy's address, the pin of its certificate, the source) is read through the proxy by a Runner task's hosted connection (`docs/odbc-proxy.md`, "Reading through the proxy").
- The SSAS executor (`DbDataKit.Semantic.Ssas`) uses ADOMD.NET, which runs only on Windows; the CI job `semantic-ssas` runs on Windows.
- A source of the proxy whose engine is `ssas` is an Analysis Services database the proxy reads with ADOMD.NET for a Gateway on Linux: queries only, an account that can only read (`docs/odbc-proxy.md`, "Analysis Services through the proxy"); the job `semantic-ssas` reads a model through a proxy on a loopback port (`SsasThroughProxyTests`).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| ODBCPROXY-4 | **A Runner presents its certificate and credential to the proxy by the suite's policy.** A Runner task reads a proxy source today: a database connection of engine `odbc` with an `odbc_proxy` section (address, certificate pin, source) opens through the connector runtime, which checks the proxy's address against the outbound list and takes the certificate and credential it presents from the host that starts it (`ConnectorRuntimeOptions.OdbcProxyCredentials`); a Runner host gives it none yet, so the open is refused with the code `odbc-proxy-no-credential`. What is left is that host part: the Runner presents its suite certificate, and the proxy decides the read by the policy (TRUST-2). In the same change the `odbc_proxy` section names a joined proxy and its source (`proxy: winsrv01`, `source: sales`) in place of the address and certificate pin: the Runner takes the proxy's address from the console's list of joined servers and checks the proxy by its suite certificate, and a section that still has `address` or `certificate` is refused with a message naming the file and the key (`docs/odbc-proxy.md` and `docs/formats.json` updated, a breaking change in the release notes). Why not now: TRUST-2 replaces the signed credential this part would otherwise build | TRUST-2 | M | a Runner of a group the policy lists reads a proxy source on a real proxy named only by its joined name, and a Runner of a group it does not list is refused; a connection with `address` or `certificate` in its `odbc_proxy` section is refused naming the file and the key |
| ODBCPROXY-5 | **A Gateway presents its certificate and credential to the proxy by the suite's policy.** A Gateway reads a model's Analysis Services source through the proxy today: the model's connection names the proxy (`proxy=https://host:port;certificate=sha256:...;source=name`), the executor sends the DAX to the proxy (`ProxySsasExecutor`), and the proxy runs queries only with ADOMD.NET, refusing an XMLA or TMSL command and an account that may process or change the database. The certificate and credential the Gateway presents come from the host that loads its models (`SemanticModelsLoader.Load`, `proxyCredentials`); the Gateway host gives none yet, so such a connection cannot be read. What is left is that host part: the Gateway presents its suite certificate, and the proxy decides the read by the policy (TRUST-2); in the same change the model's connection names a joined proxy and its source (`proxy=winsrv01;source=name`) in place of the address and certificate pin, as ODBCPROXY-4 does for a Runner's connection, and the old form is refused naming the model and the key. Why not now: TRUST-2 replaces the signed credential this part would otherwise build | TRUST-2 | S | a Gateway of a group the policy lists reads a model's Analysis Services source through a real proxy, and a Gateway of a group it does not list is refused; a model's connection with the proxy's address or certificate is refused naming the model and the key |
| ODBCPROXY-7 | **The proxy's check in the test-domain lab's Analysis Services.** The lab's `ssas1` runs Analysis Services in Tabular mode under a domain account, with a domain user and group for each role and the semantic suite passing against it from `srv1` (`testenv/windows-domain/README.md`, "Analysis Services"). What is left: ODBCPROXY-5's proxy on `srv1` signs in to `ssas1` as `LAB\ssas-proxy` (a member of `ssas-readers`, already made) and runs a query of the lab's model, getting the rows `lab.sh ssas-check` shows for `ssas-reader`; a proxy signed in as `ssas-processor` or `ssas-dbadmin` is refused as SEMANTICS-9 says; the steps go into the lab's README | ODBCPROXY-5 | S | the proxy on `srv1` reads the model's `Budget` rows from `ssas1` as `LAB\ssas-proxy` and refuses `LAB\ssas-processor` and `LAB\ssas-dbadmin` (checked by hand in the lab, since no runner is in a domain) |

## Open designs

- Build and Sync open a source with their own code today, not with the shared connection code a Runner task's hosted connection and the
  connectors use, so they refuse an `odbc` connection with an `odbc_proxy` section, naming the file. The proxy is our internal route, not a
  connection type: once Build and Sync open their connections with the shared code (CONNECTIONS, "Direction"), the Runner routes such a
  connection through the proxy for them as it does for a task's hosted connection.
- Native AOT for the proxy, so no 32-bit .NET runtime is deployed. Not needed for the first release.
- Pass-through credentials (an end user's own database login, as the Gateway takes them for an ODBC source today) through the proxy. The first
  release serves stored logins only.

## Needs from other subjects

- TRUST-2: ODBCPROXY-4 and ODBCPROXY-5 are finished when a Runner presents its suite certificate to the proxy and the proxy decides the read by the policy; until then the credential is a lab step (a signed credential made by hand with the library).
- SEMANTICS-6, -8 and -9: their SSAS work is done in the proxy's SSAS executor (ODBCPROXY-5), which the Gateway reaches through the proxy.
- TRUST: who may read a source through the proxy is the suite's policy, over the suite's certificates; TRUST-2 removes the signed grant
  (`x-odbc-proxy-grant`). ODBCPROXY-4 and ODBCPROXY-5 build the reads and leave the caller's credential to TRUST-2 (owner, 2026-12-22).
- OPENBAO: the proxy's sources' logins move to OpenBao (OPENBAO-3).

## Shared areas touched

- `DbDataGateway.Worker`, `DbDataGateway.Core` (worker protocol), the shared join code (`ServerJoin`), `DbDataKit.Connections*`, `DbDataKit.Semantic.Ssas`, `dist/`
  (Scoop), `docs/ui-editors.md`.
