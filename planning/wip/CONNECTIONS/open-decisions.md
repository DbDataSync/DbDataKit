# Choices from this run that wait for the owner

**Working notes, not a design.** Nothing here is ready to build. No task or proposal comes from this file until the owner asks for one.

Found by the reviews of the merged pull requests. Each is built as it is on `dev`; none is yet a proposal in its subject file.

1. **IDENTITY (PR #897).** A Gateway reads vault connections only from hand-written files in its own `vaults/`, so the Entra secret cannot be set up from screens alone. Options: the console sends vault connections to Gateways, as to Runners (recommended); or keep the file and document it.
2. **IDENTITY (PR #896).** `identity.home` is in `settings.yaml`, outside the console's configuration repository, against `docs/architecture.md`. Options: keep it as a per-console value; or move it into the repository (recommended).
3. **ACTIONS (PR #886).** An action draft's package lock is never written into the draft, so each build pins what the feed serves. Options: the Workspace writes the lock into the draft, as Sync does (recommended); or keep the pins in the version only.
4. **ACTIONS (PR #886).** A release cannot take an action through two groups at once, since approval needs the version on its source.
5. **ACTIONS (PR #886).** A release activates an action under the approver's name, not the starter's.
6. **`docs/architecture.md` (about lines 65 and 158)** still says the console signs people in through the first Gateway it joined. Only the owner changes that file.
7. **Faults to confirm by test.** A release runs no preflight; an app deploy ignores the channel and publishes to production.
