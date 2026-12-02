# AGENTTOOLS-17: the agent data rules as a list (work in progress)

## Built so far

- nothing yet: audited the row against the code on `next` (`AgentPolicy`, `AgentDataRules`, `PolicyEditing`, `McpClientsController`, `policyForm.ts`).

## Defaults taken (proposals until the owner answers)

- The tenant-only switch (`data-rules: cloud-providers: fallback: refuse`) lives under `cloud-providers:`, which is now refused. Default: it moves to a
  top-level key `fallback: { cloud: refuse }`. Example: an administrator ticks "Tenant only" on the Agents page; the file gets `fallback: { cloud: refuse }`,
  and a file still saying `data-rules: { cloud-providers: { fallback: refuse } }` is refused with a message that names the new key.

## Open questions

- none yet
