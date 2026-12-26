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

### ERRORDETAILS-P1: where a lasting log level is kept (awaiting the owner)

The Runner group `eu` runs on three machines. Its logger `DbDataRunner.Engine` writes `orders is paused: 3 change(s) of sales do not start it.`
at `information` for each change of a paused task's model, and Omar wants only its warnings, for good. On the Logs page he sets `warning` for that
logger, and he must choose how long: 1 minute to 7 days. After that time, or when a Runner of the group restarts (an upgrade, a crash), that Runner
writes the logger at the `logs:` section's level again. `docs/architecture.md`, "One source of configuration", says every setting a person chooses
is authored, versioned and backed up in the console's configuration repository, and that the Gateway, the Runner and the ODBC proxy keep a local
copy of their configuration folder, `servers/<instance id>/`; the Workspace keeps a copy of its folder too (`workspace.yaml`,
`Shared/src/DbDataKit.Web/WorkspaceConfig.cs`).

- A (as built): the levels set while a service runs are kept in its memory, and each has an end, at most 7 days. The only lasting level is the
  `logs:` section of the settings file on each machine (`server.yaml`, or `settings.yaml` for the console). To keep `warning`, Omar edits
  `server.yaml` on each of the three machines and restarts each Runner. The section is not versioned and is not in the console's backup, and the
  Logs page shows it but cannot change it. The Gateway's `server.yaml` is already in its folder in the console's repository and is edited on its
  Server settings screen, but the Gateway reads `logs:` only when it starts.
- B (recommended): the levels set while a service runs stay as built. The `logs:` section (`level` and `keep_days`) moves into each server's
  configuration folder in the console's repository: `servers/<instance id>/runner.yaml`, the Runner group's folder; `workspace.yaml` for the
  Workspace; the Gateway's `server.yaml`, already a file of its folder; a new `proxy.yaml` for the ODBC proxy; and a `logs.yml` at the root of the
  repository for the console itself. Omar sets the lasting level on the Logs page; the console commits it as his change and sends the folder, and
  each Runner of `eu` writes at the new level when its copy arrives, without a restart. For that, each service reads the section again when a
  new copy of its configuration folder arrives; currently the level of the settings file is set only when the service starts (`LogLevels.Start`,
  `Shared/src/DbDataKit.Logs/LogLevels.cs`). The ODBC proxy currently copies only `servers/<instance id>/sources/` (`docs/architecture.md`); under
  B its copy widens to the root of its folder, so that `proxy.yaml` arrives too. The section's change is versioned and in the console's
  backup. B settles `logs:` for CONFIG's open design "Bootstrap and per-machine values" (`planning/CONFIG.md`): it moves into the central
  repository, one section for each server's folder. How B is versioned: `proxy.yaml` and `logs.yml` are new formats, each with its entry in
  `docs/formats.json` and its row in `docs/ui-editors.md`, with the Logs page as their editor; `runner.yaml` (`runner/N`) and `workspace.yaml`
  (`workspace/1`) gain the section in place while their formats are open. A `logs:` section left in a Runner's, the Workspace's or the ODBC proxy's
  `server.yaml`, or in the console's `settings.yaml`, stops the start with a message that names the file and the file the section moved to, and a
  test says so. Until its first copy of the folder arrives, a service writes at `information` and keeps 14 days.
- C: a level set without an end is kept in the service's state database beside its other records. It needs no file, but a state table would
  hold configuration, which `docs/architecture.md` rules out (`scripts/check_state_tables.py` names every table's kind), and the level would
  not be in the console's backup.

Recommendation: B. It follows the rule that every setting a person chooses lives in the console's repository, it uses the configuration folders
each server already copies, and it gives a Runner group one place for its level in place of one file per machine.
B costs three things. Each service reads `logs:` again whenever its folder arrives. Two new formats are added, `proxy.yaml` and `logs.yml`. A
`logs:` section already in a settings file on a machine stops that service's start until an administrator moves it into the repository. CONFIG's
"Bootstrap and per-machine values" also allows a value that stays on each machine and is recorded centrally; that option is not offered here,
because a log level has no reason to differ between the machines of one group. B is not built until the owner answers.

### ERRORDETAILS-P2: the `logs:` section's level decides every logging provider, and the framework's `Logging` settings do not (awaiting the owner)

A Runner's `server.yaml` says `logs: level: warning`. Before, `logs.db` kept `warning` and up, while the error stream, which the container
platform keeps as the service container's log, got `information` and up of the Runner's own loggers and `warning` and up of the rest, whatever the
section said. `level: debug` kept nothing at debug, because the framework's default stopped those entries before the log saw them. The parts the
Runner makes before its web host (its outbound list, its connections' checks, its hosted connections, its data-change notices) wrote straight to
the error stream and never to `logs.db`. The console, the ODBC proxy, the Workspace and the Gateway each had a rule of their own.

- A (built, recommended): one level per service, from the `logs:` section and the levels set while it runs, for every provider: `logs.db`, the
  error stream and the Windows event log, which keeps warnings and errors only. Every service writes one line for each entry to its error stream
  with the same provider, which has no level of its own, and every logger goes through the service's logger factory: the parts made before the
  web host write through it once it is made, and a listener with a web host of its own (the Gateway's modules and its join callback listener,
  the views module's listener, the Runner's task socket, the ODBC proxy's Flight listener) forwards to it. Omar raises `DbDataRunner.Engine` to `debug` for 10 minutes: the debug entries reach `logs.db` and the error stream alike, and
  10 minutes later neither gets them. A variable such as `Logging__LogLevel__Default=Debug`, or one for a single provider such as
  `Logging__Console__LogLevel__Default=Debug`, no longer changes what a service writes. A's cost: while a raise of the whole service to `debug`
  lasts, the debug entries also fill the container platform's log.
- B: the `logs:` section and the run-time levels decide only what `logs.db` keeps; the error stream follows the framework's `Logging` settings,
  so the two can differ.

A level of its own for the error stream (`logs: stderr_level: information`) is set aside: an administrator would have two levels to check, and a
raise on the Logs page would have to say which of the two it changes.

Recommendation: A. The administrator's level decides every place an entry goes, a raise on the Logs page reaches the container's log as well as
`logs.db`, and every service takes the same path. Under B a raise would reach `logs.db` only, and the container's log would follow variables
nobody sees on a screen.

## Needs from other subjects

- None.

## Shared areas touched

- `Shared/src/DbDataKit.Connections.*` (failure classification), `DbDataKit.Hosting`, the Runner's run store and API, the Gateway's management API,
  the console's run and server screens.
