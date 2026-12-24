# Error handling
<!-- reviewed: 2026-11-26 -->

An error is investigated once. Whoever reads it, an administrator, a developer or a CI log, gets the original exception with everything it carried,
so the cause is understood and fixed in one pass.

**Replacing an error keeps the original.** A `catch` that throws a clearer error passes the caught exception as the inner exception:

```csharp
catch (SqlException ex)
{
    throw new StateMigrationException($"Migration {version} of '{module}' failed.", ex);
}
```

Throwing `new StateMigrationException("Migration failed.")` without `ex` loses the engine's message, its code and the stack.

Repository checks run `scripts/check_caught_exceptions.py` on every pull request. It fails on a `throw new` inside a `catch` that does not pass the
caught exception, and names the file and the line. Passing only `ex.Message` does not count, and neither does passing the exception only to a method:
`new ConnectionFailureException(Classify(ex))` reads the exception and keeps none of it. Pass it as well:
`new ConnectionFailureException(Classify(ex), ex)`. A `catch` with no variable (`catch (IOException)`) that throws a new exception fails too: name
the exception and pass it. A bare `throw;` rethrows the original and passes.

The check is a Python script that reads the C# text, skipping strings and comments. It needs no build and reads the whole repository in a few
seconds.

A cancellation or a deadline passes the original like any other error. The new exception still reads as a cancellation, and the original's stack
shows where the wait was:

```csharp
catch (OdbcException ex) when (cancellationToken.IsCancellationRequested)
{
    throw new OperationCanceledException("The catalog read was cancelled.", ex, cancellationToken);
}
```

A gRPC answer passes the original as the status's debug exception. The client gets the status code and the detail text; the debug exception stays
in the server's process, where its log and the failure's stored detail can read it:

```csharp
catch (OperationCanceledException ex) when (handle.Token.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
{
    throw new RpcException(new Status(StatusCode.Cancelled, "The query was cancelled by an administrator.", ex));
}
```

**A message that can hold a secret still keeps the original.** The new exception's message is the one people see, so it uses the classified words
or the redacted text. The original goes in as the inner exception unchanged, even when its message quotes a password, a key or a connection
string:

```csharp
catch (Exception e) when (e is SshException or FormatException)
{
    // SSH.NET's message can hold part of the private key
    throw new ConnectionFailureException(new ConnectionFailure(ConnectionFailureKind.Login, "ssh-private-key", FileFailures.Engine), e);
}
```

Secrets are taken out where a failure's detail is written: a log line, the stored detail of a failure, an answer. The code that writes it passes
the whole text, inner exceptions included, through a redactor.

Example: a state move to PostgreSQL with `Password=secret:state-db` fails, and the driver's message quotes the resolved connection string. The
person running the move sees the message after the redactor has replaced the password with `***`. The inner exception keeps the driver's
message as the driver wrote it.

Each process has one redactor, `Redactor.Process` (`DbDataKit.Secrets`). Every secret value the process resolves is registered with it: the
secret resolvers register what they return, and code that resolves a credential another way (a connection's composed webhook address, a state
connection's password, a git token, a model provider's key) registers it before it shows a message. The hosting library passes every log line of a
service through it: the message, and the exception's whole text (`ex.ToString()`, inner exceptions and stacks included). A log line whose exception
held a secret carries a stand-in exception with the same text, the secret replaced by `***`; the exception itself goes on unchanged.

Example: the Gateway resolves `secret:dbdatakit:server:datasource:crm` for a data source, a query fails, and the driver's message quotes the
password. The Gateway logs the failure: its log line shows `***` where the password was, in the message and in the inner exception's text.

The redactor also hides every `Password=...` style fragment of a connection string and the password of an address (`scheme://user:password@host`),
whether or not the value was registered. A secret reference in its place (`Password=secret:state-db`) stays: it names the secret, not its value.

A value shorter than three characters is not registered: it would blank ordinary words. A registered value is hidden in every text of the process
from then on, so a secret that is also an ordinary phrase (`the password`) blanks that phrase in every later message too; a test gives each secret
a value no message holds.

The files that held such catches when the check was added are listed in `scripts/caught_exceptions_baseline.txt`, each with its count, for example
`Shared/src/DbDataKit.State/UserStore.cs: 3`. A listed file may hold up to that many. The list only shrinks:

- A new case in a file that is not listed, or one more than a file's count, fails the check.
- Fixing a listed case fails the check until the count in the list is lowered, or the line is deleted when the file has none left.

