# AGENTTOOLS-18 (work in progress)

## Built

- `Operation.Role` removed; `OperationTests`, `RelayedOperationTests`, `WorkspaceCommandSurfaceTests`, `GatewayCommandSurfaceTests` read `Needs`.
- `WorkspaceApiOptions.HostRunsOperations` and the routes behind it removed from `WorkspaceApi`; `WorkspaceApiTests` (and its partial
  `WorkspaceFilesApiTests`) map `WorkspaceScreenRoutes` over `WorkspaceOperations` beside `WorkspaceApi`, on a SQLite workspace store.

## Not built yet

- Runs of the Operations, Workspace and Gateway suites; planning resolved.

## Defaults

- A refusal the operations do not classify answers 422 where `WorkspaceApi` answered 400, 413 or 415 (a workspace name not valid or taken,
  a file too large, not text). Example: Ada saves a 2 MiB file in the editor; the Workspace answers 422 with "A file is at most 1048576 bytes."
  where it answered 413. The tests now read 422 and the sentence. (Behaviour of AGENTTOOLS-17's routes; the screens read the sentence, not the status.)
