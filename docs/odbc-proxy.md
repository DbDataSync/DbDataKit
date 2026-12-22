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
- the caller's own certificate, presented in the TLS handshake;
- optionally, the header `x-odbc-proxy-for` with the run or the person the caller reads for, such as `run:42` or `person:u-7`. It is printable
  ASCII of at most 200 characters. The proxy writes it into its audit beside the group the credential names. The proxy cannot check it, since only
  the group is vouched for.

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
await using var sales = new OdbcProxyConnection(new OdbcProxyEndpoint(proxyAddress, proxyFingerprint), "sales", groupCertificate, grant, onBehalfOf: "run:42");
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
| `read-only` | The call would change data or send data, the source is not configured read-only, or an Analysis Services source signs in with an account that may process or change the database. | `PermissionDenied` |
| `not-a-query` | The text sent to an Analysis Services source is not a DAX, MDX or DMV query. | `PermissionDenied` |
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

## Reading through the proxy

A database connection of engine `odbc` with an `odbc_proxy` section is read through a proxy, and not by an ODBC driver of the machine that runs the task. It
keeps its engine, so its dialect and its connection API are those of any ODBC database. The section names where the proxy listens, the SHA-256 of the
certificate the proxy presents, and the source on the proxy:

```yaml
schema: connection/2
name: sales-access
engine: odbc
access: readonly
odbc_proxy:
  address: https://winsrv01.example.com:7860
  certificate: sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef
  source: sales
```

- The connection is read-only: `access: readonly` is required, since the proxy never writes.
- The proxy holds the source's address and login, so the connection's own `address`, `connection_string`, `connection_string_secret`, `auth`,
  `read_login` and `write_login` are refused when `odbc_proxy` is set. The answer names the connection and the key:
  ``The connection 'sales-access' is reached through an ODBC proxy, which holds the source's address and login: `address` is not used with `odbc_proxy`.``
- The caller accepts the one certificate the pin names, whatever authority signed it.
- A Runner's task reads the connection as it reads any database (`IDatabaseConnection`), through its hosted connection. The Runner checks the proxy's
  address and port against its outbound list before anything connects, names the run to the proxy (`run:<id>`, which the proxy writes into its audit),
  and refuses a write before it leaves the Runner.
- Sync, Build, the Store and the Gateway's data sources do not read or write through a proxy. They refuse the connection when they load it:
  ``The connection 'sales-access' (file 'sales-access.yaml') is reached through an ODBC proxy (`odbc_proxy`), and this program accepts the database group only: it does not read from or write to a proxy source.``
  A Sync replication whose source or target is such a connection does not start for that reason.

The certificate and the credential a Runner presents to the proxy come from the host that starts the Runner's connector runtime. A Runner host that gives it
none refuses the connection with the code `odbc-proxy-no-credential`. Until the suite's policy decides who may read a source, a credential is made by
hand with the library (`OdbcProxyGrantIssuer`) for a lab check: the credential is a lab step until then.

## Analysis Services through the proxy

A Gateway runs on Linux, where ADOMD.NET does not run, so an Analysis Services (Tabular) database is read through a proxy on a Windows machine. The proxy
serves it as a source whose engine is `ssas`, in its `sources` folder beside the ODBC sources:

```yaml
schema: connection/2
name: budget
engine: ssas
access: readonly
connection_string: 'Data Source=ssas1.lab.test;Catalog=qis_budget'
```

The proxy signs in as the account it runs as (a domain account, with Kerberos), so give the proxy's service the account of a database role that reads. A source
file is written on the proxy's machine or kept in the console's configuration; the proxy's screen publishes ODBC sources only.

The proxy answers a query of the source: a DAX query (`EVALUATE` or `DEFINE`), an MDX query (`SELECT`, `WITH`, `DRILLTHROUGH`) or a DMV query
(`SELECT ... FROM $SYSTEM.<table>`). It refuses the rest, naming the rule:

