# TRUSTZONES-3 (work in progress)

Built so far:
- `apply_plan`, the Store's `deploy` and `contract` declare `ddl` (and `dry-run`); the Store's deploy dry run is the Runner's dry run (the `dry_run` input is gone).
- The Runner gives an approved DDL run the digest of the approved statements (`dbdatakit.approved_statements`); `RunnerJob.RequireApprovedStatements` fails the run when the statements it would run differ.
- The console's deploy runs (`/api/deploys/{id}/runs` with `statements`, `.../contract` with `statements`) start through the relayed `task run` (`DdlApproval.StartAsync`); `dryRun` runs a dry run.
- The Store deploy panel sends the dry run's `statementText` as the statements it approves.

Not yet run: the suites. Docs to write: docs/agent-tools.md, DbDataRunner/README.md, docs/publishing.md (runs of a deployed build), release notes.
