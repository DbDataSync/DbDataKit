# ERRORDETAILS-12: one code path for every error (work in progress)

Built so far:
- `FailureLog` (Shared/src/DbDataKit.Failures): Fail, Received, Detail; one entry shape (event 5000 "Failure", template, fields).
- Edges wired: request middleware, Flight SQL serving, Gateway driver path (LoggingFailureSink and IFailureSink removed), ODBC proxy Flight,
  console relay, Runner task start / task host / kept run failures, Workspace builds.
- `scripts/check_failure_edges.py` with `scripts/failure_edges.txt`.

Not yet: classify the inner catches the check finds, tests, docs, subject row.

Choices:
- The in-memory store stays; `FailureLog.Fail` keeps into the `IFailureDetails` an edge gives it.
- Owner narrowed the task (2026-12-24): exceptions only, handled at edges; inner catches only recover, retry or add context.
