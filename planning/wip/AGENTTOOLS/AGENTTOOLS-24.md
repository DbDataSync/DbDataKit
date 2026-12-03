# AGENTTOOLS-24: one place to make an MCP client's token

## Built so far

- Nothing yet: removing the form "Connect an outside agent" from the Approvals tab, showing the endpoint and the Authorization line on the
  MCP clients tab.

## Defaults taken

- The API routes behind the old form, `GET /api/agents/tokens` and `POST /api/agents/tokens`, stay; only the form goes. Example: a script that
  posts `{"name": "claude-desktop", "connection": "outside-agents"}` to `/api/agents/tokens` still gets a token of that client.

## Open questions

- none yet
