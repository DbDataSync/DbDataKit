# ERRORDETAILS: an administrator can investigate every failure

## Goal

Every service handles an error the same way, through one code path: the failure gets an id, a person sees its plain words and the id, and the
full exception goes to the service's log. An administrator sets the log level, can raise it for a short time while a person repeats what failed,
and searches, sorts and counts the log, kept for a period they choose.

Example: Ana's Sync preflight reads `crm.dbo.orders` with the filter `regoin > 0`. Ana, an approver, sees "The statement was not accepted by the
server. [db 42703] (failure 7f3a...)". Omar, an administrator of the Runner, opens the run on the console and sees PostgreSQL's
`column "regoin" does not exist`, the statement and the stack.

No code loses an exception's details. Code that throws its own error in place of one it caught passes the original as the inner exception,
logs it, or both. That holds in every place an error can be replaced: a `catch` that throws a clearer message, a `Dispose` or `finally` that runs
while an error is already on its way out, and a test's setup and cleanup. Example: a migration fails on SQL Server and the connection closes.
Releasing the migration lock must not throw its own "connection is closed" error in place of the migration's error. The person running the test
sees the migration's error, with the release's problem logged beside it.

The detail can hold values from a row (a duplicate key's value in a constraint message); it is shown to administrators only.

## What exists today

- `ConnectionFailure` (`Shared/src/DbDataKit.Connections.Abstractions`): a driver failure is classified into a kind and a code, and
  `PublicMessage` is fixed text per kind, with the id of the failure's detail when a service kept one. The driver's exception is the failure's
  inner exception, and only the detail holds its text.
- Each process has one redactor, `Redactor.Process` (`DbDataKit.Secrets.Abstractions`): the secret resolvers register every value they return,
  and the hosting library passes every log line through it (`docs/error-handling.md`).
- Every `catch` that throws its own exception passes the caught one (`scripts/check_caught_exceptions.py`), except in two files that are being
  deleted: the Gateway's `LineageCommand.cs` (the `lineage` verbs, CLI-5) and
  `DbDataStore.Server/StoreConnections.cs` (CLI-6). Their lines in `scripts/caught_exceptions_baseline.txt` leave with the files.
- Every service handles an exception at an edge, a method marked `[FailureEdge]`, through one path, `FailureLog.Fail` (`DbDataKit.Failures`):
  it gives the failure its id and words and writes one log entry with the whole exception and the fields `FailureId`, `FailureWhere`,
  `FailureWords`, `FailureKind`, `FailureCode` and `FailureEngineCode`, through the standard logging at the level of the service's `logs:` section and any level set while it runs.
- Each service (console, Gateway, Runner, Workspace, ODBC proxy) keeps its log in `logs.db` beside its state file (`DbDataKit.Logs`: a logger
  provider and the failure path's store write it), for the days and at the level of its `logs:` section, kept in its file of the console's configuration repository and set on the
  console's Logs page under Keep; it holds every entry at that level and
  every failure's detail, redacted. The operation `log search` filters it by time, level, category, failure id and text, sorts and counts, and
  `failure show` reads it (`docs/error-handling.md`, "The log a service keeps"). An administrator sets the level for the whole service or one
  logger for 1 minute to 7 days with `log-level set` (`DbDataKit.Logs.LogLevels`, read by every logging provider for each entry), and the
  console's Logs page searches, sorts and counts each service's log, opens a failure's entry from its id and sets a level for a time
  (`docs/error-handling.md`, "The level set while a service runs" and "The Logs screen"). The analyzer `DbDataKit.Failures.Analyzers` refuses a `catch` away from
  an edge that neither hands the exception on nor names its recovery; the 1,844 catches it found when it was added, in 715 files, are listed in
  `Shared/build/failure_edges_baseline.txt` (`docs/error-handling.md`, "Exceptions are handled at the edges").
- A message that points at a file names the program, its folder and the server, never an absolute path (`ServicePaths` in
  `DbDataKit.Hosting.Startup`), and `scripts/check_message_paths.py` refuses a message of product code that names one (`docs/error-handling.md`,
  "A message names a file by its service").
- The Runner keeps the detail of each failed run, step and task host with the run, a preflight finding names the id, the Gateway keeps the detail
  of each failed request and Flight SQL query, and the console and the Workspace keep theirs; an administrator of each service reads a detail with
  the operation `failure show` and on the console's screens. Who reads what, and where each service keeps it: `docs/error-handling.md`, "Who
  reads a failure's detail".

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |

## Proposed decisions

### ERRORDETAILS-P1: a service in a container leaves the server out of a message that names a file

Awaiting the owner.

The rule asks a message to name the server. The host service and the sandbox launcher run on the machine and know its name:
"`host.yaml` in the settings folder of the host service (`dbdatakit`) on `db-01`". A service in a container (the console, the Gateway, the Runner,
the Workspace) sees only its container's host name, which the host sets to the service's short name (`runner`). Today such a message leaves the
server out. Example: the Runner fails to start, and Omar reads "The full reason is in `dbdatakit-runner/startup-failure-dbdatakit-runner.txt` in
the logs folder of the Runner (`dbdatakit-runner`)". He reads it on the screens of the server whose start failed, so he knows which server it is.

- **A. Leave the server out in a container (built).** Nothing changes in the containers; the screen or the machine where the message shows
  names the server.
- **B. The host gives each container the machine's name** in one more variable, and `ServicePaths` names it in every message. The container then
  holds one more value from the host, beside the endpoint variable that is the only one today.

Recommendation: A. The person always reads the message where the server is already named, and B adds a value to every container for that alone.

### ERRORDETAILS-P2: a path a person gave, and a file of the operating system, stay as they are

Awaiting the owner.

The rule says "never an absolute path". Two kinds of path keep their absolute form in what is built:

- A path the person gave on the command line or in a setting: `dbdatakit check --settings /srv/test/host.yaml` answers "`/srv/test/host.yaml`:
  the host service's settings file is not there". The person typed that name, and a rewritten one would not match what they typed.
- A file of the operating system on the machine where the person runs the command: `dbdatasync tool install` says
  "Linked '/usr/local/bin/dbdatasync'", and the AppArmor check tells the person to write the profile to `/etc/apparmor.d/dbdatakit-container`.
  The person types these paths on that machine. The check skips such text when a comment on it says why with the words `absolute path`.

- **A. Keep both (built).**
- **B. Name them by program and folder too**, for example "the AppArmor profile `dbdatakit-container` in AppArmor's profiles folder on `db-01`",
  and drop the comment that lets the check skip a line.

Recommendation: A. In both cases the absolute path is where the person finds the file.

## Needs from other subjects

- None.

## Shared areas touched

- `Shared/src/DbDataKit.Connections.*` (failure classification), `DbDataKit.Hosting`, the Runner's run store and API, the Gateway's management API,
  the console's run and server screens.
