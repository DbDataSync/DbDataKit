# AGENTS: agents as something people author, test and run

## Goal

An agent is authored and checked like any other project: its definition (`agent/1`), skills and policy, the model provider it uses, scripted test
conversations in its editor, and evaluation runs before it is promoted. It runs in the console's chat, in the Gateway for end users, and unattended
inside an integration. What an agent can do once it runs (the operations it calls, the MCP endpoints, its data rules) is AGENTTOOLS'.

## What exists today

- The agent runtime and providers (`DbDataKit.Agents`), `agent/1`, `skill`, `agent-policy/1`, limits and cost, context assembly, the console's chat
  over agents whose tools only read (`docs/agents/`).
- The Workspace's `agent` project kind: its check, scripted test conversations run with no model, and the preview of which agents a knowledge
  file reaches (`docs/agent-tools.md`, "Agent projects"). It publishes nothing: the Workspace has no publish
  for agents (AGENTS-6).
- Unattended agents on a Runner (`docs/agent-tools.md`, "Unattended agents on a Runner"): agents and skills are definitions a package depends on,
  an agent's model slot is bound per channel on the Runner, the Runner opens the model and records each turn, and the runtime
  (`DbDataKit.Agents.Runner`) runs in the task's process through the run service `IRunAgents` of `DbDataKit.Jobs.Api`. That service is versioned with
  the rest of the job contract at SANDBOX-18. Evaluation sets run as the task `evaluate` of the Runner's built-in package `dbdatakit-agents`, and the
  console's promotion of an agent between Runner groups reads the score and warns below the minimum until the person confirms ("Evaluation on a
  Runner"). The API does all of it; the only screen for any of it is the Channels screen, which shows the warning (AGENTS-6).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| AGENTS-2 | The chat over a real model, providers and usage per channel, fallback lists (the view-drafting tools are the Gateway's operations the console already relays; the unused `ViewDraftTools` is deleted) | none | M | a recorded provider conversation in the console's chat shows usage and falls back to the second connection when the first fails |
| AGENTS-6 | The agent project's Publish to a Runner (each agent and skill as a definition, knowledge under project/), the model binding, Evaluate and the scores on the Runner's Packages page, the minimum shown on a promotion, a screen that sets the minimum of a Runner channel. Why not now: a new feature to place in the order | none | M | vitest and Playwright: publish an agent from a project, bind its model, run Evaluate and read the score, set a Runner channel's minimum on the screen, and see a promotion below it warn |
| AGENTS-4 | Front-end agents in the Gateway's `mcp` module acting as the signed-in person, with the Gateway's operations (`GatewayOperations`) and the agent data rules as their tools; an app's assistant panel; a published agent as one MCP tool; how outside agents reach it is AGENTTOOLS' open design "MCP connections: how outside agents get in, and what they are offered" (a connection bound to an agent's definition, `ask_<agent>` with the connection's before and after instructions) | none | L | an MCP client calls a published agent through the module as a person and gets only what that person may read; Playwright of the assistant panel |

## Shared areas touched

- `DbDataKit.Agents`, the agent project kind and its editor, the console's chat, the Gateway's `mcp` module, `docs/agents/`.
