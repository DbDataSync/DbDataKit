# CONNECTIONS: connection kinds, their forms and their tests

## Goal

Every kind of connection the suite can use (databases, files, HTTP, and the kinds that come later) has a form in the console to make and edit it, a
**Test** that signs in and tries what the binding allows, and a channel rule that never lets a non-production channel reach production's connection.
Each kind is proven against a real system before it is called supported.

## What exists today

- Connection kinds in `connection/2` (`DbDataKit.Connections.*`): the databases, `http`, `model-provider`, SFTP, FTPS, SCP, SMB, S3 and Azure Blob
- The `smb` kind reaches a share by its UNC path as the Windows account a service runs as, so it works only on Windows. From the Linux containers it waits for the open design "SMB from the containers" in KERBEROS (the owner accepts less SMB support while the containers land, 2026-12-06).
  (`docs/integrations.md`).
- A Runner receives a console connection only through a channel binding: the console hands it a copy when a slot is bound or sent again; the console copies no connection between servers (`docs/channel-bindings.md`, "The runner: what it keeps and how the console hands it a connection").
- A binding names the connection a slot uses in a channel; a Runner task and a console delivery channel in a non-production channel use that channel's connection or are refused, also when the bindings file is edited by hand
  (`docs/integrations.md`, section 8; `docs/channel-bindings.md`).
- A Workspace draft's Secrets tab lists every secret reference of the project with where its deploys bound it on a Runner and whether that Runner holds it, and the sync Designer's `Secret` parameters pick from it (`DbDataWorkspace/README.md`).
- The console's Connections page has a form per kind for `sftp`, `scp`, `ftps`, `smb`, `s3`, `azure-blob` and `smtp` over the connection's text, and Test signs in and lists the connection's folder (`docs/integrations.md`, "The form of a connection").
- The console keeps database connections, with a form per engine: the server and its one database (two databases on one server are two connections), a password as a secret reference, an `integrated` login's Kerberos account picked from the accounts the Runners and Gateways hold, and for an `odbc` connection the joined ODBC proxy and its source. Test runs on a Runner the person picks, through the Runner's operation `connection test`, and lists the databases a SQL Server login can open for the form to offer (`docs/integrations.md`, "A database connection").
- SANDBOX holds the designs for hosted connections, connectors as packages and their connection conformance suites.
- Every task of a Sync replication set on a Runner asks the Runner for each connection's slot and signs in with the connection the channel
  binds, whatever it is named (`ChannelConnections` in `DbDataKit.Sync.Engine`, `DbDataRunner/README.md`, "How a Sync set's tasks open their
  connections"): its definition as the Runner keeps it gives the engine, address, TLS, timeouts and properties, and Sync's own file adds only
  Sync's settings. Both sides open with the bound connection's one login, unlike "Logins follow the side" below; a source the set only reads,
  left unbound in a channel, opens with the read login of production's binding. A slot bound to an `odbc` connection with an `odbc_proxy`
  section is opened by the Runner and read by the task through the database connection API (Sync's `Odbc` driver, a source only).
- Build and Sync make every database connection with the shared providers (`DbDataKit.Connections.*`); `scripts/check_shared_connections.py`
  fails on a Build or Sync source file that makes one with a client library of its own. Build reads its logins from the environment
  the Runner writes (`DBDATAKIT_BUILD_<SLOT>_READ|WRITE`), except for a source behind the ODBC proxy, which it asks the Runner to open
  (`DbDataRunner/README.md`, "How a Build project's tasks open a source behind the ODBC proxy").
- Build's Flight SQL login carries its token in the login value the Runner resolves from its `vault:` reference; `token_env` and `token_command`
  are refused, naming the option, by the shared `FlightSqlLoginValue` (`DbDataBuild/docs/operations.md`, "Flight SQL setup").

## Direction

One connection system for the whole suite. Build, Sync and the Store run only as libraries, in the Workspace and in Runner tasks. Build and Sync
currently turn the shared connection file into models of their own and get their logins their own way; they move onto the shared connection code.

- **A project holds connection slots, not connections.** A project's connection file is a slot: it says what the project needs (the engine, the
  dialect, the access and the engine's own settings) and carries no address and no login. A published package carries no server names. Addresses
  and logins live only in the connections of the console's configuration.
- **A channel fills each slot.** A Runner's channel binding names the connection that fills a slot in that channel. **Configure connection** (today's **Set up for development**, which works in any channel, not only `dev`) binds a
  connection the person picks or creates in the console to the slot in the channel they pick, instead of copying the project's file. Refresh, Describe and Test read on the Runner
  through the connection the slot is bound to in the chosen channel, so metadata can be read before anything is published.
- **A connection is set where it makes sense.** A connection is picked or changed on whatever screen fits the moment, for any service or
  group that uses it: during a deployment, or on the service or group (a Gateway, a Runner, a group of either) after it is deployed. No one
  screen owns it.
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

## Needs from other subjects

- SANDBOX: hosted connections and connectors as packages; this subject's kinds become connectors there.

## Shared areas touched

- `DbDataKit.Connections.*`, the console's connection screens (`Shared/web/console`), `DbDataKit.Delivery`, `docs/integrations.md`.

## Proposed decisions
