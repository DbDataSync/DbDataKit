# AGENTTOOLS-5: work in progress

Branch `backup/agenttools-5`, from `origin/next` with `origin/work/agenttools` (AGENTTOOLS-4 and AGENTTOOLS-7's first slice) merged.

## Built so far

- nothing yet: reading the Gateway's `mcp` module, `OperationMcp`, the console's inbox.

## Plan

- `POST /mcp` on the console: `OperationMcp` over the console's operations, signed in with a client's bearer token only.
- A change answers at once that it waits for the person (an approval request in the Agents inbox); the person's answer runs it once.
- `approval status` as a console operation so the agent can read the outcome.
- The console's pipeline registered before `AddSessionAuth` with `AgentDataRuleStage` and the policy's prompting.
- The HTTP transport shared with the Gateway's module (`McpHttp` in `DbDataKit.Web`).

## Questions and defaults

(written as they come up)
