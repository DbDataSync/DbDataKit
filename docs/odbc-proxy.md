# The ODBC proxy

The ODBC proxy reads data sources through the ODBC drivers of a Windows machine for the suite's services. The services run in Linux containers, and
some drivers exist only for Windows or only as 32-bit libraries: a Microsoft Access file, an Excel workbook, an older DB2 or Informix driver. The
proxy runs on a Windows machine that has the driver, opens the source there and sends the rows back as Arrow record batches.

The proxy only reads. A caller sends one `SELECT` at a time, or asks for the catalog of a source or what its database is. No statement that changes data, and no upload,
reaches the source through it.

The library `DbDataKit.OdbcProxy` (`Shared/src/DbDataKit.OdbcProxy`) holds both ends of the protocol: the server's calls and the connection a caller
reads with.

## The protocol

The proxy is an Arrow Flight server over HTTP/2 and TLS. It listens on the machine's own addresses. A caller in a container reaches it at the
machine's address, the same way a caller on another machine does.

Every call carries:

- the header `x-odbc-proxy-version` with the protocol's version, `1`;
- the header `x-odbc-proxy-grant` with the caller's credential for the source it reads (see "The caller's credential" below);
- the caller's own certificate, presented in the TLS handshake.

The caller pins the proxy's certificate: it accepts the certificate whose SHA-256 fingerprint it was given, and no other, whatever authority signed it.

The calls are:

- **A query** is a `DoGet`. Its ticket is a JSON object that names the source, the statement, its parameters and the size of the batches:

  ```json
  {"source": "sales", "sql": "SELECT id, region FROM orders WHERE region = @region",
   "parameters": [{"name": "region", "type": "string", "value": "east"}], "batchRows": 8192, "timeoutSeconds": 60}
  ```

  A parameter has one of the types `null`, `int`, `long`, `decimal`, `double`, `boolean`, `string`, `date`, `datetime` and `bytes`, with its value
  written as text (a date as `2026-12-15`, a time as ISO 8601, bytes as base64). A batch holds at most 65,536 rows.
- **The catalog** is the action `catalog`, with `{"source": "sales", "schema": null, "table": "orders"}`. It answers one result per table or view:
  its name, its kind, its primary key and its columns as an Arrow schema, each column with the database's own type.
- **The server's facts** are the action `server-facts`, with `{"source": "sales"}`. It answers what the source's database says about itself: its
  product and version, and for an ODBC driver how it quotes identifiers and cases names. A caller builds the source's SQL dialect from them.

The rows are compressed with zstd. A caller can ask for `lz4`, `gzip` or `none` in the header `x-compression`.

A caller written in .NET reads a source with `OdbcProxyConnection`, which is a database connection of the database connection API. It needs the
proxy's address and certificate fingerprint, the group's certificate with its private key, and the credential:

```csharp
await using var sales = new OdbcProxyConnection(new OdbcProxyEndpoint(proxyAddress, proxyFingerprint), "sales", groupCertificate, grant);
await using var rows = await sales.QueryAsync(new DatabaseCommand("SELECT id, region FROM orders WHERE region = @region",
    new Dictionary<string, object?> { ["region"] = "east" }));
```

## The caller's credential

A caller holds one credential for each source it reads. The console signs it for the caller's group (a Runner group, a Gateway group) and for one
source of one proxy. The credential also names the fingerprint of the group's own certificate. The proxy accepts the credential only over a
connection on which the caller presented that certificate.

The console never holds the private key of the group's certificate. So the console cannot read a source with a credential it signed. The console's
own token, which it sends when it manages a server, is not a credential either: the proxy refuses it on every read.

A credential is a signed token in three parts, `header.claims.signature`, each part base64url:

- the header is `{"alg":"EdDSA","typ":"dbdata-odbc-proxy-grant","kid":<the console key's fingerprint>}`;
- the claims are `iss` (the console), `aud` (the proxy's instance id), `grp` (the group), `src` (the source), `cnf` (the fingerprint of the group's
  certificate), `jti` (the credential's id), `iat` and `exp` (seconds), and `v` (the protocol's version);
- the signature is Ed25519, made with the console's signing key.

The proxy checks the signature against the key of a console it is paired with. A credential lives at most 366 days. The proxy forgives 30 seconds of
clock difference between the console and itself.

Example: the console signs a credential for the Runner group `runner-group-1` to read `sales` on the proxy `winsrv01`. A Runner of that group reads
`sales` with its group's certificate and the credential. The same credential sent with another certificate is refused. A credential for `sales`
sent to read `hr` is refused too.

## What the proxy refuses

A refusal has a gRPC status, words a person can read and a rule in the trailer `x-odbc-proxy-rule`. `OdbcProxyConnection` turns it into a
`ConnectionApiException` whose code is the rule.

| Rule | When | Status |
| --- | --- | --- |
| `protocol-version` | The call names another version, or none. The words name both versions. | `FailedPrecondition` |
| `no-credential` | The call carries no credential. | `Unauthenticated` |
| `credential-refused` | The credential is not signed by a paired console, or is for another proxy, another source or another certificate, or has expired. The proxy's log says which. | `PermissionDenied` |
| `unknown-source` | The proxy serves no source of that name. | `NotFound` |
| `not-a-select` | The statement is not one `SELECT`. | `PermissionDenied` |
| `read-only` | The call would change data or send data, or the source is not configured read-only. | `PermissionDenied` |
| `bad-request` | The ticket or the action is not one the protocol describes. | `InvalidArgument` |

A caller that presents no certificate does not get past the TLS handshake.

The statement check runs before the source is opened. It reads the statement with the shared SQL lexer and the source's dialect, and accepts one
statement that starts with `SELECT` (or `WITH ... SELECT`) and holds none of the words that write, such as `INSERT`, `INTO`, `CALL` or `EXEC`.
So these are refused:

- `INSERT INTO orders VALUES (1, 'north')` and every other statement that writes;
- `{call refresh_orders}`, ODBC's escape for a procedure call;
- `SELECT * INTO orders_copy FROM orders`, which creates a table;
- `SELECT 1; DELETE FROM orders`, a batch of two statements.

A column named like one of those words is refused too, unless the statement quotes its name.

The check is a second line. The proxy also opens every source read-only, which sets ODBC's read-only access mode on the connection and adds the
driver's own read-only keyword where the driver is known. Some drivers ignore both. The login the source is configured with is what really limits
what a read can reach, so give the proxy's sources a login that may only read.

## When a source fails

When the source fails (a driver error, a wrong column name, a login the database refuses), the caller gets the failure's classified kind and code in
the trailers `x-failure-kind` and `x-failure-code`, and the words of that kind. The caller does not get the driver's message, because it can hold
values from the data. The proxy writes the whole exception to its log, where an administrator of the proxy reads it.

Example: a query names the column `regoin` on a SQL Server source. The caller gets `The request or statement was not accepted. [42S22/207]` (the SQLSTATE and SQL Server's error number), and the proxy's log holds the driver's message, `Invalid column name 'regoin'`.

## Planned

- **Planned.** The proxy as a Windows service, `dbdatakit-proxy-x64` and `dbdatakit-proxy-x32`, installed with Scoop and paired with a console on
  another machine.
- **Planned.** The proxy's sources published by the console from a screen, with their logins kept in the proxy's own secret store, and each read
  recorded in the proxy's audit with the calling service and the run or person.
- **Planned.** The Runner and the Gateway reading through the proxy with a connection kind that names the proxy and its source.
- **Planned.** SQL Server Analysis Services read through the proxy with ADOMD.NET.
