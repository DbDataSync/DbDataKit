# AGENTTOOLS-3: agent data rules, the first version (work in progress)

## Built so far

- nothing yet: design below.

## Design taken (to check with the owner through proposals)

- The settings live in the install policy (`agent-policy.yml`, `data-rules:`): `channels`, `model-providers`, `mcp-clients`, each name with
  `reads-data: allow|refuse`; a model provider or MCP client may also say it per channel (`reads-data: { prod: refuse }`). The earlier
  `cloud-providers: { reads-data: ... }` is read by an adapter: one rule per cloud model provider.
- The stage (`AgentDataRuleStage`, `DbDataKit.Agents`) answers refuse when any rule that applies refuses; the strictest wins.

## Defaults taken

- An agent call with no `Via`: every rule of its connection kind applies (fail closed). Example: an embedded agent whose host did not name its
  model provider reads in `prod`; the provider `cloud-model` refuses reads; the call is refused.
- A call with no channel: the channel rules and per-channel entries do not apply; the bare provider/client rules do.
- The old `cloud-providers` rule covers cloud model providers only, not MCP clients; its `ask` is read as ask.

## Open questions

- none yet beyond the defaults.
