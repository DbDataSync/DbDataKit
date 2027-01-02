# RELEASES-38: the Runner's records are keyed by deployment

## Built so far

- `runner_progress`: the tables are dropped and made again with `deployment` in place of `channel` (a clean break with the module's notice).
- `runner`: `task_projection`, `trigger_state` and `task_lineage` the same (a clean break with the module's notice).
- `runs`: `deployment` and `task` columns beside the label `channel`; a task's history is read by package, deployment and task.
- `TaskRef.Deployment` (a named deployment; null is the channel's implicit one) and `TaskDeployments`, which gives the key.

## Not built yet

- The Runner's code moved to the keys (scheduler, triggers, executor, protocol, APIs, CLI), the scheduling owner `package/<key>`.
- The Done-when test; docs; release notes; `scripts/state_tables.txt`.

## Choices

- The key of a channel's implicit deployment is RELEASES-37's `channel:<channel id>`; a named deployment's key is its name.
- A database without the `definitions` module (stand-alone Sync and Build, the simulator) keeps the value it is given.
