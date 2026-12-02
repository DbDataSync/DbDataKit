# AGENTTOOLS-8 (work in progress)

## Built so far

- slice 1: `WorkspaceOperations` (`Shared/src/DbDataKit.Authoring.Server`): `project list|create`, `workspace list|create|abandon|changes|commit|merge|check`,
  `file list|read|write|delete`, `build start|show`, over the same code as the management routes; `WorkspaceManagement.Recorder` records a draft's events
  for both. Every input names its project first (`WorkspaceOperations.ProjectInput`). The Workspace's golden lists them after the commands.

## Not built yet

- slice 2: MapServerOperations on the Workspace
- slice 3: the console's MCP test through /mcp
- slice 4: the build-helper agent on a Workspace build project

## Open questions

## Defaults taken

- D1 (command line): the command line's `project create|add|list` and `workspace list` stay commands on the server's directory, run by the machine's
  operator with the server stopped or running; they do not call the operations. Example: `dbdataworkspace project create orders` makes the project as
  `local:<user>` with no console; an agent's `project_create_on_workspace` runs the operation as the person. The golden lists `project_create`,
  `project_list` and `workspace_list` twice (the command, then the operation).
- D2 (screens): the management routes the console's screens call keep their own role checks, which add the person's roles in the route's project; they
  do not call the operations yet, because the operations check roles on the server only (P35). Moving the routes onto the operations waits for P35.
