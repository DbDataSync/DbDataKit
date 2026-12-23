# DbDataKit.Failures

A failure's detail, for the administrator who investigates it. `FailureDetail.From(exception, where)` makes it from any exception: the
type, message and stack of the exception and of each inner exception, and for a database the engine's own message and code, every text passed
through the process's redactor (`Redactor.Process`), with a new id. A caller gets only `Words` and `Id` (`detail.Answer`:
`The statement was not accepted by the server. [db 42703] (failure 7f3a...)`); a driver's failure gets the classified words of
`DbDataKit.Connections`, any other failure `The service could not complete the request.`

`FailureDetailStore` keeps the newest failures of a process in memory, by id. The hosting library (`DbDataKit.Hosting`) makes and keeps the
detail of every request that ends in an exception and writes a log line with the same id. The rule it serves is in `docs/error-handling.md`.
