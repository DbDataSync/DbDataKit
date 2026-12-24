# DbDataKit.Failures

The one path of a failure, used at every edge of every service (`docs/error-handling.md`, "One path for every failure").

`log.Fail(exception, where, store)` (`FailureLog`) gives the failure its id and the words a person sees, keeps its detail in the store it is given,
and writes one entry to the service's log: the event `5000 Failure`, the text `{FailureWhere} failed (failure {FailureId})`, the whole exception,
and the fields `FailureId`, `FailureWhere`, `FailureWords`, `FailureKind`, `FailureCode` and `FailureEngineCode`. It returns the detail, so the
edge answers with `detail.Answer`: `The statement was not accepted by the server. [db 42703] (failure 7f3a...)`. `FailureLog.Received(detail)`
writes the entry for a detail another process made, and `FailureLog.Detail(exception, where)` makes a detail in a process with no log of its own.

The detail (`FailureDetail`) holds the type, message and stack of the exception and of each inner exception, and for a database the engine's own
message and code, every text passed through the process's redactor (`Redactor.Process`). A driver's failure gets the classified words of
`DbDataKit.Connections`, any other failure `The service could not complete the request.` A service keeps its failures by id in its log
(`IFailureDetails`, which `DbDataKit.Logs` implements).

`[FailureEdge("what it guards")]` marks a method as an edge: the only place a `catch` may log or answer a person. The analyzer
`DbDataKit.Failures.Analyzers`, which every project under a `src` folder runs, refuses every other `catch` that neither hands the exception on nor
names its recovery (`docs/error-handling.md`, "Exceptions are handled at the edges").
