# ERRORDETAILS: an administrator can investigate every failure

## Goal

Any failure in the suite can be investigated by an administrator of the service it happened in. A failure is any exception that ends a request, a
run, a step, a read or a background job: a driver's failure, a bug in our code, a timeout, a refused file. Its detail is kept with the record of
what failed: the exception's type and message, its inner exceptions, the stack trace and, for a database, the engine's own message and code, all
passed through the redactor. An administrator of the service sees the detail on the console's screens and with the operation `failure show`. Everyone
else, and every user of a front end (an app, a Flight SQL client, a report tool), sees the failure's words and its id, which they can give an
administrator. The words depend on where the failure's text came from: a driver's, the network's or a file's failure gets the classified words; a
refusal the suite's code wrote keeps its message; any other exception is told as its type and message (`docs/error-handling.md`, "Who reads a
failure's detail").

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
- Every `catch` that throws its own exception passes the caught one (`scripts/check_caught_exceptions.py`), except in three files that are being
  deleted: the Gateway's `WorkerProcessHost.cs` (with the 32-bit worker, CI-45), its `LineageCommand.cs` (the `lineage` verbs, CLI-5) and
  `DbDataStore.Server/StoreConnections.cs` (CLI-6). Their lines in `scripts/caught_exceptions_baseline.txt` leave with the files.
- `DbDataKit.Failures` makes a failure's detail from any exception (`FailureDetail.From`: the chain's types, messages and stacks, the engine's
  message and code, redacted, with an id) and keeps it in memory (`FailureDetailStore`). The hosting library keeps the detail of every request
  that ends in an exception and answers the classified words and the id.
- The Runner keeps the detail of each failed run, step and task host with the run, a preflight finding names the id, the Gateway keeps the detail
  of each failed request and Flight SQL query, and the console and the Workspace keep theirs; an administrator of each service reads a detail with
  the operation `failure show` and on the console's screens. Who reads what, and where each service keeps it: `docs/error-handling.md`, "Who
  reads a failure's detail".

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| ERRORDETAILS-11 | A message a person sees (a refusal, an error, a warning, a command's output, a screen) that points at a file or folder names the service that uses it, the server it runs on and the path relative to that service's own folders, for example "`sandbox.yaml` in the settings folder of the sandbox launcher (`dbdatakit-sandbox`) on `runner-01`", never an absolute path: inside a container or a mount an absolute path is not where the reader finds the file (owner, 2026-12-04, applies everywhere). `docs/error-handling.md` states the rule with that example; every existing message across the suite is changed to it; a repository check `scripts/check_message_paths.py` finds absolute paths (`/etc/`, `/var/`, `/opt/`, `%ProgramData%`, `C:\\` and the like) in message strings of product code, with a baseline that only shrinks | none | M | the check passes with an empty baseline; `scripts/tests` has a test with a fixture message holding an absolute path that the check refuses, naming the file and the line, and one with a relative path that it accepts |

## Proposed decisions

None.

## Needs from other subjects

- None.

## Shared areas touched

- `Shared/src/DbDataKit.Connections.*` (failure classification), `DbDataKit.Hosting`, the Runner's run store and API, the Gateway's management API,
  the console's run and server screens.
