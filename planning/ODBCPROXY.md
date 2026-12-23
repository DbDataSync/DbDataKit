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
- A database connection of engine `odbc` with an `odbc_proxy` section (the joined proxy's name and the source) is read through the proxy by a Runner task's hosted connection: the Runner finds the proxy in the list of joined proxies the console publishes with the trust policy, presents its suite certificate and takes only that proxy's (`docs/odbc-proxy.md`, "Reading through the proxy").
- The SSAS executor (`DbDataKit.Semantic.Ssas`) uses ADOMD.NET, which runs only on Windows; the CI job `semantic-ssas` runs on Windows.
- A source of the proxy whose engine is `ssas` is an Analysis Services database the proxy reads with ADOMD.NET for a Gateway on Linux: queries only, an account that can only read (`docs/odbc-proxy.md`, "Analysis Services through the proxy"); the job `semantic-ssas` reads a model through a proxy on a loopback port (`SsasThroughProxyTests`).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| ODBCPROXY-5 | **A Gateway presents its certificate and credential to the proxy by the suite's policy.** A Gateway reads a model's Analysis Services source through the proxy today: the model's connection names the proxy (`proxy=https://host:port;group=name;source=name`), the executor sends the DAX to the proxy (`ProxySsasExecutor`), and the proxy runs queries only with ADOMD.NET, refusing an XMLA or TMSL command and an account that may process or change the database. The Gateway presents its suite certificate (`SemanticModelsLoader.Load`, `proxyClient`), and the proxy decides each source read by the policy's `read_source` rule (`docs/odbc-proxy.md`). What is left: the model's connection names a joined proxy and its source (`proxy=winsrv01;source=name`) in place of the address and group, finding the proxy in the policy's list of joined proxies (`JoinedProxy.Find`, `OdbcProxyEndpoint.Of`) as a Runner's connection does, and the old form is refused naming the model and the key; and the read on a real proxy that the done-when names. | - | S | a Gateway of a group the policy lists reads a model's Analysis Services source through a real proxy, and a Gateway of a group it does not list is refused; a model's connection with the proxy's address or certificate is refused naming the model and the key |
| ODBCPROXY-7 | **The proxy's check in the test-domain lab's Analysis Services.** The lab's `ssas1` runs Analysis Services in Tabular mode under a domain account, with a domain user and group for each role and the semantic suite passing against it from `srv1` (`testenv/windows-domain/README.md`, "Analysis Services"). What is left: ODBCPROXY-5's proxy on `srv1` signs in to `ssas1` as `LAB\ssas-proxy` (a member of `ssas-readers`, already made) and runs a query of the lab's model, getting the rows `lab.sh ssas-check` shows for `ssas-reader`; a proxy signed in as `ssas-processor` or `ssas-dbadmin` is refused as SEMANTICS-9 says; the steps go into the lab's README | ODBCPROXY-5 | S | the proxy on `srv1` reads the model's `Budget` rows from `ssas1` as `LAB\ssas-proxy` and refuses `LAB\ssas-processor` and `LAB\ssas-dbadmin` (checked by hand in the lab, since no runner is in a domain) |

## Proposed decisions

### ODBCPROXY-P8: a Runner learns where a joined proxy listens from the signed policy (awaiting the owner)

A Runner task opens a connection whose file says `odbc_proxy: { proxy: winsrv01-x32, source: sales }`. The Runner needs the proxy's address and
the peer its certificate must name.

- A (built, recommended): the console lists every joined proxy (name, instance id, group, Flight address) in the policy it signs and publishes to
  every service (`proxies` in `published-policy/1`), and publishes again when a proxy joins. The Runner finds the name in the policy it holds, so
  a read works while the console is down, and the list cannot be changed without the policy key. Every service sees every proxy's name and
  address, which says nothing about who may read what: that stays the `read_source` rules.
- B: the Runner asks the console for the proxy's address at each open, on the console's listener for peers. Always current, but a read fails
  while the console is down, which the rest of the suite avoids, and it is a new call between services.
- C: the console writes a `proxies.yaml` into each Runner group's part of its configuration repository. It works offline too, but every group's
  part changes when any proxy joins, and the Gateway (ODBCPROXY-5) would need the same file in its part.

### ODBCPROXY-P9: the 32-bit proxy joins under the machine's name with `-x32`, and the console learns the Flight port only at the join (awaiting the owner)

A machine `winsrv01` runs both programs. Before this change both joined under the name `winsrv01`, so a connection could not say which one it means.

- A (built, recommended): `dbdatakit-proxy-x64` joins as `winsrv01` and `dbdatakit-proxy-x32` as `winsrv01-x32`; a connection may also name a
  proxy by its instance id, and a name two joined proxies share (a lost proxy and its replacement, before the lost one is forgotten) is refused
  naming both instance ids. The proxy's join tells the console its Flight listener, and the console keeps it in `instances.yaml` (`flight:`).
  An administrator who moves the Flight listener joins the proxy again, and a proxy joined before this change is not listed until it joins again
  (the release notes say so).
- B: keep one name per machine and add the bitness to the connection (`proxy: winsrv01`, `bits: 32`): one more key to write, for the case of two
  programs on one machine only.
- C: as A, and the console also refreshes the Flight port from the proxy's status when it asks how its servers are, so a moved listener needs no
  new join. More code in the console's status pass for a rare change; it can be added later without changing the format.

## Open designs

- Build and Sync open a source with their own code today, not with the shared connection code a Runner task's hosted connection and the
  connectors use, so they refuse an `odbc` connection with an `odbc_proxy` section, naming the file. The proxy is our internal route, not a
  connection type: once Build and Sync open their connections with the shared code (CONNECTIONS, "Direction"), the Runner routes such a
  connection through the proxy for them as it does for a task's hosted connection.
- Native AOT for the proxy, so no 32-bit .NET runtime is deployed. Not needed for the first release.
- Pass-through credentials (an end user's own database login, as the Gateway takes them for an ODBC source today) through the proxy. The first
  release serves stored logins only.

## Needs from other subjects

- TRUST: a Runner task's connection (`RunnerConnectorRuntime`, `ConnectorRuntimeOptions.OdbcProxyClient`) and a Gateway's Analysis Services executor
  (`ProxySsasExecutor`) present their host's suite certificate to the proxy, and the proxy decides each read by the policy's `read_source` rules
  (`OdbcProxyAccess`); the signed grant and `x-odbc-proxy-grant` are gone (`docs/odbc-proxy.md`, "Who may read a source").
- SEMANTICS-6, -8 and -9: their SSAS work is done in the proxy's SSAS executor (ODBCPROXY-5), which the Gateway reaches through the proxy.
- OPENBAO: the proxy's sources' logins move to OpenBao (OPENBAO-3).

## Shared areas touched

- `DbDataGateway.Worker`, `DbDataGateway.Core` (worker protocol), the shared join code (`ServerJoin`), `DbDataKit.Connections*`, `DbDataKit.Semantic.Ssas`, `dist/`
  (Scoop), `docs/ui-editors.md`.
