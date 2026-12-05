# AGENTTOOLS-36 (work in progress)

## Built so far

- `OperationFailedException.Diagnostics` (`OperationDiagnostic`: message, code, severity, file, line, column, fix) beside `Code`;
  `OperationError.Answer()` is the one JSON body of a failure (`{error, code?, diagnostics?}`) and `OperationError.Text` the text (message, then a line per
  diagnostic); `OperationFailedException.FromAnswer` reads a body back (the console's relay, the Gateway's operations over its management API).
- Adapters: web endpoints and `OperationActions` answer the body (422 for diagnostics with no reason), MCP / verbs / agent tools / the inbox's approved step
  give the text.
- `connection write` with errors fails with the diagnostics; `ConnectionWritten` lost `saved`. The Gateway's `data-source write` (and the publishing
  operations, same helper) fail with the validator's diagnostics.

## Not built yet

- tests, docs, release notes.