| What the caller sends | The answer |
| --- | --- |
| An XMLA command (`<Batch>...`, which can process or change a model) | `not-a-query`: `The ODBC proxy runs a DAX, MDX or DMV query on an Analysis Services source, and this statement is not one: it is an XMLA command, which can process or change a model.` |
| A TMSL command (`{"refresh": ...}`) | `not-a-query`, naming a TMSL command |
| Any other statement (`CREATE MEMBER ...`, an empty text) | `not-a-query`, naming how it starts |
| A query, when the account of the source may process or change the database | `read-only`: `The source 'budget' signs in to Analysis Services with an account that may process or change the database, and the ODBC proxy serves only an account that can read: give the source a role that reads.` |
| A catalog or server facts of the source | `bad-request`: an Analysis Services source is read with queries only |

The proxy finds out what the account may do by asking the server to refresh a table that does not exist. An account that may not process is told the
database is not there (`database 'qis_budget' cannot be found`). An account that may (a role with the process permission, a database administrator, a server
administrator) is told the table is not there, and nothing is processed. The proxy asks again after a minute. An answer that is neither refuses the source, naming
the server's words.

A query returns Arrow batches: whole numbers as `Int64`, other numbers as `Double`, dates as timestamps in UTC, text as text, at most 1,000,000 rows.

A Gateway's model names the proxy in the connection of its Analysis Services source (`ssas:` of the model, or its secret reference) in place of an ADOMD.NET connection string:

```
proxy=https://winsrv01.example.com:7881;certificate=sha256:0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef;source=budget
```

The Gateway then sends the DAX the engine emits to the proxy (`ProxySsasExecutor`) and reads the rows as the executor on ADOMD.NET gives them. A Gateway whose
host gives no certificate and credential for the proxy cannot read the source: its query fails with `This host holds no certificate and credential for the ODBC
proxy winsrv01.example.com:7881`. The credential is a lab step until the suite's policy decides each read: it is made by hand with the library.

## When a source fails

When the source fails (a driver error, a wrong column name, a login the database refuses), the caller gets the failure's classified kind and code in
the trailers `x-failure-kind` and `x-failure-code`, and the words of that kind. The caller does not get the driver's message, because it can hold
values from the data. The proxy writes the whole exception to its log, where an administrator of the proxy reads it.

