# RUNNER-14 (work in progress)

## Built so far

- `TaskCapabilities.DryRun` (`dry-run`), `PackageTask.SupportsDryRun`; the scheduler refuses a dry run of an undeclared task
  (`DryRunNotSupportedException`), the API answers 400 and audits, the command line exits 1 and audits; the `ddl` approval is skipped only for a
  dry run of a task that declares `dry-run`.
- Declarations: `Preflight.Declare` (Build and Sync preflight), `QualityCheckTask.Declare` (Build check), Build views and operations.
- Tests: TriggerTests (scheduler), DryRunDeclarationTests, DdlRunApprovalTests, DryRunAndSandboxTests, Build and Sync package tests.
- Docs: Runner README "Dry runs", integrations section 8, Build operations, Sync README, release note.

## Not built yet

- Full suites on SQL Server and PostgreSQL still running; repository checks.

## Defaults taken

- RUNNER-P1 (capability label, 400) and RUNNER-P2 (authors may declare by hand), written as proposals in the subject file.
