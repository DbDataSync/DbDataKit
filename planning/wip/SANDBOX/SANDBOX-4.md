# SANDBOX-4: the connector runtime on the Runner (work in progress)

Branch `backup/sandbox-4`, from `origin/next` at 21dceee00.

## Built so far

- The runner protocol `dbdatakit.runner.v1` gains the hosted connection calls (additive): `OpenConnection`, `CloseHandle`, `ReadData`, `FilesList`,
  `FilesOpen`, `FilesWrite`, `FilesMove`, `FilesDelete`, `DatabaseQuery`, `DatabaseExecute`, `DatabaseWrite`, `DatabaseCatalog`, `HttpSend`, `HttpPage`.
  A refused or failed call carries its classified failure in the trailer `x-dbdatakit-connection-failure`.
- The kit: a slot typed `IFilesConnection`, `IDatabaseConnection` or `IHttpConnection` opens as a hosted connection (`Hosted/HostedConnections.cs`);
  a file and a query's result are data handles; a file read on one connection and written to another unread is copied by the runner.
- The protocol host: `IConnectorRuntime` (what opens a slot), the run's handle table (`HostedHandles`, limits per run, closed when the run ends).

## Not built yet

(kept up to date as slices land)

## Open questions

## Defaults taken
