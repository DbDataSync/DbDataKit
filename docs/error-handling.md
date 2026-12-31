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
The line's structured fields are redacted the same way and stay on the line, so a log reader can still search by them.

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

**An exception is handled at an edge** ([below](#exceptions-are-handled-at-the-edges)): a `catch` anywhere else rethrows, wraps, or says in a
comment why the work carries on.

**What a person is shown** is a separate rule: a user of a front end gets the failure's words and an id; an administrator of the service gets the
full detail (["Who reads a failure's detail"](#who-reads-a-failures-detail)). Both come from the same kept exception, so nothing here depends on who reads it.

**A request that ends in an exception has an id.** The hosting library catches it (`FailureDetailMiddleware`, the first step of every
service's pipeline) and hands it to the failure path ([below](#one-path-for-every-failure)), which keeps its detail in the service's log
([The log a service keeps](#the-log-a-service-keeps)) and writes the whole exception to the log with the same id. The caller gets a 500 with the
words and the id:

```json
{"error": "The statement was not accepted by the server. [db 42703] (failure 7f3a2c...)", "failure": "7f3a2c..."}
```

The detail holds the type, message and stack of the exception and of each inner exception (the first 20), the engine's own message and code
when a database failed, and what failed (the request's method and path), every text passed through the process's redactor. A driver's
failure gets the classified words of `DbDataKit.Connections`; any other failure gets "The service could not complete the request.". A request
the caller abandoned and one the server could not read (`BadHttpRequestException`) are not failures. When the answer had started before the
exception, the detail is still kept and logged, and the caller sees a broken answer.

## No code decides by the words of a message

A message is written for the person who reads it. A library changes its words in its next release and we change ours when we edit a sentence, and
code that searched for the old words then does the other thing without failing. So code tells one failure from another by something made for
that:

- A failure of ours that a caller acts on has a type of its own, or a property set by the code that throws it. A Runner's refusal carries a
  `code` in its answer (`not_ready_everywhere`), and the caller reads the code and the HTTP status.
- A database error is told by the driver's error number or SQLSTATE: the state engines in `StateDatabaseErrors` and each state dialect's
  `IsUniqueViolation`, connections in the failure mapper of their provider.

```csharp
catch (DeployException ex) when (ex.Code == RunnerRefusalCodes.NotReadyEverywhere)
```

Some libraries say what went wrong in words only: DuckDB for an error found while a statement is prepared, unixODBC for a driver it cannot open,
Analysis Services, libgit2 for an HTTP status, Kestrel for the port it could not bind. Code that has to read those words says why in a comment
that starts `message text:`. Where the code throws its own error after
reading them, the original is the inner exception, so its words can still be read.

```csharp
// message text: libgit2 names the server's HTTP status in its words only
var text = ex.Message;
```

`scripts/check_message_matching.py` fails on product code that searches a message (`Contains`, `StartsWith`, a regular expression, a comparison
with a literal), and on product TypeScript that searches an error's `.message`, where there is no such comment.

## A message names a file by its service

A message that points at a file or a folder names the program that uses it, the server it runs on, and the path in that program's own folder.
An absolute path is shown only with where it is: the machine, the VM and the container. A message writes it in one of two forms, such as
`/etc/dbdatakit/host.yaml (Host db-01, VM dbdatakit, container dbdatakit-gateway)` and
`/etc/dbdatakit/host.yaml (stored on db-01/dbdatakit/dbdatakit-gateway)`, or keeps them as fields with the error (the server, the VM, the
container). Without them, inside a container or a mount, an absolute path is a path the reader does not find the file at: the sandbox
launcher reads `/etc/dbdatakit-sandbox/sandbox.yaml` on one machine, and the same file can sit elsewhere on the next. A message names the file
this way instead:

```
`sandbox.yaml` in the settings folder of the sandbox launcher (`dbdatakit-sandbox`) on `runner-01`: `root` must be an absolute folder of this
machine; leave it out for the launcher's own data folder.
```

This covers every text a person reads: an error or a refusal, a warning, a command's output and a screen.

`ServicePaths` (`DbDataKit.Hosting.Startup`) writes the name, so every program words it the same way:

- `ServicePaths.FileIn("sandbox.yaml", ServiceFolder.Settings, ServicePaths.SandboxLauncher, "runner-01")` gives the sentence above.
- `ServicePaths.Describe(path, folderPath, folder, program, server)` turns a path the program holds into that sentence when the path is in the program's folder.
- The folders are the settings folder (`host.yaml`, `sandbox.yaml`), the data folder (a service's state, the launcher's runs) and the logs folder
  (the startup-failure file).
- A program names itself with `ServicePaths.Of(SuiteServices.Runner)`, `ServicePaths.HostService` or `ServicePaths.SandboxLauncher`.

`ServicePaths.ThisMachine` gives the server's name. The host service and the sandbox launcher run on the machine or with its host name. A
service's container has the service's name as its host name (`runner`), so the host service gives each service container the machine's name in the
variable `DBDATAKIT_HOST_MACHINE`, and the service's messages name the same server the host's do. A container started without the host service
names its own host name. Example: the Runner on `db-01` fails to start, and its output says the full reason is in
`dbdatakit-runner/startup-failure-dbdatakit-runner.txt` in the logs folder of the Runner (`dbdatakit-runner`) on `db-01`. A person reads it in
the service's output or on the machine that runs it. The lists of what to back up name a program's folders without a server, since they are the
same on every machine.

These paths stay as they are:

- **A path the person gave.** A file named on the command line (`--settings ./test.yaml`, `--out package/`) or in a setting (`platform:`, a
  data source's allowed folders) is shown as the person wrote it. It is their name for the file. The data folder given with `--repo` counts as a
  path the person gave.
- **A file of the operating system on the machine where the person runs the command.** The host's install writes the machine's command
  `/usr/local/bin/dbdatakit`, and the command to load the AppArmor profile names `/etc/apparmor.d/dbdatakit-container`. The person types these paths on that machine, and the
  file is there.
- **A field of a log entry or of the startup-failure file.** The text of a log entry follows the rule, and a field may hold the whole path for an
  administrator who reads the container's own files. `logger.LogWarning("The file {Path} is not readable.", path)` keeps the path as the field
  `Path`. The startup-failure file says "`dbdatakit-runner/startup-failure-dbdatakit-runner.txt` in the logs folder of the Runner (`dbdatakit-runner`) on `db-01`"
  in its sentences, and lists `Folder: /var/lib/dbdatakit/runner` among its facts.

The repository check `scripts/check_message_paths.py` reads the C# code of every product and fails, naming the file and the line, on a message
with an absolute path in it. It finds these:

- A string literal that holds a space, so it is text, and an absolute path in it: `/etc/`, `/var/`, `/opt/`, `/srv/`, `/home/`, `/root/`,
  `/run/`, `/usr/`, `/tmp/`, `/mnt/`, `/lib/`, a drive (`C:\`), `%ProgramData%`, `%ProgramFiles%`, `%LocalAppData%` or `%AppData%`.
- A hole of such a text that makes a path absolute: `Path.GetFullPath(...)`, `AppContext.BaseDirectory`, `Environment.CurrentDirectory`,
  `Directory.GetCurrentDirectory()`.
- A hole that names a string constant holding an absolute path: `$"No launcher answers on {DefaultSocket}."`.

A string with no space (`"/etc/dbdatakit"` as a constant) is a value, and the check does not read it. A raw string literal (`"""..."""`) holds a
file or a script the code writes, and the check skips it too. It does not count a string constant whose declaration is marked as below.

A message passes when its words, the paths and file names left out, include `host`, `machine` or `server`, and `VM`, and `container` (`host.yaml`
is a file name, so it does not name the host), or when it says `stored on <machine>/<VM>/<container>`. The check looks only for those words and
that form: it does not see whether they say where the path is. Example: `$"/etc/dbdatakit/host.yaml (Host {machine}, VM {vm}, container {container}) cannot be read."` passes,
and so does `$"/etc/dbdatakit/host.yaml (stored on {machine}/{vm}/{container}) cannot be read."`.

Other text that names an absolute path on purpose says why in a comment with the words
`absolute path`, on its line or one of the three lines above it. A shell command that a container runs, or a file of the operating system as in
the list above, is marked this way. The check does not follow a path through a variable, so a message built from a `path` variable is held to
the rule by review. Messages built from a path variable that still show the full path: the console's `settings.yaml` parse errors, the YAML
errors of `FolderPermissions.SettingIn`, the host's folder permission messages (`HostFolders`), the hash mismatches of `HostRelease` and the
signer's export-file messages. It reads C# only; the screens in `Shared/web` and the scripts in `dist/` are held to the rule by review.

The check's baseline, `scripts/message_paths_baseline.txt`, is empty. A message with an absolute path fails the check at once.

## Exceptions are handled at the edges

An exception is caught where it would otherwise end something or reach a person: a request, a task's run or step, a background loop's pass, a
Flight call, the console's relay to a managed server, a command's exit. That place is an edge, and the method is marked `[FailureEdge("what it
guards")]` (`DbDataKit.Failures`). At an edge the `catch` hands the exception to the failure path, which logs it and gives the words a person
sees.

Everywhere else a `catch` does one of these:

- It rethrows (`throw;`).
- It throws a new exception with the caught one as the inner exception, to add what the caller needs to know.
- It hands the exception to the task a caller awaits (`SetException`, `TrySetException`).
- It recovers or retries, and a comment that starts `recovery:` or `retry:`, inside the `catch` or on the line above it, says why the work can
  go on.
- It ends work that was asked to stop: `catch (OperationCanceledException) when (stop.IsCancellationRequested)`.

```csharp
catch (FileNotFoundException) // recovery: a service with no settings file runs on the defaults
{
    return Settings.Default;
}
```

A `catch` that only logs, swallows the exception, returns a default or writes an answer for a person anywhere but an edge hides the cause from
the code that called it.

Example: a sweep loop's pass fails on a closed connection. The loop's `ExecuteAsync` is the edge. Its `catch` writes the failure's entry with the
whole exception and the loop waits for the next pass. The helper that opened the connection has no `catch` of its own, so the entry's stack shows
where the connection was opened.

The analyzer `DbDataKit.Failures.Analyzers` holds every project under a `src` folder to this when it compiles. Warnings are errors, so a build
fails on:

- `DBKF001`: a `catch` that is not in an edge and does none of the above.
- `DBKF002`: a call of `FailureLog.Fail`, `Received` or `Detail` in a method that is not marked as an edge.
- `DBKF003`: `FailureDetail.From` called outside `DbDataKit.Failures`; the failure path makes every detail.

The files that held such catches when the analyzer was added are listed in `Shared/build/failure_edges_baseline.txt`, each with its count, the same
way as the caught-exceptions list above. A listed file may hold up to its count. A file that holds fewer fails with `DBKF004` until its count is
lowered, or its line deleted, so the list only shrinks. A file with code its symbols leave out (`#if`) is held only to the upper count, since
its count differs between Windows and Linux. The list is in `Shared/build` because every build reads it, so a change to it alone builds and tests the products in CI.

## One path for every failure

Every service handles an exception at an edge the same way, through `FailureLog` (`DbDataKit.Failures`):

```csharp
[FailureEdge("each pass of the sweep")]
protected override async Task ExecuteAsync(CancellationToken stop)
{
    while (!stop.IsCancellationRequested)
    {
        try { await SweepAsync(stop); }
        catch (Exception ex) when (!stop.IsCancellationRequested)
        {
            log.Fail(ex, "a pass of the sweep", failures, LogLevel.Warning);
        }
        await Task.Delay(interval, stop);
    }
}
```

`log.Fail(exception, where, store)` does three things:

- It gives the failure an id and the words a person sees ([Who reads a failure's detail](#who-reads-a-failures-detail)).
- It keeps the detail in the store it is given, when there is one. A service's store is its log.
- It writes one entry to the service's log: the whole exception, inner exceptions and stacks, passed through the process's redactor like every
  log line.

It returns the detail, so the edge answers with its words and id (`detail.Answer`, or `$"... (failure {detail.Id})"`).

The entry is the same in every service: the console, the Gateway, the Runner, the Workspace, the host service, the sandbox launcher and the ODBC
proxy. Its event is `5000 Failure`, its text is `{FailureWhere} failed (failure {FailureId})`, its exception is the one that was caught, and it
carries these fields, so a log reader can search and count by them:

| Field | Holds | Example |
| --- | --- | --- |
| `FailureId` | the id a person was told | `7f3a2c...` |
| `FailureWhere` | what failed | `GET /api/v1/runs`, `the data source 'erp'` |
| `FailureWords` | the words a person was told | `The statement was not accepted by the server. [db 42703]` |
| `FailureKind` | the classified kind of a driver's failure, or empty | `Syntax` |
| `FailureCode` | the code of that kind, or empty | `Catalog-Error` |
| `FailureEngineCode` | the database's own code, or empty | `42703` |

The level is `Error` unless the edge names another: a background loop that tries again on its next pass writes `Warning`. The service's logging
settings decide which levels are written, as for any log line. The detail is kept in the store at every level. An edge that passes no store
has its detail kept by the service's log when the log keeps the entry's level.

Two other entries of the path:

- `FailureLog.Received(detail)` writes the entry for a detail another process made. The Runner writes it for the failure a task's process sent
  with its run, so the Runner's log holds the task's exception with the same id as the run.
- `FailureLog.Detail(exception, where)` makes a detail in a process that has no log of its own, a task's process, which sends it to the Runner.

Example: a Gateway query fails because the table `salaries_of_the_board` does not exist. The Flight SQL client is told
`The statement was not accepted by the server. [duckdb Catalog-Error] (failure 7f3a2c...)`. The Gateway's log has the entry
`the data source 'duck' failed (failure 7f3a2c...)` with DuckDB's exception, which names the table. An administrator who reads failure 7f3a2c...
with `failure show` sees the same exception.

Ordinary log lines (what a service started, a setting it read, a retry it is about to make) are written with the standard `ILogger` calls and do
not go through the failure path.

## The log a service keeps

The console, the Gateway, the Runner, the Workspace service and the ODBC proxy each keep their log in `logs.db`, a SQLite file apart from the
state database. It is in the service's volume, beside its state file, and in the ODBC proxy's data folder
([install.md](install.md#the-data-folder-and-the-volume)). The file holds two things:

- Every log entry at the service's log level or above: its time, level, logger, event, text and whole exception, and the failure's id for a
  failure's entry.
- The detail of every failure, at any level. `failure show` reads it.

Every text is passed through the process's redactor before it is written. An entry is written within half a second of being logged. The
service makes its folder at the folder step of its start; the entries logged before that step are written once the folder is there.

The `logs:` section sets how long the log is kept and its level:

```yaml
logs:
  keep_days: 30      # 14 when left out; from 1 to 3650
  level: warning     # trace, debug, information (when left out), warning, error or critical
```

The section is kept in the console's configuration repository, in the file of the service's configuration folder that holds its other settings, so
every instance of a service writes at the same level and the repository's history shows who changed it:

| Service | File in the console's configuration repository |
| --- | --- |
| the console | `logs.yml` at the root |
| a Runner group | `servers/<instance id>/runner.yaml` |
| the Workspace | `servers/<instance id>/workspace.yaml` |
| the Gateway | `servers/<instance id>/server.yaml` |
| the ODBC proxy | `servers/<instance id>/proxy.yaml`, beside its `sources/` |

The console writes the section when an administrator keeps a level on the Logs page ([below](#the-logs-screen)): it commits the file in that
person's name and sends the folder to each instance of the server ([configuration.md](configuration.md)). A service reads the section at its start
from its copy of the folder, and again each time a new copy arrives, so a kept level applies without a restart. The console reads `logs.yml` again
after each commit of its repository. A service whose copy has no section, or has not arrived yet, writes `information` and up and keeps 14 days. A
copy whose section the service does not take is refused with the file and the key named, and the service keeps what it had. The console and the
Gateway log a warning instead and keep the level and days they had.

A `logs:` section in a service's settings file on its machine (`settings.yaml` of the console, `server.yaml` of a Runner, the Workspace or the
ODBC proxy) stops the service's start. The message names that file and the file the section is read from now:

```
server.yaml: the `logs:` section (line 12) is not read from this file. The log's level and the days it keeps are set in runner.yaml of the Runner
group's configuration folder in the console's configuration repository, on the console's Logs page under Keep. Remove the section from server.yaml,
then set the level again on the Logs page.
```

The Gateway's `server.yaml` is itself a file of its configuration folder in the console's configuration repository, so its section stays there.

The service deletes the entries and details older than `keep_days` when it starts, every hour after, and at once when a new copy keeps fewer days.
The loggers of the .NET framework and of gRPC (a name that starts `Microsoft.`, `System.` or `Grpc.`) are kept from `warning` up, so the lines the
web server writes for each request do not fill the log.

The level decides what every logging provider of the service writes: the log, the service's error stream and the Windows event log. The error stream
gets one line for each entry, its level and text with the whole exception after them, such as
`Information: orders is paused: 3 change(s) of sales do not start it.`; the container platform keeps it as the service container's log, and
`dbdatakit logs <service>` prints its last lines. The Windows event log gets warnings and errors only, and nothing below the service's level.

Every logger of a service writes through these providers: the loggers of the parts it makes before its web host (its outbound list, the checks of its
connections), whose entries wait until the host is made and are then written in their order, and the loggers of a listener it runs as a web server of
its own (the Gateway's public listener, its modules and the listener that answers the console during a join, the views module's own listener, the
socket the Runner's task processes talk to, the ODBC proxy's Flight listener). So the same levels decide what each of them writes.

The framework's `Logging` settings do not change what a service writes: the service ignores every rule of them, both a rule for every provider
(`Logging__LogLevel__Default`) and a rule for one provider (`Logging__Console__LogLevel__Default`). The `logs:` section and the levels set while the
service runs ([below](#the-level-set-while-a-service-runs)) decide it.

A logger is named after the service and the part that writes: the Runner's engine (its runs, schedules and triggers) writes as `DbDataRunner.Engine`,
its outbound list as `DbDataRunner.Outbound`, the Gateway's access checks as `DbDataGateway.Access`. A search with `count_by: category` lists the
loggers a service has written with.

An administrator of the service searches the log with the operation `log search`. It is served as `POST /api/v1/operations/log/search` on the service,
as the MCP tool `log_search`, and to the console's agents, which reach a managed service's log as `log_search_on_<server>`. The filters are:

| Input | Finds | Example |
| --- | --- | --- |
| `from`, `to` | entries from a time, up to a time: an ISO 8601 time or how long ago | `2026-12-24T09:00:00Z`, `1h`, `30m`, `2d` |
| `level` | entries at a level or above | `warning` |
| `category` | entries of a logger and every logger under it | `DbDataRunner.Engine` |
| `failure` | the entry of a failure, by the id a person was told | `7f3a2c...` |
| `text` | entries whose text or exception holds it, letter case ignored | `regoin` |

`sort` is `newest` (the default), `oldest` or `level`. `count_by` counts the entries found by `level`, `category` or `hour`. `limit` gives 1 to
1000 entries, 100 when left out, and `before` gives the next page of a search sorted newest first. A search with no filter reads the last hour.
The time, the level, the logger and the failure id are indexed, so a search bounded by them reads only what it needs.

Example: a person was told `(failure 7f3a2c...)`. Omar, an administrator of the Runner, asks for `log_search_on_runner` with `failure:
7f3a2c...` and reads the entry with its exception. He asks again with `from: 1h` and `count_by: level` and sees `information: 412, warning: 3,
error: 1`.

A `logs.db` of another version stops the service's start with a message that names the file; deleting the file starts a new log.

## The level set while a service runs

An administrator of a service sets the level its log is written at while it runs, for the whole service or for one logger, for a time from 1 minute
to 7 days. The level takes effect at once, for the next entry, and when the time ends the level of the `logs:` section is back. A restart of the
service ends it too. A level that should last is kept on the Logs page, in the `logs:` section.

Example: Ana's run fails with `(failure 7f3a2c...)`, and the entry does not say enough. Omar, an administrator of the Runner, sets `debug` for the
logger `DbDataRunner.Engine` for 10 minutes. Ana runs the task again. The Runner's log and its error stream hold the debug entries of that run, and
10 minutes later the Runner writes `information` and up again.

Which level a logger is written at:

- A level is set for its name or a name above it (`DbDataRunner` covers `DbDataRunner.Engine` and `DbDataRunner.Outbound`): the level set for the longest such name.
- A level is set for the whole service: that level. The framework's loggers (`Microsoft.`, `System.`, `Grpc.`) stay at `warning` and up under it, so a
  raise of the whole service to `debug` does not write a line for every request. A level set for their own name, such as `Microsoft.AspNetCore.Routing`,
  lowers that.
- No level is set: the `logs:` section's, with the framework's loggers from `warning` up.

A second level set for the same logger, or for the whole service, replaces the first. The level is kept in the service's memory and nowhere else.

A raise reaches the service's error stream as well as its log, because one level decides both. While the whole service is at `debug`, its debug
entries also fill the container platform's log of the service container, and `dbdatakit logs <service>` prints them. Raise one logger, such as
`DbDataRunner.Engine`, when the entries of one part are enough.

The operations, each for an administrator of the service:

| Operation | MCP tool | What it does |
| --- | --- | --- |
| `log-level show` | `log_level_show` | the level of the `logs:` section and each level set while the service runs, with who set it and when it ends |
| `log-level set` | `log_level_set` | `level` (`trace` to `critical`) for `for` (`10m`, `1h`, `2d`), for the whole service or for `category` |
| `log-level clear` | `log_level_clear` | ends the level set for the whole service, or for `category`, before its time |

They are served as `POST /api/v1/operations/log-level/<verb>` on the service, and the console offers them to its agents as
`log_level_set_on_<server>` and the others. Each service records each set and clear in its audit as the person's
call, with the logger as its target and the level and the time in its details. The ODBC proxy records them in its `audit.log`
([docs/odbc-proxy.md](odbc-proxy.md#its-audit)).

## The Logs screen

The console's **Logs** page, under **Operate**, reads the log of the console itself and of each server it manages. It is for an administrator of
the service whose log it reads; anyone else is refused by that service.

- **Service** picks the log: this console, or a server by its name.
- The level card shows the level of the service's `logs:` section and each level set while it runs, with its end and an **End now** button.
  **Set the level** sets the level chosen, for the whole service or the logger typed, for the time chosen (10 minutes to 7 days).
- **Keep** sets the lasting level and the days the log keeps. The console commits them into the service's file in its configuration repository
  in the person's name, and the card shows the file. While a server's copy has not arrived, the card shows both the level the service writes and
  the level kept. Keep is for an administrator of the console; a viewer of the console reads the kept level.
- The search filters by failure, time (the last 15 minutes to the last 7 days, or everything kept), level, logger and text, sorts newest first,
  oldest first or highest level first, and counts the entries found by level, logger or hour. **Older entries** reads the next page of a search
  sorted newest first.
- **Failure** takes the id, or the whole sentence a person was shown: `The statement was not accepted by the server. [db 42703] (failure 7f3a2c...)`
  finds the entry of `7f3a2c...` at any time the log still keeps it.
- An entry with an exception opens to show it, and an entry of a failure shows **Show the detail**, which reads the failure's detail.

`/logs?service=<server id>&failure=<id>` opens the page on that server's log with the failure filled in.

Each call of the page runs the service's own operation as the signed-in person: the console's through its own operations, a server's through
the console with the person's token (`POST /api/logs/<service>/search`, `GET /api/logs/<service>/failures/<id>`, and `GET`, `POST` and `DELETE
/api/logs/<service>/levels`, where `<service>` is `console` or the server's id). Keep is the console's own: `GET` and `PUT
/api/logs/<service>/settings` read and commit the section in the console's configuration repository.

Example: Ana was shown `(failure 7f3a2c...)` on the Runs page of `runner-eu`. Omar opens **Logs**, picks `runner-eu`, pastes Ana's sentence into
**Failure** and presses **Search**. The one entry, `the run of orders failed (failure 7f3a2c...)`, opens to PostgreSQL's
`column "regoin" does not exist`.

Example: the Runner group `runner-eu` writes too little to follow a problem that comes back each night. Omar picks `runner-eu`, chooses `debug`
and 30 days under **Keep** and presses **Keep**. The console commits `servers/runner-eu/runner.yaml` with `Keep runner-eu's log at debug for 30
days` in Omar's name and sends the folder; each instance of the group writes `debug` from the next entry, with no restart.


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
- A Sync pass that fails on a Runner keeps its detail with the run, and the pass's line in the run's log names the id: `Run failed: The
  statement was not accepted by the server. [db 42P01] (failure 7f3a2c...)`. The detail holds the driver's text.
- The Gateway keeps the detail of each failed request, model refresh and Flight SQL query in its log. A Flight SQL client gets
  the words and the id in the status detail.
- The ODBC proxy keeps the detail of each failure of a source it reads for a caller in its log. The caller is told the id and the
  proxy, as `(failure 7f3a2c... of the ODBC proxy 'winsrv01')`, and the detail the Runner or the Gateway keeps of the same failure names it too, so
  an administrator of the proxy reads the driver's text there ([odbc-proxy.md](odbc-proxy.md#when-a-source-fails)).
- The console and the Workspace service keep the detail of each failed request in their log. A Workspace build that could not run
  keeps its detail there too, and the build's error names the id.

A detail in a service's log is kept for the days the log keeps ([The log a service keeps](#the-log-a-service-keeps)), across restarts. A Runner's
detail of a run is kept as long as the run.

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

