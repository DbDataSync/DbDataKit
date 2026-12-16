# CTRHOST-24: an upgrade moves the state container to the release's PostgreSQL image of the same major version

## Built so far

- `HostUpgrade.StateMoveAsync` reads `PG_MAJOR` of both images (`ServiceImage.Env`); same major: after the way back the settings' `state.image` is
  rewritten and the state container started again on it (same volume); a rollback starts it on the old image first, then restores. Another major or
  no `PG_MAJOR`: the state container stays, and the result says why (`HostUpgradeResult.StateKept`), printed by the CLI and shown by the console
  under the upgrade's outcome.
- Docs, release notes, the record's `before.state`/`after.state`.

## Choices made

- Written into docs/host-service.md, "The state container's image".
