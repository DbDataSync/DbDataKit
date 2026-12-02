# AGENTTOOLS-8 (work in progress)

## Built so far

- slice 1: `WorkspaceOperations` (`Shared/src/DbDataKit.Authoring.Server`): `project list|create`, `workspace list|create|abandon|changes|commit|merge|check`,
  `file list|read|write|delete`, `build start|show`, over the same code as the management routes; `WorkspaceManagement.Recorder` records a draft's events
  for both. Every input names its project first (`WorkspaceOperations.ProjectInput`). The Workspace's golden lists them after the commands.
- slice 2: the Workspace maps them with `MapServerOperations`; `ServerOperationAudit` (`DbDataKit.Web`) writes each call into the management audit
  as the person's (`file.write`, the target, `ok` or the refusal). `WorkspaceOperationsTests`.
- slice 3: `AgentAuthorsOnWorkspaceTests` (`DbDataKit.Server.Servers.Tests`): through the console's `/mcp`, an agent makes a build, a sync and a store
  project, a draft, writes, commits, checks and builds each as the person, each change waiting in the console's inbox; a denied write and a denied
  abandon change nothing. Publishing is not in it: the console's deploy (`POST /api/deploys`) is not an operation yet.

## Not built yet

- publishing a build through `/mcp`: needs the console's deploy as an operation (AGENTTOOLS-7, delivery)
- preview through `/mcp` (an app's built page, a Build draft's compile and sample, a Sync draft's scripts)
- slice 4: the build-helper agent on a Workspace build project

## Open questions

## Defaults taken

- D3 (the server's record, P34): the Workspace records an operation's call as the person's own, as the pipeline records a person's calls: changes,
  refusals and failures, not a read of definitions. A call the console relays for an agent arrives as the person's, so the agent's reads leave no entry
  on the Workspace. Example: Ana's agent reads a file and writes one through `/mcp`; the console's audit has both through her client, and the
  Workspace's management audit has only `file.write` by Ana.
