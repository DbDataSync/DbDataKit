# AGENTTOOLS-9: the rest of the Runner's and the Gateway's operations (drafting worker's handover)

Branch `backup/draft-agenttools-2`.

## Built on this branch (compiles; no test yet)

- **The Runner's slot bindings** (`Shared/src/DbDataKit.Runner.Api/RunnerOperations.cs`): `binding set` (slots, expected revision, the scopes a
  refused bind named to confirm, a note) and `binding remove`, over the publishing API's `PUT|DELETE bindings/...` as the person
  (`RunnerOperationCallers.Publishing`), needing `admin`.
- **The Runner's settings**: `setting show` (`viewer`) and `setting set` (`require_signatures` or `require_trial_run`, `admin`, asks every time),
  over `RunnerPublishing.SetRequireSignatures|SetRequireTrialRun`.
- **The Gateway's data source test**: `data-source test` in `GatewayAdminOperations` (`POST data-sources/<name>/test` as the person).

## Left

- Tests: the Runner's golden (`DbDataRunner/tests/DbDataRunner.Tests/golden/mcp-tools.txt`) and the Gateway's
  (`DbDataGateway/tests/DbDataGateway.Tests/Hosting/Golden/mcp-tools.txt`) need the new lines; operation tests for each; the row's MCP test
  (publish an app and a semantic model to a Gateway and bind a slot on a Runner through the console's `/mcp`, each waiting in the inbox).
- The Runner: the posture choices (`GET|PUT posture-choices`: list, choose, revoke; the route's checks of the scope move into a method both
  call), labels (`RunnerGroupApi`, `instances/{id}/labels`), lineage (`RunnerLineageApi`).
- The Gateway: apps, views, semantic models, access (`access explain`, the mask key), lineage, a data source's schema and adopt.
- Then the screens and command lines on the operations, the role checks inside `RunnerPublishApi`'s shared caller and `GatewayDataSources` removed,
  and `RunnerOperationCallers` / `GatewayDataSourceCall` replaced by direct calls.
- Docs: `docs/agent-tools.md`, "The Runner's tools" and "The Gateway's tools".

## Defaults taken

1. **`binding set` and `setting set` go through the publishing API with the person's delegate**, as `package publish` does, so the API's own
   owner rules still apply (a publishing client binds only its own packages). Removing those checks is the row's later step.
2. **`setting set` asks every time.** Example: an agent turns `require_signatures` off; the step waits in the person's inbox even when the
   install's policy would let a change of definitions run. Recommendation: as built: it loosens what may run.