The files still listed hold code that is being removed (a command line's verbs, a worker process); a line leaves the list with its file.

**Cleanup never hides the first error.** A `Dispose`, `finally` or test cleanup that runs while an exception is already on its way out must not throw
in its place. It checks whether it has anything to do (a lock on a connection that is closed already ended with the session). When its own step fails,
it logs that failure and lets the first exception through.

Example: a migration fails on SQL Server and the server ends the session. Releasing the migration lock finds the connection closed and does nothing,
and the test reports the migration's error.

**Catching without rethrowing logs the exception**, the whole exception, not only its message, unless the case is expected and named in a comment
beside the `catch` (a file that may not exist, a retry that is about to happen).

**What a person is shown** is a separate rule: a user of a front end gets the failure's words and an id; an administrator of the service gets the
full detail (["Who reads a failure's detail"](#who-reads-a-failures-detail)). Both come from the same kept exception, so nothing here depends on who reads it.

**A request that ends in an exception has an id.** The hosting library catches it (`FailureDetailMiddleware`, the first step of every
service's pipeline), makes its detail with `DbDataKit.Failures` and keeps it in the process's store, `IFailureDetails`, which holds the newest
1,000 in memory. It writes a log line with the same id, so the detail outlives a restart in the log. The caller gets a 500 with the words and
the id:

```json
{"error": "The statement was not accepted by the server. [db 42703] (failure 7f3a2c...)", "failure": "7f3a2c..."}
```

The detail holds the type, message and stack of the exception and of each inner exception (the first 20), the engine's own message and code
when a database failed, and what failed (the request's method and path), every text passed through the process's redactor. A driver's
failure gets the classified words of `DbDataKit.Connections`; any other failure gets "The service could not complete the request.". A request
the caller abandoned and one the server could not read (`BadHttpRequestException`) are not failures. When the answer had started before the
exception, the detail is still kept and logged, and the caller sees a broken answer.


## Who reads a failure's detail

Every service keeps the detail of its own failures and names each one by an id. Everyone who sees a failure sees its words and the id. Only an
administrator of the service that failed reads the detail behind the id: the exception chain with its stacks, the engine's own message and code,
and what failed, every text redacted.

Example: a Runner task reads `SELECT regoin FROM orders` from PostgreSQL. The column is misspelled.

- A viewer or an operator of the Runner opens the run on the Runs page and reads `The statement was not accepted by the server. [db 42703]
  (failure 7f3a2c...)`, then "An administrator of this service reads the detail of failure 7f3a2c...".
- An administrator of the Runner reads the same words and clicks **Show the detail**. The detail says `column "regoin" does not exist`, the
  engine code `42703`, and the stack down to the task's code.

Where each service keeps the detail:

- The Runner keeps the detail of a failed run, a failed step and a task host that could not start or crashed in its state database, with the run.
  It keeps up to 50 for each run and deletes them when the run's record is deleted. The run's failure and each step's log line name the id.
- A Sync set's preflight and a Build project's preflight run as Runner tasks. A finding made from a caught exception (a table that cannot be read,
  a statement the database refused) names the id of the detail the run kept.
- The Gateway keeps the detail of each failed request, model refresh and Flight SQL query in memory, the newest 1,000. A Flight SQL client gets
  the words and the id in the status detail. The Gateway's log line names the kind, the code and the id, and never the driver's text.
- The ODBC proxy keeps the detail of each failure of a source it reads for a caller in memory, the newest 1,000. The caller is told the id and the
  proxy, as `(failure 7f3a2c... of the ODBC proxy 'winsrv01')`, and the detail the Runner or the Gateway keeps of the same failure names it too, so
  an administrator of the proxy reads the driver's text there ([odbc-proxy.md](odbc-proxy.md#when-a-source-fails)).
- The console and the Workspace service keep the detail of each failed request in memory, the newest 1,000. A Workspace build that could not run
  keeps its detail there too, and the build's error names the id.

A detail kept in memory is gone after a restart; the log line with the same id stays. The Runner's detail outlives a restart.

How an administrator reads a detail:

- On the console: every screen that shows an error with a failure id shows **Show the detail** to an administrator of that service. The Runs page
  of a Runner does the same for a failed run, and the Gateway's Activity page for each line of **Recent failures**. A person who is not an
  administrator sees the id to give one.
- Through the operation `failure show` of the service, with the id as `failure`. It is served as `GET /api/v1/failures/{id}` on the service, as the
  MCP tool `failure_show`, and to the console's agents. The console relays a managed service's operation as `failure_show_on_<server>`, and its
  own route `GET /api/v1/failures/{id}` for an administrator of that service.

An id the service no longer keeps answers 404, and the screen says "The service no longer keeps failure 7f3a2c...".

What everyone else is told:

- A failure whose text comes from outside the suite (a database driver, the network, a file) gets the classified words of `DbDataKit.Connections`,
  for example `The login was rejected. [odbc 28000]`. The driver's text can hold a row's values, a host name or a user name.
- A refusal the suite's own code wrote (a task that throws `TaskFailureException`, a check that names what is wrong) keeps its message, so the
  person can fix what it names.
- Any other exception in a task or a job (an author's bug) is told as its type and message: `InvalidOperationException: the input has no
  rows`.
- A failed request that is none of these answers "The service could not complete the request.".

Each answer ends with `(failure <id>)`.

Only the outside text waits for an administrator: it can hold a row's values, a host name or a user name. The person who runs a task can fix an
author's bug or a refusal from its words alone.

An administrator reads a detail with one operation, `failure show`, on every service. An operation answers every caller the same way, so `run show`
and the Gateway's answers never carry the detail; they carry the id.

A log line names the failure's kind, its code and its id, and never a driver's text. Example: the Gateway logs `Data source duck failed: Syntax
Catalog-Error (failure 7f3a2c...)`. The driver's text is in the detail, so a log read by someone who is not an administrator does not show a row's
values. A detail kept in memory is gone after a restart: read it while the service keeps it.
