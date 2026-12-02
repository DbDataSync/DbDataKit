# AGENTTOOLS-19: work in progress

## Built so far

- `model_provider.provider: external` in `connection/2` (loader: no endpoint, sign-in, models, auth_style or embeddings purpose; `locality` required).
- `ModelProviderConnection` reads it (`IsExternal`); `ConsoleModels` lists it, binds and tests no model with it.
- `OperationCaller.ModelConnection`; `AgentDataRuleStage.Applies` matches `model-provider` and `model-location` through it for any agent.
- `agents` state module, migration 6: `mcp_client.connection_name`; earlier clients and their tokens removed.
- `AgentStore`: register, list, create a token through a connection; `RemoveClientsThrough`.
- Console: `McpClientConnections`, sign-in checks the client's connection, removing the connection removes clients, `POST /api/agents/clients` names a connection, `GET /api/agents/clients/connections`, the Agents page's token, an approved step rechecks the client and connection.

## Not built yet

- Tests in Agents, Connections, Operations and the console; web template; docs; formats.json; ui-editors rows; release notes.

## Defaults taken

- D1 Existing client rows are dropped at upgrade, with their tokens. Example: Bob registered `cursor` last week; after the upgrade his
  `cursor` is gone and its token gets 401; he registers it again through `outside-agents`.
- D2 `locality` is required on an external connection. Example: an administrator saves `provider: external` with no `locality`; the save
  is refused naming `model_provider.locality`.
- D3 With no connection named, registration (and the Agents page's token for a new client) uses the only external connection when there is
  exactly one, and is refused naming the choices when there are several.
- D4 A connection whose file is deleted by hand removes its clients at their next call; a file that stops reading (or stops being external)
  refuses its clients' calls and keeps them.
