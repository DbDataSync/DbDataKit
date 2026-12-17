# CONFIG-2: work in progress (paused)

## Built (pushed on backup/config-2, PR #660 open)

- `DbDataKit.Recovery` (Shared): the key catalog (texts match docs/configuration.md, "Keys, key rings and certificates", enforced by a test),
  the report each server answers at `GET /api/v1/recovery`, wired into the Runner, Workspace and Gateway.
- Host API call `config` (`HostConfigReport`), the same report `dbdatakit config show <service>` will print.
- The console's `ConsoleRecovery` and the Restore page (Overview, Bootstrap, Configuration with a detail page per server, Keys and
  certificates, State), its vitest tests and the Playwright story `restore-screens.spec.ts`.
- Docs: configuration.md "The console's restore screens", host-service.md, backup-and-recovery.md, formats.json note, ui-coverage, release notes.

## Left

1. CI on f03abb7c5 fails in two checks: `console / playwright` (`tests/navigation.spec.ts`, line 38: the expected navigation groups do not
   list the new "Restore" entry under Servers; add it to the spec's group list) and `Pull request passed` (it only sums the other).
2. Merge origin/dev (CERTIFICATES-10, #651, has landed). A first try conflicted in GatewayManagementHost.cs, ManagementActivityTests.cs,
   RunnerServer.cs, WorkspaceServer.cs and the Runner and Workspace relay-table tests; it was aborted. Resolve: keep dev's
   `MapManagementCertificate(...)` and certificate routes, keep `MapRecoveryReport`; the Runner and Workspace report the served certificate
   from `management.Current`, the Gateway from `GatewayOwnCertificate`; keep both the recovery NotRelayed line and dev's three certificate lines.
3. Waiting on #656 (CONFIG-5): pass the master key's last rotation into `HostConfigReport.For(..., masterKeyRotated)` in HostProgram,
   align the master and group key texts in `RecoveryKeys` with CONFIG-5's docs, a host test for it; drop the "not reported yet" for it.
4. Waiting on #650 (CONFIG-3): the commit a server's central copy holds (and behind/conflict) on the Configuration screen, from each
   server's copy or `ConsoleConfigDistribution.Statuses()`; a console test; drop the "not reported yet" for it.
5. Then remove the CONFIG-2 row from planning/CONFIG.md (not a rewritten row), rewrite CTRHOST-6's "(CONFIG-2)" to name `HostConfigReport`,
   delete this file, run checks (`--tests`, `--premerge`) and the affected suites, wait for green CI, merge #660.

## Next step

Fix navigation.spec.ts, then item 2.

## Choices (already written into docs/configuration.md)

- The page is one admin-only entry "Restore" under Servers; the console reads each server's report itself as the signed-in administrator
  (not through the relay), and keeps the last answer so a stopped server still shows what it last reported, marked stale.
