# AGENTTOOLS-10: the rest of an end user's app's calls on the Gateway, as operations (draft)

Drafted on `backup/draft-agents` by a drafting worker: compiled, a few test classes run. Not ready.

## Built

- `GatewayOperations` (`DbDataGateway/src/DbDataGateway.Server/Serving/GatewayOperations.cs`) gains ten operations, in `All` and in the
  `mcp` module's list (`McpTools.Offered` in `GatewayMcp.cs`, with the inbox's sentence for the two that change something):
  `semantic-model explain` (viewer; reads definitions), `semantic-model members` (viewer; reads data), `entity-row show` (one row by key,
  `as_of` optional), `entity-row history`, `entity-draft list`, `entity-draft show`, `entity-draft discard` (author; writes data, deletes),
  `entity-draft submit` (author; writes data), `change-request list`, `change-request show`. Each output has a closed schema written by
  hand; `change-request show` gives the proposed changes in the one form `RowJson.Change` writes.
- `GroupStoreApi`: role-free paths beside the routes' (`ReadRowAsync`, `ReadDraftsAsync`, `ReadDraftAsync`, `RemoveDraftAsync`,
  `ProposeDraftAsync`, `ListRequests`, `ReadRequest`); the routes call them after their own role check, unchanged in what they answer
  (the list of change requests puts `can_decide` after `decision_needs` in its JSON).
- Golden: `DbDataGateway/tests/DbDataGateway.Tests/Hosting/Golden/mcp-tools.txt` regenerated (ten lines added).
  `GatewayCommandSurfaceTests` lists the new operations that read data.
- `AgentReadsOnGatewayTests` (console's servers suite): the new tools are offered on the console's `/mcp`; `entity_row_show` and
  `change_request_show` run on the Gateway as the person and answer in the Gateway's words (no model is published, so both are refused
  there).
- Docs: `docs/serving-layer.md` (the module's table), `docs/agent-tools.md` ("The Gateway's tools" and which tools the data rules act
  on), an entry in `docs/release-notes-pending.md`.

Run: `GatewayCommandSurfaceTests` and `GatewayOperationsTests` (10 passed), `AgentReadsOnGatewayTests` (1 passed).

## Left

- `scripts/dev-mcp-tools.json` holds the checksums of the goldens, so `check_dev_mcp_tools.py` fails until it is written again from a running
  development instance (`scripts/dev-instance.sh start`, then `python3 -I scripts/dev-mcp.py --write-tools`).
- The "Done when" in full: `AgentReadsOnGatewayTests` reads one row and a change request **through the person's row and column rules**.
  That needs an entity model published to the Gateway with its tables on SQL Server or PostgreSQL (testenv), access rules that hide a
  column and filter rows, a change request proposed, and Ana as a person of the Gateway's identity home. Today the test only reaches the
  Gateway and reads its refusal. Look at `StoreAccessModules.cs` (`DbDataGateway.Tests/Serving`), which drives the module's
  `entity_row_list` through row and column rules: an `McpEntityModule`-like rig for `entity_row_show` would cover the rules on the
  Gateway's side.
- `semantic-model explain` and `members` are not run against a model by any test (the module's semantic tests are a place to add it).
- The store module's routes and `GroupAppData` still call the role-checking paths, not the operations (the routes moving onto operations
  is AGENTTOOLS-9's "One check").
- `docs/ui-editors.md`: no new format, so no row.

## Defaults taken

1. **An agent never decides a change request**: approve and reject are not operations. The store's own code refuses an agent's decision
   (`An agent cannot decide a change request.`), and a person decides on the console's Approvals page. Example: Ana's agent lists the
   pending requests with `change_request_list_on_edge_gateway` and cannot approve one. Options: (a) as built; (b) an operation `change-request
   decide` that an agent's call is always refused, so the screens can move onto it later.
2. **`change-request list` does not say whether the caller may decide** (`can_decide` is left out of the operation): it would be a role
   check in the handler, which the operations' audit refuses. It gives `decision_needs` ("an administrator", "an author or an
   administrator"). The store module's route still answers `can_decide`. Recommendation: a result stage, or a need of the kind "may decide",
   when roles become permissions.
3. **Traits**: `explain` reads definitions only (it plans, runs nothing), `members` reads data (the values of an attribute), `entity-draft
   show` and `change-request show` read data (they carry row values), the two lists read definitions only. Example: with
   `match: { model-provider: outside-agents }`, `actions: { reads-data: refuse }`, `change_request_list_on_edge_gateway` runs and
   `change_request_show_on_edge_gateway` is refused.
4. **`entity-draft discard` carries `deletes`** besides `writes-data`, so it asks every time as a delete does.
5. **`semantic-model members` caps `limit` at 100 when left out**, up to the engine's 10,000.
