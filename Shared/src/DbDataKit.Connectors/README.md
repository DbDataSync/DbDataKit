# DbDataKit.Connectors

The connectors that come with the suite. Each implements a connection API (`DbDataKit.Connections.Api.*`) over the suite's own clients, so code
written against the API reaches a system without knowing its client. `ShippedConnectors.All` lists each connector and the API versions it
implements.

| Connector | Connection API | Built on |
| --- | --- | --- |
| `sftp`, `scp`, `ftps`, `smb`, `s3`, `azure-blob` | `files/1` | the file stores of `DbDataKit.Connections.Files` |
| `sqlserver`, `postgres`, `mysql`, `mariadb`, `oracle`, `duckdb` | `database/1` | the providers of `DbDataKit.Connections.*`, the catalog readers of `DbDataKit.Metadata`, the write gate and bulk writers of `DbDataKit.Transfer` |
| `http` | `http/1` | the sign-in of `DbDataKit.Connections.Http` and the HTTP client of `DbDataKit.Jobs.Http` |

## Files

`FileConnector.OpenAsync(definition, secrets)` opens a connection of a file kind, connects and signs in as the connection file says. The host key
or certificate is checked against the pins first, as `DbDataKit.Connections.Files` describes. `FileConnector.Over(store)` wraps a store that is
already open, such as a `PathFileStore` over a folder.

- A failure to connect is a `ConnectionApiException`. A host key or certificate that is not pinned is `Tls` with the code `host-key-refused` or
  `certificate-refused`. A secret that is not set is `Login`. An `smb` connection on a host that is not Windows is `Unsupported` with the code
  `smb-needs-windows`.
- A move is a rename on a store whose protocol has one (SFTP, SCP, FTPS, SMB, a folder). On S3 and Azure Blob it is a copy to the new path followed
  by a delete of the old one. The copy is a write, so the file appears under its new name only when it is whole. The caller's `FileMoveOptions`
  can allow only a rename, or ask for a copy and a delete (`DbDataKit.Connections.Api.Files`).
- `FileConnectorOptions.Log` is the log a move writes a warning to when it had to copy because the store has no rename. With none, nothing is
  logged.
- A read that fails part way through a file is classified like any other call, so a dropped connection is a temporary failure.

## Databases

`DatabaseConnector.OpenAsync(context)` opens the connection a `ConnectionContext` describes (the definition, the resolved login and the role)
with the provider of its engine from `ShippedConnectors.Databases`. A caller with a provider of its own passes it as the second argument.

- The provider opens the connection and applies its read-only recipe when the connection or the login role is read-only.
- A query's rows are converted to Arrow with the suite's canonical type table (`DbDataKit.Dialect.Arrow`). A type with no Arrow form travels as
  text, and a decimal wider than 38 digits too.
- Every statement and every write goes through the write gate of `DbDataKit.Transfer`. On a read-only connection the gate refuses both, with
  `Permission` and the code `gate-readonly`, before anything reaches the database. `DatabaseConnectorOptions.Log` is the statement log the gate
  writes before each one runs (hashes and parameter types, no values). With none, nothing is logged.
- A write uses the engine's bulk route: SQL Server's bulk copy, PostgreSQL's binary `COPY`, and batched `INSERT` statements on the other engines.
- The catalog is read with the engine's own catalog reader. An engine without one is read through `INFORMATION_SCHEMA`.
- A failure is classified with the provider's own failure mapper, then by SQLSTATE: a rejected login is `Login`, a refused statement `Syntax` or
  `Permission` where the engine reports it, a server that does not answer `Network`.
- A Flight SQL server and a database reached only through ODBC each have a provider (`DbDataKit.Connections.FlightSql`,
  `DbDataKit.Connections.Odbc`), but `DatabaseConnector` does not open them yet. `OpenAsync` refuses such a connection with `Unsupported` and the
  code `engine-not-shipped`.

## HTTP

`HttpConnector.Open(definition, secrets, options)` opens a connection of kind `http`. `OutsideHttpOptions` sets its rate limit, its retries and a
dry run, as `DbDataKit.Jobs.Http` describes. A request for a full address, a scheme-relative address or a path with `..` is refused with
`Permission` before anything is sent, so the connection's sign-in goes only to its own address. A request's answer comes back whatever its
status once the `DbDataKit.Jobs` library's retries are over (`OutsideHttp.SendForAnyStatusAsync`), and the job calls `EnsureSuccess()` to fail on one that is not a
success.

## On the Runner

The Runner's connector runtime (`DbDataKit.Runner.Connectors`) opens these connectors for a job whose slot is typed as a connection API, and the
job holds a handle (`docs/integrations.md`, "Hosted connections").

## Planned changes

- **Planned:** the Runner will run such a job in a process sandbox with no network, so its hosted connections are the only way it reaches a
  system (`planning/SANDBOX.md`).

## Tests

`DbDataKit.Connectors.Tests` calls each connector through its API. The folder store, DuckDB and HTTP (over a scripted API in memory) run
everywhere. The others need the test servers and engines of `testenv`, and are skipped, naming what to start, without them:

```
testenv/testenv.sh up mssql postgres mysql oracle sftp ssh ftps s3 azurite
eval "$(testenv/testenv.sh env dbdatakit)"
dotnet test --project tests/DbDataKit.Connectors.Tests
```

An SMB share is tested only on a Windows host in a domain. On other hosts the test checks that opening one says it needs Windows.
