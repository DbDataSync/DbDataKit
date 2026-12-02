# DbDataKit.Runner.Connectors

The connector runtime of the Runner. A task whose slot is typed as a connection API (`IFilesConnection`, `IDatabaseConnection`,
`IHttpConnection`) asks the runner to open it over the runner protocol (`OpenConnection`). `RunnerConnectorRuntime` opens the connection the
channel binds the slot to, with the login the runner holds, and the task gets a handle. Every call on the handle is carried out here.

What happens on each call:

- **The binding.** The slot's connection must be of a kind that serves the API asked for (`api-mismatch` otherwise). A binding is read-only when
  the connection says `access: readonly` or the task asked for the `read` login. On a read-only binding, a database query must be one `SELECT`
  (checked by statement kind with `DbDataKit.Dialect`'s classifier, then by the parser given as `ConnectorRuntimeOptions.SqlParser`; the Runner gives `PolyglotStatementParser` of `DbDataKit.Sql.Polyglot`),
  and a statement, a write, a file write, move or delete, and an HTTP request other than `GET`, `HEAD` or `OPTIONS` are refused with
  `Permission` and the code `binding-read-only`, before anything reaches the system.
- **The outbound list.** Before a database connection opens, the host and port in its secret connection string are compared with the address
  stored with it: a mismatch is refused naming both (`outbound-mismatch`), and the address is checked against the service's outbound list
  (`outbound-refused`). Each engine's composer reads the address from its own kind of connection string
  (`IConnectionStringComposer.ReadEndpoint`): `Server=tcp:db.example,1433` in an ODBC string for SQL Server, `grpc+tls://lake.example:31337` in a
  Flight SQL login. While the list limits the runner, a connection string with no address the
  runner can read is refused (`outbound-unknown`). An ODBC string that names a DSN is one: its server is in the driver manager's settings. A file
  store's server is checked the same way as a database. An HTTP connection's address is checked when it opens, and every
  connection its client opens goes through the gate's handler, so a redirect or a paging link to a host that is not listed is refused too.
- **The trace and the audit.** Each call is a span of the source `DbDataKit.Connectors`, a log line, and a `HostedCall` written to the
  `IHostedCallAudit` the host gives: the run, the slot, the connection, the operation, a path, table or method and path (never a query string, a
  statement's text, a value or a login), the outcome and its code, the HTTP status, bytes, rows and the time taken.

`StateHostedCallAudit` writes the calls to a service's audit log. At `HostedAuditLevel.All` it keeps every call; at
`HostedAuditLevel.OpensAndRefusals` it keeps the opening of each connection, every refusal and every failure. `HostedConnectionSettings` reads
the level and the handle limits (`HostedHandleLimits`: 16 connections and 64 files or query results per run) from the `connections:` section
of a `server.yaml`, strictly: a value it does not take throws `HostedConnectionSettingsException`, naming the file, the key and the line.

```csharp
var hosted = HostedConnectionSettings.Load(Path.Combine(directory, "server.yaml"));
var runtime = new RunnerConnectorRuntime(catalog, secrets, slotResolver, new ConnectorRuntimeOptions
{
    Outbound = gate, Audit = new StateHostedCallAudit(auditLog, hosted.Audit), Limits = hosted.Limits, Log = log,
});
var executor = new TaskExecutor(state, protocolHost, new TaskExecutorOptions { Slots = slotResolver, Connectors = runtime, ... });
```
