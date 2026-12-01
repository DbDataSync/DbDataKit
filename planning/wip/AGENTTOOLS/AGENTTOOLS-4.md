# AGENTTOOLS-4: MCP clients as model provider definitions of an external kind (work in progress)

## Built so far

- nothing yet: the design below is being built.

## Design being built

- A registration is a row of the console's `agents` state module (`mcp_client`): name, owner (the person who registered it), description.
  A token is issued for a client and signs in as its owner; `agent_token` gets the client's id.
- Sign-in: `Authorization: Bearer ddka_...` gives the person with the client's name as a claim; an operation's caller is then
  `OperationConnection.McpClient` with `Via` = the client's name, so the agent data rules under `mcp-clients:` hold for it.
- Adapter: the old outside-agent token (`POST /api/agents/tokens`, Basic credentials to `/api/agents/outside/`) is a token of the person's
  client named as the token is; the old tests stay unchanged.

## Defaults taken (each becomes a proposed decision)

- (filled in as they are taken)

## Open questions

- (none yet)
