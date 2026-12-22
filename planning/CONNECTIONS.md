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

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CONNECTIONS-1 | The console's connection form (`Shared/web/console/src/connectionForms.ts`) gains the fields of the kinds still to come: a Kerberos account where the kind signs in with one (the accounts `GET /api/v1/kerberos/accounts` of the Runner or the Gateway lists), and the `odbc_proxy` section of an `odbc` connection (the proxy's address, certificate pin and source; the loader already refuses the connection's own address, connection string and login beside it); the form of the other kinds, with Test, is built | none | S | vitest: the form of a kind that signs in with a Kerberos account offers the accounts the Runner or Gateway holds, and the form of an `odbc` connection offers the `odbc_proxy` fields and hides the address, connection string and login while it is set |

## Needs from other subjects

- SANDBOX: hosted connections and connectors as packages; this subject's kinds become connectors there.

## Shared areas touched

- `DbDataKit.Connections.*`, the console's connection screens (`Shared/web/console`), `DbDataKit.Delivery`, `docs/integrations.md`.

## Proposed decisions
