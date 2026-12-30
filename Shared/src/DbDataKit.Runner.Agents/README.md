# DbDataKit.Runner.Agents

The Runner's built-in package `dbdatakit-agents`. Its task `evaluate` runs the evaluation set of the agent its input `agent` names, as the
run's channel serves the agent, on the model the agent's slot is bound to in that channel. Each case's tool calls are answered from its
fixtures, so a run changes nothing. The Runner keeps the result under the run's id, and a promotion of the agent's version reads its score.

The runner ships the package in `builtin/dbdatakit-agents/` beside its program and installs it in a channel the first time an evaluation is asked
there (`POST /api/v1/agents/{name}/evaluate`). How it works: [docs/agent-tools.md](../../../docs/agent-tools.md), "Evaluation on a Runner".
