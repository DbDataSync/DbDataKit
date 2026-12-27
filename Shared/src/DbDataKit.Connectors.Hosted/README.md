# DbDataKit.Connectors.Hosted

The checks every call on a hosted connection passes, and the test connector runtime that puts connection fakes behind the same checks.

The Runner's connector runtime (`DbDataKit.Runner.Connectors`) opens a slot's connection with the shipped connectors, then wraps it here.
Every call on the wrapped connection goes through these checks:

- **A read-only binding or a dry run.** A database query must be one `SELECT` (checked by statement kind with `DbDataKit.Dialect`'s classifier,
  then by the parser the caller gives). A statement, a write, a file write, move or delete, and an HTTP request other than `GET`, `HEAD` or
  `OPTIONS` are refused before anything reaches the system: `Permission` with the code `binding-read-only` (or `dry-run`).
- **The trace and the audit.** Each call is a span of the source `DbDataKit.Connectors`, a log line, and a `HostedCall` written to the
  `IHostedCallAudit` the caller gives. The record has the run, the slot, the connection, the operation, and a path, a table, or a method and
  path. It never holds a query string, a statement's text, a value or a login. It also has the outcome and its code, the HTTP status, the bytes
  and rows moved, and the time taken.

## Testing with connection fakes

`TestConnections` binds each slot of a job's test to a fake:

| Slot type | Fake |
| --- | --- |
| `IFilesConnection` | a folder (`Files(slot, folder)`) or a `FakeFileShare` (`Files(slot, share)`) |
| `IDatabaseConnection` | a DuckDB database (`Database(slot)`, or `Database(slot, file)`), filled with `ExecuteAsync` or `DatabaseAsync` |
| `IHttpConnection` | recorded responses (`Http(slot, recording)`, under the recording's `endpoint` when a Runner recorded it, else `https://api.test/`), or any handler that answers in memory |

A slot opens through the same connectors and checks as on a Runner, so the job's code does not change. A `readOnly: true` binding refuses a write
as a read-only binding on a Runner does. `Calls` lists every call the job made, so a test can check which files it wrote or which requests it
sent. Nothing reaches the network, and no fake holds a secret.

```csharp
await using var connections = new TestConnections()
    .Files("inbox", new FakeFileShare().Put("orders.csv", "a\nb\n"))
    .Database("warehouse")
    .Http("supplier", HttpRecording.Load("tests/recordings/supplier.json"));
await connections.ExecuteAsync("warehouse", "create table counts (n integer, status varchar)");
using var sim = new RunSimulator<Copy>(slots: connections.Opener);
await sim.RunAsync();
```

## Tests

`DbDataKit.Connectors.Hosted.Tests` runs a job written for hosted connections against the three fakes, with no network and no engine.
