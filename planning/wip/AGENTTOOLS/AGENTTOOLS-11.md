# AGENTTOOLS-11 (draft pass, 2026-12-03)

Branch: `backup/draft-console` (one branch for AGENTTOOLS-11, -23 and -7 servers, on the owner's word).

## Built (compiled; `McpClientsTests` run and passing, 8 tests; the web code type-checks with `tsc -b`; `agents.test.ts` run, 26 pass, two of them new for the rule helpers; no Playwright run)

- `POST /api/agents/clients` and `POST /api/agents/tokens` (a new client) require `connection`; the rule that used an install's only external
  model connection when none was named is gone from both controllers. The refusal names the field (`'connection' is required`) and the choices.
- Tests changed: `McpClientsTests` (a new test: with one connection, a registration or token naming none is refused naming the field; the
  token test names its connection), `ConsoleAgentsTests` (the token call names `outside-agents`). Not run.
- Console web: `agents.ts` client API (clients, connections, register, remove, issue token); `policyForm.ts` helpers for the rules
  (`ruleMatch`, `withRuleMatch`, `withRuleReadsData`, `withClientRule`); `AgentsPage.tsx`: tab **MCP clients** (register through a picked
  connection, list with connection, rules and tokens, issue and revoke tokens, remove; an administrator sets the rule
  `match: { agent: outside, model-provider: <connection> }` from the client's card, with the loosening confirmation), the **Agent data rules**
  card on the policy tab (each item of `data-rules:` as a row of its match keys and `reads-data`), the old token form picks a connection.

## Left

- Docs written (agent-tools.md, ui-editors.md rows, release notes) but not checked with the product-docs list in full.

- Playwright story (register a client, set its rule to refuse, see the refusal in its record; registration with no connection refused).
- Run `ConsoleAgentsTests` and the console's vitest

## Defaults taken

- The rule a client's card sets is a rule on its connection for every outside agent (`agent: outside`, `model-provider: <connection>`), since
  rules match a connection, not a client. Example: Ana sets her client `claude-desktop` (through `outside-agents`) to refuse; every client
  registered through `outside-agents` is refused data too. Only administrators see the control (the policy is theirs to save).
- The new screen is a tab "MCP clients" of the Agents page.
