# CONFIG-4, work in progress

## Built so far

- `GroupConfigFile` (Shared/src/DbDataKit.Web): one strict settings file of a group's copy of the console's configuration (`schema:` line, known keys,
  flags and lists), written with an author and recorded in the copy (`LocalConfigCopy.CommitChanges`), so the console commits it at its next pass.
- The Runner's part of the central configuration now includes `runner.yaml` (format `runner/1`): `channels`, `outbound`, `require_signatures`,
  `require_trial_run`. The Runner reads them from its copy, never from state. The old state rows are logged and removed at start.
- `DBDATAKIT_RUNNER_CHANNELS` and `--channels` stop the start, naming runner.yaml.

## Not built yet (stays in the CONFIG-4 row)

- Bindings and posture out of `definition_binding` / `posture_choice`, the per-binding per-channel unsandboxed permission.
- The Workspace keeping a copy; the Gateway's host names and signature setting; the host's egress lists.

## Choices to write up

- Group stays a bootstrap setting (it decides the state and the instance id): proposal.
- Channels apply at the next start of the Runner (the scheduler fixes them at start).
- Host egress lists: a host API call from the console's container only: proposal.
