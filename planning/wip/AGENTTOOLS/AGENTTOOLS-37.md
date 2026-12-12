# AGENTTOOLS-37: approving the Gateway's mcp steps through the console

## Built so far

- The console's token to a server carries `signed_in: true` when the person made the call themselves at a console screen
  (`ConsoleTokenRequest.SignedIn`, `ValidatedToken.SignedIn`, `ValidatedToken.SignedInClaim`). Only the relay of a session's own request
  sets it (`ConsoleRelay.AtScreen`: no token sign-in claim, no management token header).
- The Gateway takes a management token as a signed-in person only when a console signed it, it names a person and it says `signed_in`
  (`GatewayMcpManagement.SignedIn`, used by `PersonOf`).
- Tests: `ConsoleTokenTests` (claim), `McpApprovalTests` (Gateway rule), `AgentStepApprovedThroughConsoleTests` (console servers suite).
- The Approvals page already lists and answers the Gateway's mcp steps (AG33); no page change needed.

## Not yet

- docs: serving-layer.md, cloud-dev.md, ui-editors.md row, DbDataKit.Web README claim list.
- builds and test runs.

## Defaults taken

- D1: how the Gateway knows a person answered at the console: a signed claim `signed_in` in the console's token, set by the relay only.
  Example: Ana clicks Approve on the Approvals page; the relay's token says `signed_in: true` and the Gateway runs the step. Her outside agent
  calling `user_list` through the console's /mcp gets a token for Ana without the claim, so if it ever reached the approval route the Gateway
  would refuse it. Alternative: read the absence of the MCP client and model provider headers (unsigned, and absence proves nothing).
