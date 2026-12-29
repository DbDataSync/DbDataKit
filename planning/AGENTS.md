# AGENTS: agents as something people author, test and run

## Goal

An agent is authored and checked like any other project: its definition (`agent/1`), skills and policy, the model provider it uses, scripted test
conversations in its editor, and evaluation runs before it is promoted. It runs in the console's chat, in the Gateway for end users, and unattended
inside an integration. What an agent can do once it runs (the operations it calls, the MCP endpoints, its data rules) is AGENTTOOLS'.

## What exists today

- The agent runtime and providers (`DbDataKit.Agents`), `agent/1`, `skill`, `agent-policy/1`, limits and cost, context assembly, the console's chat
  over agents whose tools only read (`docs/agents/`).
- The Workspace's `agent` project kind: its check, scripted test conversations run with no model, and the preview of which agents a knowledge
  file reaches (`docs/agent-tools.md`, "Agent projects"). It publishes nothing: no production server registers the agent definition kinds
  (`AgentDefinitions.Register`).
- Unattended agents on a Runner (`docs/agent-tools.md`, "Unattended agents on a Runner"): agents and skills are definitions a package depends on,
  an agent's model slot is bound per channel on the Runner, the Runner opens the model and records each turn, and the runtime
  (`DbDataKit.Agents.Runner`) runs in the task's process through the run service `IRunAgents` of `DbDataKit.Jobs.Api`. That service is versioned with
  the rest of the job contract at SANDBOX-18. Evaluation sets run as the task `evaluate` of the Runner's built-in package `dbdatakit-agents`, and the
  console's promotion of an agent between Runner groups reads the score ("Evaluation on a Runner").

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| AGENTS-2 | The chat over a real model, providers and usage per channel, fallback lists (the view-drafting tools are the Gateway's operations the console already relays; the unused `ViewDraftTools` is deleted) | none | M | a recorded provider conversation in the console's chat shows usage and falls back to the second connection when the first fails |
| AGENTS-4 | Front-end agents in the Gateway's `mcp` module acting as the signed-in person, with the Gateway's operations (`GatewayOperations`) and the agent data rules as their tools; an app's assistant panel; a published agent as one MCP tool; how outside agents reach it is AGENTTOOLS' open design "MCP connections: how outside agents get in, and what they are offered" (a connection bound to an agent's definition, `ask_<agent>` with the connection's before and after instructions) | KNOWLEDGE-2 | L | an MCP client calls a published agent through the module as a person and gets only what that person may read; Playwright of the assistant panel |

## Proposed decisions

### AGENTS-P1: An agent reaches a Runner through the publish API, with no screen yet

Awaiting the owner.

Scenario: Ana has the agent `triage` in a Workspace agent project and wants the nightly integration `tickets` to call it in `prod`. Today she
publishes the agent to the Runner with `PUT /api/v1/definitions/agent/triage` (an agent version is its `agent.yml` and the files of its folder),
binds its model with `PUT /api/v1/bindings/prod/agent/triage`, and starts an evaluation with `POST /api/v1/agents/triage/evaluate`. The console relays
each call for a person with the role, and its promotion between Runner groups checks the score. No screen does any of it: the Workspace's agent
project publishes nothing, the Runner's Packages page lists packages only, and no page shows an agent's evaluations on a Runner.
`docs/ui-editors.md` has the row with the state `none`.

Options:
- A. Keep the API only until the Workspace publishes agent projects. A person who needs it now uses the API through the console.
- B. Add the screens: the agent project's Publish (each agent and skill as a definition, the project's `knowledge/` under `project/`), the agent's
  model binding and an Evaluate button with the scores on the Runner's Packages page, and the evaluation minimum shown on the promotion.

Recommendation: B, in the subject that owns the agent project's publish. The API, the relay rows, the built-in package and the gate are built, so
the screens only call them.

### AGENTS-P2: What a promotion of an agent checks

Awaiting the owner.

Scenario: `triage` version 3 is active in `test` on the Runner group `runner-test`, and the console's agent policy sets the minimum `0.80` for
`triage` in `prod`. Ana promotes it to `prod` on `runner-prod`. The console reads `runner-test`'s latest evaluation of version 3 in `test`
(`GET /api/v1/agents/triage/evaluations?channel=test&version=3`). It scored `0.50`, so the promotion is refused before any file is sent:
`triage version 3 of test on runner-test cannot be promoted to prod: its last evaluation scored 0.50 (1 of 2 cases passed), below the minimum of
0.80 set for prod.` A version never evaluated in `test` is refused the same way. With no minimum for `prod`, nothing is read.

Built as recommended: the score of the version as the source channel evaluated it (on the model `test` binds), against the minimum of the target
channel; the minimum lives in the console's `agent-policy.yml`.

Options:
- A. As built: the source channel's evaluation, before the move.
- B. Evaluate on the target group after the version is staged there and activate only when it reaches the minimum, so the score is of the model
  `prod` binds. It costs a run on the production model for each promotion and needs a staged agent that a run can be given.

Recommendation: A. A promotion moves the version that was tested, and B can be added as a second check later without changing A.

## Shared areas touched

- `DbDataKit.Agents`, the agent project kind and its editor, the console's chat, the Gateway's `mcp` module, `docs/agents/`.
