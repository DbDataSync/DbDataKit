# CONNECTIONS: connection kinds, their forms and their tests

## Goal

Every kind of connection the suite can use (databases, files, HTTP, and the kinds that come later) has a form in the console to make and edit it, a
**Test** that signs in and tries what the binding allows, and a channel rule that never lets a non-production channel reach production's connection.
Each kind is proven against a real system before it is called supported.

## What exists today

- Connection kinds in `connection/2` (`DbDataKit.Connections.*`): the databases, `http`, `model-provider`, SFTP, FTPS, SCP, SMB, S3 and Azure Blob
- The `smb` kind reaches a share by its UNC path as the Windows account a service runs as, so it works only on Windows. From the Linux containers it waits for the open design "SMB from the containers" in KERBEROS (the owner accepts less SMB support while the containers land, 2026-12-06).
  (`docs/integrations.md`).
- A binding names the connection a slot uses in a channel; a Runner task and a console delivery channel in a non-production channel use that channel's connection or are refused, also when the bindings file is edited by hand
  (`docs/integrations.md`, section 8; `docs/channel-bindings.md`).
- A Workspace draft's Secrets tab lists every secret reference of the project with where its deploys bound it on a Runner and whether that Runner holds it, and the sync Designer's `Secret` parameters pick from it (`DbDataWorkspace/README.md`).
- The console's Connections page has a form per kind for `sftp`, `scp`, `ftps`, `smb`, `s3`, `azure-blob` and `smtp` over the connection's text, and Test signs in and lists the connection's folder (`docs/integrations.md`, "The form of a connection").
- SANDBOX holds the designs for hosted connections, connectors as packages and their connection conformance suites.
- A Sync run on a Runner takes the address and user from the connection file in the package and only the password from the binding, found by
  the connection's name.
- Build's Flight SQL login (`Shared/src/DbDataKit.Build.Execution/FlightSqlLogin.cs`) still runs `token_command` and reads `token_env`, which the
  shared provider refuses (`Shared/src/DbDataKit.Connections.FlightSql/FlightSqlProvider.cs`); they go when the Runner opens Build's connections.

## Direction

One connection system for the whole suite. Build, Sync and the Store run only as libraries, in the Workspace and in Runner tasks. Build and Sync
currently turn the shared connection file into models of their own and get their logins their own way; they move onto the shared connection code.

- **A project holds connection slots, not connections.** A project's connection file is a slot: it says what the project needs (the engine, the
  dialect, the access and the engine's own settings) and carries no address and no login. A published package carries no server names. Addresses
  and logins live only in the connections of the console's configuration.
- **A channel fills each slot.** A Runner's channel binding names the connection that fills a slot in that channel. **Configure connection** (today's **Set up for development**, which works in any channel, not only `dev`) binds a
  connection the person picks or creates in the console to the slot in the channel they pick, instead of copying the project's file. Refresh, Describe and Test read on the Runner
  through the connection the slot is bound to in the chosen channel, so metadata can be read before anything is published.
- **The Runner opens the connection.** In a Runner task, Build and Sync ask the Runner for the connection bound to their slot and get it open with
  its login resolved; they resolve no secret reference themselves. A connection routed through an ODBC proxy (an `odbc` connection with an
  `odbc_proxy` section) is routed by the Runner with its own suite certificate, and Build and Sync do not know the proxy is there. The proxy is an
  internal route, not a connection type.
- **Logins follow the side.** A source opens with its connection's read login and a target with its write login, and read never falls back to
  write. A step that writes to a source, such as enabling change tracking, needs a source connection that allows writing. A separate
  administration login for DDL and such setup may come later.
- **One slot form.** The Workspace edits every project kind's slots with one shared form, each kind adding its own settings section. The
  console's connection form edits the connections that fill them, with the same field definitions where they overlap.
- **Settings only one engine uses** stay in that engine's own section of the shared file.

Tasks are written when the owner asks for them.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CONNECTIONS-1 | The console's connection form (`Shared/web/console/src/connectionForms.ts`) gains the fields still to come: a Kerberos account where a kind signs in with one (the accounts `GET /api/v1/kerberos/accounts` of the Runner or the Gateway lists); for a connection read through an ODBC proxy, the `odbc_proxy` section, `proxy` (a joined proxy's name) and `source` (`docs/odbc-proxy.md`, "Reading through the proxy"): a joined proxy picked from the console's list of joined proxies and one of its published sources (the loader already refuses the connection's own address, connection string and login beside it, and the section's old `address`, `group` and `certificate`); and the form of the other kinds, with Test | none | S | vitest: the form of a kind that signs in with a Kerberos account offers the accounts the Runner or Gateway holds, and the form of an `odbc` connection offers the joined proxies and their sources and hides the address, connection string and login while it is set |
| CONNECTIONS-2 | The database is part of a connection, never of a project's slot: two databases on one SQL Server are two connections. When a person makes a SQL Server connection in the console, its form (CONNECTIONS-1) lists the databases the login can open (`sys.databases`, read by `SqlServerCatalogReader`'s catalog list where the connection is tested), so the person picks one instead of typing it. A PostgreSQL connection names its one database, as today | CONNECTIONS-1 | M | a SQL Server conformance test: a login that reads two databases sees both in the form's list, and the connection made from the second reads its tables |

## Needs from other subjects

- SANDBOX: hosted connections and connectors as packages; this subject's kinds become connectors there.

## Shared areas touched

- `DbDataKit.Connections.*`, the console's connection screens (`Shared/web/console`), `DbDataKit.Delivery`, `docs/integrations.md`.

## Proposed decisions
