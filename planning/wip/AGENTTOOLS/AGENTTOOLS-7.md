# AGENTTOOLS-7: the console's deploys as operations (work in progress)

## Built so far

Nothing yet: reading the deploys' code (`DeploysController`, `ConsoleDeploys`, `ConsoleDeployRuns`) and the screens that call them.

## Plan

- `DeployOperations` in `DbDataKit.Server`: `deploy list|create|handover|binding-test|activate|contract` and
  `deploy-run start|show|newest|answer|warning`, each needing `viewer` on the console (the Runner and the Workspace server decide the rest, as today).
- Outputs closed; the Runner's answers embed `RunnerPackagePublished`, `RunnerTaskStarted` and `RunnerRunShown`.
- A refusal is an `OperationFailedException` whose `Details` carry `steps`, `adopt` and `deploy`.
- The Gateway's deploy kinds and previews stay on the route (AGENTTOOLS-38).

## Choices

(none yet)

## Open questions

(none yet)