Example: a query names the column `regoin` on a SQL Server source. The caller gets `The request or statement was not accepted. [42S22/207]` (the SQLSTATE and SQL Server's error number), and the proxy's log holds the driver's message, `Invalid column name 'regoin'`.

## The proxy as a Windows service

The proxy is one program built twice. `dbdatakit-proxy-x64` reads through the machine's 64-bit ODBC drivers and `dbdatakit-proxy-x32` through its
32-bit drivers. A driver loads only into a process of its own bitness, so a machine with both kinds of driver runs both programs. Each program is a
Windows service of its own, with its own folder, ports and join with the console. Both are built from the same code; a program takes its name,
service and ports from the bitness of the process it runs in, so the 32-bit build is always `dbdatakit-proxy-x32`. Two services, not one service
with a 32-bit child process, keep each install, update and join the same as for any other service of the suite:

| Program | Service | Account | Data folder | Ports |
| --- | --- | --- | --- | --- |
| `dbdatakit-proxy-x64` | `DbDataOdbcProxy64` | `NT SERVICE\DbDataOdbcProxy64` | `%ProgramData%\DbDataKit\proxy-x64` | 7880 to 7884 |
| `dbdatakit-proxy-x32` | `DbDataOdbcProxy32` | `NT SERVICE\DbDataOdbcProxy32` | `%ProgramData%\DbDataKit\proxy-x32` | 7885 to 7889 |

Both builds carry their own .NET runtime, so the machine needs no .NET installed, 64-bit or 32-bit.

The service manager lists each service under its service name, with this description:

- `DbDataOdbcProxy64`: "DbDataKit ODBC proxy (64-bit): reads data sources through this machine's 64-bit ODBC drivers for the services of a paired console."
- `DbDataOdbcProxy32`: "DbDataKit ODBC proxy (32-bit): reads data sources through this machine's 32-bit ODBC drivers for the services of a paired console."

### Installing it

Scoop installs each program from the manifest its release publishes, from an elevated prompt:

```
scoop install -g https://github.com/DbDataSync/DbDataKit/releases/download/dbdatakit-proxy-x64/dist/dbdatakit-proxy-x64.json
scoop install -g https://github.com/DbDataSync/DbDataKit/releases/download/dbdatakit-proxy-x32/dist/dbdatakit-proxy-x32.json
```

The 32-bit program's manifest installs its 32-bit zip on 64-bit and on 32-bit Windows alike.

The install does the following for each program:

- It refuses a per-user install (`scoop install` without `-g`) and an install from a prompt that is not elevated, because a service belongs to the
  machine.
- It copies the program to `%ProgramData%\DbDataKit\programs\<program>\<version>` and registers the service from that copy with the program's
  own `service install`, so Scoop can replace its own folder on an update while the service runs.
- `service install` gives the install folder to Administrators and SYSTEM, with read and run for the service's account. It gives the data folder
  to Administrators, with change rights for the service's account; Users have no access to it. It registers the program's name as a source of the
  Application event log, where the service writes its warnings and errors.
- It adds an inbound Windows Firewall rule named after the service (`DbDataOdbcProxy64`) for the program, on the domain and private networks.
  The console and the services that read through the proxy are on other machines; a public network, such as a café's Wi-Fi, stays closed.
- It starts the service and waits for its health check: `dbdatakit-proxy-x64 health check`.

`scoop update -g dbdatakit-proxy-x64` stops the service, registers it from the new version's copy and starts it again. The data folder and the
join with the console stay. `scoop uninstall -g dbdatakit-proxy-x64` removes the service, its firewall rule and the copies of the program. The data
folder stays, with the settings, the certificate and the paired consoles.

Scoop is the one way to install the proxy: a release has no `install.ps1` for it, since that script registers no service.

The service runs `dbdatakit-proxy-x64 server run --repo %ProgramData%\DbDataKit\proxy-x64`. Run by hand, the same command serves from a folder
of your choice, which is how the tests run it.

### Joining it to a console

The proxy is managed by a console on another machine. A person who administers the console joins the proxy to it:

1. In the console, open the Add server page and choose **ODBC proxy (64-bit)**, or run `dbdatakit-console setup invite proxy-x64` on the console's
   machine. The console prints a command that works once.
2. Run that command on the proxy's machine, in an elevated prompt:

   ```
   dbdatakit-proxy-x64 pair --host https://console.example.com:7800 --token k7d2mq4x5vbn6r3ta2wq4zj7pa --console-thumbprint sha256:3f0c...
   ```

   It writes the join request into the proxy's data folder and restarts the service. At its start the service calls the console, the console calls
   it back at its address, and each keeps the other's certificate.
3. The console lists the proxy with `dbdatakit-console instance list`, as `dbdatakit-proxy-x64 ... ready`.

The console that joined the proxy is its paired client. Its key signs the credentials the proxy accepts on its Flight listener: a credential signed
by any other console is refused.

### Its two listeners

The proxy listens on two ports of its program's block, on every address of the machine, with one self-signed certificate:

- The management API, which only the console calls: the health check, the join's callback, key rotation, the proxy's status, its sources and its
  audit. At the first start it
  takes the block's first free port and writes it to `server.yaml` as `listen: https://0.0.0.0:7880`.
- The Flight listener, which the services read through. It requires the caller's own certificate and a credential the console signed. At the first
  start it takes the next free port and writes it as `flight_listen: https://0.0.0.0:7881`.

To move a listener, change its line in `server.yaml` and restart the service; `--listen` and `--flight-listen` on `server run` override the lines.

### Its folder

The proxy keeps no database. Its data folder holds:

- `server.yaml`: the instance id, the two addresses and the paired consoles.
- `server-settings.json`: the consoles it joined, with their addresses and certificates.
- `sources\`: one file for each source the console published (see "Its sources").
- `.config-copy.json`: the console's commit the sources are, and the changes made on the proxy that the console has not taken yet.
- `audit.log`: each change to the sources and each read (see "Its audit").
- `tls.pfx` and `tls.cer`: the certificate both listeners present. Only the service's account, SYSTEM and Administrators can read the PFX.
- `secrets\`: the proxy's own encrypted secret store. It holds the certificate's password as `dbdatakit:server:tls:pfx-password`, and its key is
  protected with Windows DPAPI for the machine, so a copy of the folder on another machine cannot open the certificate. The password belongs to the
  proxy: nothing lists or changes it ([install.md](install.md#the-servers-own-certificate)). The store also holds the logins of the sources.

A start that fails writes `startup-failure-dbdatakit-proxy-x64.txt` to `%ProgramData%\DbDataKit\logs`, the folder every service of the suite
writes its logs to. The file names the step that failed and why.

## Its sources

A source is a data source the proxy reads for the suite, such as an Access file or a database behind a 32-bit driver. An administrator of the
console publishes the proxy's sources from the console. The console keeps each source's file, without its login, in its configuration repository
with its history; the logins stay only in the proxy's own store.

To publish a source:

1. In the console, open **Servers** and choose the proxy. Its screen lists the sources it serves, each with its connection string and its logins.
2. Choose **New source**, name it and write its ODBC connection string. Write each credential as a reference into the proxy's store under the
   source's name. **Add a password** writes the password key for you.
3. Type the password in the field the screen shows for that reference, and choose **Publish to the proxy**.

Example, a source `sales` on `dbdatakit-proxy-x32`:

```
Driver={Microsoft Access Driver (*.mdb, *.accdb)};Dbq=C:\data\sales.accdb;Uid=reader;Pwd=secret:dbdatakit:proxy:source:sales
```

The console sends the connection string and the password to the proxy, as the signed-in administrator, through its relay. The proxy keeps the
password in its own secret store as `dbdatakit:proxy:source:sales`, and writes the source to `sources\sales.yaml`:

```yaml
# A source of the ODBC proxy, published by its console. Its logins are in the proxy's secret store.
schema: connection/2
name: sales
engine: odbc
access: readonly
connection_string: 'Driver={Microsoft Access Driver (*.mdb, *.accdb)};Dbq=C:\data\sales.accdb;Uid=reader;Pwd=secret:dbdatakit:proxy:source:sales'
```

What the proxy accepts in a connection string:

- A credential key (`Pwd`, `Password`, `AccountKey` and the like) holds a reference to the source's own login, `secret:dbdatakit:proxy:source:<source>`,
  or to a part of it, such as `secret:dbdatakit:proxy:source:sales:key`.
- A password written out in the string is refused, and so is a reference to another source's login or to anything outside the proxy's store. The
  answer names the key.
- A reference for the whole connection string is refused: write the string out, with references in its credential keys.

A source is read with the drivers of its program's bitness. A source on `dbdatakit-proxy-x32` is read with the machine's 32-bit drivers, and one on
`dbdatakit-proxy-x64` with its 64-bit drivers. A machine that has both kinds of driver runs both programs, and each has its own sources.

To change a source, choose **Edit** on its row. Leave a password field empty to keep the password the proxy holds. A change is made over the version
the screen read; when someone changed the source since, the proxy refuses the change and the screen asks you to read it again. **Remove** deletes
the source's file and its logins from the store. **Test** signs in with the source's login and shows the database's product and version, or the
classified failure in words. The driver's own message stays in the proxy's log, because it can hold values from the data.

The proxy reads a source's file on each call. A change applies to the next read without a restart. The proxy serves its sources after a restart
from its folder, also while the console is stopped.

### Its sources in the console's configuration

The proxy's `sources\` folder is its part of the console's configuration ([The servers' configuration](../DbDataKit/README.md#the-servers-configuration)).
The console's repository keeps it in `servers/<instance id>/sources/`, and the proxy keeps a local copy, recorded in `.config-copy.json` of its data folder.

- A source published, changed or removed on the proxy's screen is recorded with the person who did it. At its next pass the console commits it in
  that person's name: `Access proxy: Publish the source 'sales'` by Ada. The history of one source is **History** narrowed to its file.
- A source changed in the console's repository is sent to the proxy, which checks it the way it checks a published source and puts it in place.
  A file that is not a read-only `odbc` source named for its file, or that holds a password, is refused with the file and the reason, and the
  proxy keeps the files it had.
- The proxy serves from its copy while the console is down, also after a restart.
- The Servers card on **History** shows the commit the proxy holds and whether it is behind. A source changed by hand on the proxy's machine is
  taken in the proxy's name. A password typed into a source's file there holds the proxy back: the card names the file, the line and the key, and
  nothing is taken from the proxy or sent to it until the value is a reference into the store or an administrator keeps the console's version.

When the proxy's machine is lost, its sources come back from the console; only the logins are typed again:

1. Install a new proxy and join it to the console, as above. It gets a new instance id.
2. Forget the lost proxy on the Servers page.
3. On **History**, in the new proxy's row of the Servers card, type the lost proxy's instance id and choose **Take its part**
   (`POST /api/config/servers/<new id>/replace?from=<lost id>`). The console commits the lost proxy's sources into the new proxy's folder in your name
   and sends them. It refuses while the lost proxy is still registered, and when the new proxy has sources of its own.
4. Each source is listed with its login missing, and a read of it is refused with `The proxy holds no login ...`. Choose **Edit** on each, type
   its password and save.

Who may do what:

- A person who holds the viewer role on the proxy reads its sources.
- A person who holds the admin role publishes, changes, removes and tests a source, and reads the audit.

The console passes the proxy only these calls and its status. Every other call of the proxy's management API is refused at the console, whoever
signed in.

## Its audit

The proxy writes its audit to `audit.log` in its data folder, one JSON line per entry. An administrator reads it on the proxy's screen in the
console. It holds:

- each change to a source, and each refusal of one: the console, the person it named, what was done to which source and how it ended;
- each call a caller makes with a good credential for a source: the console that signed the credential, the group it names (the service that reads),
  the credential's id, the source, the call (`source.query`, `source.catalog` or `source.server-facts`), the run or person from `x-odbc-proxy-for`,
  and how it ended (`ok`, `refused: <rule>` or `failed: <kind>`).

The credential proves the group: the proxy checks the console's signature on it. The run or person is the caller's own statement in
`x-odbc-proxy-for`, recorded as the caller sent it, and a call without the header is recorded without one. To know which run read a source, match
the entry with the Runner's record of its runs by the time and the credential's id. A credential lives long and is not issued per run, so a run
starts while the console is down.

A statement, a parameter, a row and a login are never written to the audit. A call refused for its credential is written to the proxy's log only,
since the proxy does not know who made it.

Example, a Runner of the group `runner-group-1` reads `sales` for run 42:

```json
{"at":"2026-12-16T10:00:00+00:00","consoleId":"console-a","consoleName":"console-a","userId":"runner-group-1","userName":null,"byConsole":false,"command":"source.query","target":"sales","outcome":"ok","tokenId":"3f1c...","detail":"for run:42"}
```

## Planned

- **Planned.** The Runner presenting its suite certificate to the proxy, and the proxy deciding each read by the suite's policy, in place of the signed credential. The Gateway reading a proxy source.
