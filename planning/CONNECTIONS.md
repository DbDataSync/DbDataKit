# CONNECTIONS: connection kinds, their forms and their tests

## Goal

Every kind of connection the suite can use (databases, files, HTTP, and the kinds that come later) has a form in the console to make and edit it, a
**Test** that signs in and tries what the binding allows, and a channel rule that never lets a non-production channel reach production's connection.
Each kind is proven against a real system before it is called supported.

## What exists today

- Connection kinds in `connection/2` (`DbDataKit.Connections.*`): the databases, `http`, `model-provider`, SFTP, FTPS, SCP, SMB, S3 and Azure Blob
- The `smb` kind reaches a share by its UNC path as the Windows account a service runs as, so it works only on Windows. From the Linux containers it waits for the open design "SMB from the containers" in KERBEROS (the owner accepts less SMB support while the containers land, 2026-12-06).
  (`docs/integrations.md`).
- A binding names the connection a slot uses in a channel; a Runner task in a non-production channel uses that channel's connection or is refused
  (`docs/integrations.md`, section 8).
- SANDBOX holds the designs for hosted connections, connectors as packages and their connection conformance suites.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CONNECTIONS-1 | The console's connection form per kind, with **Test**: the fields of the kind (an SFTP connection's host, user, key and host-key pin; a Kerberos account where the kind signs in with one, KERBEROS-2; the ODBC proxy's source, ODBCPROXY-4), and a Test that signs in and lists, reads or queries what the binding allows | none | M | Playwright: the SFTP form's Test signs in and lists a folder; a wrong key shows the classified failure |
| CONNECTIONS-2 | A delivery channel of the console (a webhook, an email) in a non-production channel uses that channel's connection or is refused, also when its file is edited by hand, as Runner tasks already are | none | S | a delivery in `test` with no binding for `test` is refused naming the slot; it never uses `prod`'s connection |
| CONNECTIONS-4 | The secrets overview of a Workspace project's connections (decided 2026-11-12, not built): every secret reference of the project, where it is bound, whether the target holds it (read by the control service from the Runner, never by the Workspace service); the Sync parameter form picks a `Secret` parameter's reference from it (today the person types `secret:<name>`) | none | S | vitest and a Playwright story: a project with three references shows each with its binding and state |
| CONNECTIONS-5 | One set of engine names: the names of the database engines (`sqlserver`, `postgres`, `duckdb`, `odbc`, `flightsql` and the others) and their aliases (`mssql` and `sql-server` for `sqlserver`; `postgresql`, `pgsql` and `pg` for `postgres`) are constants in one shared library, used by connection providers (`ProviderRegistry`), SQL dialects (`DialectCatalog`), Build targets (`ModelDefinition`), the state library (`StateEngineIds`, whose SQL Server name `mssql` becomes `sqlserver`; a settings file or `host.yaml` that still says `mssql` fails with a message naming the file and the name to write) and the Gateway (its own lists and switches in `GatewayConfigValidator`, `GatewayConnectionFile`, `SqlDialects`, `CatalogAccess`, `ConnectionStartupChecks`, `GatewayAccessInspector`); the test suites' own engine constants (Schema, SampleData, Quality, Semantic, Build's conformance tests) use them too; a repository check refuses a new bare engine-name string in product code outside that library; the state docs, `docs/formats.json` and the release notes say so | none | M | the check passes with no exception list for product code; `git grep -w '"mssql"'` finds it only in the alias table and the refusal's test; the state suites pass on SQL Server with `engine: sqlserver`, and a test reads a settings file with `engine: mssql` and gets the message |

## Needs from other subjects

- SANDBOX: hosted connections and connectors as packages; this subject's kinds become connectors there.

## Shared areas touched

- `DbDataKit.Connections.*`, the console's connection screens (`Shared/web/console`), `DbDataKit.Delivery`, `docs/integrations.md`.
