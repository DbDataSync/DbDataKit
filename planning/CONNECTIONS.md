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

- Build and Sync read the shared `connection/2` file (`ConnectionDefinitionLoader`) and then map it onto models of their own: Build keeps a
  copy of the schema, its own login variables and its own Flight SQL, ODBC and DuckDB code; Sync keeps its own `ConnectionConfig`, sign-in modes,
  secret store and second login. On a Runner both get a login through an environment variable (`build-login`, `sync-secret`). CONNECTIONS-6 to
  CONNECTIONS-12 move both onto the shared system.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CONNECTIONS-1 | The console's connection form (`Shared/web/console/src/connectionForms.ts`) gains the fields of the kinds still to come: a Kerberos account where the kind signs in with one (the accounts `GET /api/v1/kerberos/accounts` of the Runner or the Gateway lists), and the `odbc_proxy` section of an `odbc` connection (the proxy's address, certificate pin and source; the loader already refuses the connection's own address, connection string and login beside it); the form of the other kinds, with Test, is built | none | S | vitest: the form of a kind that signs in with a Kerberos account offers the accounts the Runner or Gateway holds, and the form of an `odbc` connection offers the `odbc_proxy` fields and hides the address, connection string and login while it is set |
| CONNECTIONS-6 | **A Sync run on a Runner opens the database its binding names** (owner, 2026-12-22): today it takes the address and user from the connection file inside the package and only the password from the channel's binding (`RunLoginConnections`, `RunExecutor.OpenWithRunLoginAsync`), so a staging channel bound to a staging connection still reaches the host the package names, and `RunnerSlotResolver.RefuseProductionBindings` compares only names; the run takes host, port, database and user from the bound connection, and a package file whose address differs from the bound connection is refused naming both | none | S | `ConnectionSlotTests` and `DbDataSync.TaskRunner.Tests`: a staging binding opens the staging host, and a package whose address differs from its binding is refused naming both |
| CONNECTIONS-7 | **What the shared connection gains for Build and Sync** (owner, 2026-12-22): (1) a project's connection may be only a declaration (engine, dialect, access, `grants`, `extensions.<product>`) whose address and logins come from the bound connection; `ConnectionDeclaration` merges the two and refuses another engine or dialect or a wider access than declared; (2) the engine `fabric`, a variant of the SQL Server provider with its Entra sign-in; (3) `timeouts` take 0 (no limit) and values over a day, and Sync's own timeout keys go; (4) Sync's two logins are the shared `read_login` and `write_login` (Sync's run login is the write login, which also reads the source), and `extensions.sync.run_user` and `run_password_secret` go; (5) `ProviderRegistry.Register` lets a product add providers, so Sync's own drivers answer through the one registry, loaded only by Sync's host; (6) `ConnectionGrant.ToContext()`: a suite engine on a Runner asks for its bound connection and login (`ResolveAsync`) instead of reading variables; (7) `InMemorySecretProvider` moves to `DbDataKit.Secrets` and a DuckDB database fake to `DbDataKit.Jobs.Testing`; `connection/2` changes in place (it is open) and its `docs/formats.json` note says so | none | M | `DbDataKit.Connections.Tests` covers the merge and its refusals, `fabric`, the timeouts and the read and write logins; the Runner tests resolve a grant into a context and open DuckDB |
| CONNECTIONS-8 | **Build opens every connection through the shared providers** (owner, 2026-12-22): `LoginSettings` is made from a `ConnectionContext`; DuckDB, ODBC and Flight SQL open through the shared providers (Build's `FlightSqlLogin` goes, and `token_command` and `token_env` are refused as the Gateway refuses them); on a Runner Build asks for each slot's bound connection; on the command line it reads a local `connections/` folder whose logins are references (`env:`, `secret:`, `vault:`), as the Runner keeps them; the `DBDATAKIT_BUILD_<CONN>_READ` and `_WRITE` variables, the `build-login` slots of `ProjectPublish` and `OperationsPackage` and `DbDataBuild/schemas/connection.schema.json` go (the form comes from the shared schema and the `extensions.build` part); a variable still set fails naming it | CONNECTIONS-7 | L | `DbDataBuild.Tests.Unit` and the conformance suite pass; an old variable fails naming it; a Runner refresh bound to a connection of address and `password_secret` runs; a Build run reads a `vault:` login from OPENBAO-1's fake |
| CONNECTIONS-9 | **Sync reads the shared connection model** (owner, 2026-12-22): `SyncConnectionFile` takes `tls`, `read_login`, `write_login`, `access` and every reference scheme; built-in drivers open through the shared providers and `IDriver.CreateConnection` takes a `ConnectionContext`; TLS keys in `properties` and the old `run_*` keys are refused naming the file and line; Sync's `AuthMode`, the fields of `ConnectionConfig` the shared model has, the fixed `secret:dbdatakit:sync:connection:` prefix, `SecretStore` (the member's own resolver chain serves it) and the `sync-secret` slots go | CONNECTIONS-7 | L | the Sync unit and integration suites pass; an old-form file fails naming the key; a Sync run reads a `vault:` login from OPENBAO-1's fake |
| CONNECTIONS-10 | **The Runner hands engines connections, not variables** (owner, 2026-12-22): `SlotEnvironmentFormats` and the two branches of `RunnerSlotResolver.EnvironmentAsync` for `build-login` and `sync-secret` go, and the `package` format drops those values of `env` in place (it is open) | CONNECTIONS-8, CONNECTIONS-9 | S | `ConnectionSlotTests` has no injection form; a package naming one is refused naming the slot; `scripts/check_formats.py` passes |
| CONNECTIONS-11 | **Build origins and Sync sources read through the ODBC proxy** (owner, 2026-12-22): Build and Sync load an `odbc` connection with an `odbc_proxy` section and open it through the connector runtime ODBCPROXY-4 completes (Build an `IRowSource` over `IDatabaseConnection`, Sync a source reader over `database/1`); a Sync target naming one is refused, since the proxy only reads | CONNECTIONS-8, CONNECTIONS-9, ODBCPROXY-4 | M | a Build origin and a Sync source read a proxy source through a fake proxy, and a Sync target naming one is refused naming the file |
| CONNECTIONS-12 | **One connection form for every product** (owner, 2026-12-22): the console's connection form moves to `Shared/web` and the Workspace's Build and Sync connection screens (`BuildFilePanel.tsx`, `SyncSetPanel.tsx`, the Sync connection page) use it with their own extension fields; the `docs/ui-editors.md` rows for Build and Sync connections change in the same commit | CONNECTIONS-7 | M | vitest shows the console's, Build's and Sync's connection forms come from the shared component |

## Needs from other subjects

- SANDBOX: hosted connections and connectors as packages; this subject's kinds become connectors there.

## Shared areas touched

- `DbDataKit.Connections.*`, the console's connection screens (`Shared/web/console`), `DbDataKit.Delivery`, `docs/integrations.md`.

## Proposed decisions
