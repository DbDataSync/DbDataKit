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
  `FailureWords`, `FailureKind`, `FailureCode` and `FailureEngineCode`, through the standard logging at the level the service's settings allow.
- Each service (console, Gateway, Runner, Workspace, ODBC proxy) keeps its log in `logs.db` beside its state file (`DbDataKit.Logs`: a logger
  provider and the failure path's store write it), for the days and at the level of its `logs:` section; it holds every entry at that level and
  every failure's detail, redacted. The operation `log search` filters it by time, level, category, failure id and text, sorts and counts, and
  `failure show` reads it (`docs/error-handling.md`, "The log a service keeps"). An administrator sets the level for the whole service or one
  logger for 1 minute to 7 days with `log-level set` (`DbDataKit.Logs.LogLevels`, read by every logging provider for each entry), and the
  console's Logs page searches, sorts and counts each service's log, opens a failure's entry from its id and sets a level for a time
  (`docs/error-handling.md`, "The level set while a service runs" and "The Logs screen"). The analyzer `DbDataKit.Failures.Analyzers` refuses a `catch` away from
  an edge that neither hands the exception on nor names its recovery; the 1,844 catches it found when it was added, in 715 files, are listed in
  `Shared/build/failure_edges_baseline.txt` (`docs/error-handling.md`, "Exceptions are handled at the edges").
- The Runner keeps the detail of each failed run, step and task host with the run, a preflight finding names the id, the Gateway keeps the detail
  of each failed request and Flight SQL query, and the console and the Workspace keep theirs; an administrator of each service reads a detail with
  the operation `failure show` and on the console's screens. Who reads what, and where each service keeps it: `docs/error-handling.md`, "Who
  reads a failure's detail".

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| ERRORDETAILS-11 | A message a person sees (a refusal, an error, a warning, a command's output, a screen) that points at a file or folder names the service that uses it, the server it runs on and the path relative to that service's own folders, for example "`sandbox.yaml` in the settings folder of the sandbox launcher (`dbdatakit-sandbox`) on `runner-01`", never an absolute path: inside a container or a mount an absolute path is not where the reader finds the file (owner, 2026-12-04, applies everywhere). `docs/error-handling.md` states the rule with that example; every existing message across the suite is changed to it; a repository check `scripts/check_message_paths.py` finds absolute paths (`/etc/`, `/var/`, `/opt/`, `%ProgramData%`, `C:\\` and the like) in message strings of product code, with a baseline that only shrinks | none | M | the check passes with an empty baseline; `scripts/tests` has a test with a fixture message holding an absolute path that the check refuses, naming the file and the line, and one with a relative path that it accepts |

## Proposed decisions

### ERRORDETAILS-P1: a level set from the console lasts for a time and lives in the service's memory (awaiting the owner)

Omar sets the Runner's level to `warning` for `DbDataKit.Runner.Sweep` on the Logs page to quiet a noisy loop. He must choose how long: 10 minutes
to 7 days. After that time, or when the Runner restarts (an upgrade, a crash), it writes the `logs:` section's level again. To keep `warning`, he
writes it in the `logs:` section of `server.yaml` on the Runner's machine.

- A (built, recommended): every level set from the console or by an agent has an end, at most 7 days, and is kept in the service's memory. The
  `logs:` section of the settings file is the only lasting level. Nothing set while debugging is forgotten and left on, and nothing new is stored.
- B: a level set without an end lasts. It is a setting a person chooses, so it would live in the console's configuration repository (a `logs.yaml`
  in each server's configuration folder, and the console's own), sent to each service and edited on the Logs page. That is a new stored format and
  a change to every service's copy of its configuration folder.

### ERRORDETAILS-P2: the `logs:` section's level decides every logging provider, and the framework's `Logging` settings do not (awaiting the owner)

A Runner's `server.yaml` says `logs: level: warning`. Before, `logs.db` kept `warning` and up while the standard output, and the host's journal of
the container read from it, still wrote `information` and up; `level: debug` kept nothing at debug, because the framework's default stopped those
entries before the log saw them. Now the standard output writes `warning` and up too, a raise to `debug` reaches every provider, and a variable
such as `Logging__LogLevel__Default=Debug` no longer changes the level. The Windows event log keeps its own rule (warnings and errors only).

- A (built, recommended): one level per service, from the `logs:` section and the levels set while it runs, for every provider without a rule of
  its own. A raise works for the standard output and the journal as for the log, and an administrator has one place to look.
- B: the `logs:` section and the run-time levels decide only what `logs.db` keeps; the run-time level also lowers the framework's floor so debug
  entries reach the log. The standard output keeps the framework's settings, and the two can disagree.

## Needs from other subjects

- None.

## Shared areas touched

- `Shared/src/DbDataKit.Connections.*` (failure classification), `DbDataKit.Hosting`, the Runner's run store and API, the Gateway's management API,
  the console's run and server screens.
