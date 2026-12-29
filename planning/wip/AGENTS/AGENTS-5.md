# AGENTS-5 (and AGENTS-3 on the same branch): work in progress

## Plan

- The Runner takes the definition kinds `agent` and `skill` (AgentDefinitions) and binds an agent's `model:<slot>` per channel.
- A package depends on `agent:<name>`; at a run's start the Runner gives the run the active versions of the agents it depends on (and their skills and subagents).
- Protocol (additive): ReadDefinition (a definition the run was given), OpenConnection with the API `model/1` for slot `agent:<name>`, ModelChat on that handle, RecordEvaluation (the built-in package only).
- The Runner's connector runtime opens the model: the agent's binding, a connection copy of kind `model-provider`, the key resolved on the Runner, the outbound list checked; each model call is a turn record of the agents module.
- `DbDataKit.Agents.Runner`: the agent in a job (`RunnerAgent`), the hosted chat client, and the built-in package `dbdatakit-agents` with the task `evaluate`.
- The console refuses a promotion of an agent below its minimum, naming the score it reads from the source Runner.

## Built so far

Nothing yet.

## Open questions

## Choices made
