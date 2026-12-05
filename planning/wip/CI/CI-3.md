# CI-3: the flake list and the CI docs (work in progress)

Branch `backup/draft-ci`.

## Built

- The list checked against the last month: every workflow run rerun since 2026-11-05 (60 runs, the failed jobs of their earlier attempts and
  their logs) and every retry report (`python3 -I scripts/promotion.py retried --days 31`; the reports reach back to 2026-12-02). 24 entries
  added to `docs/ci-flakes.md` for flakes it did not name. Failures that are not flakes were left out: tests that failed twice in their job
  (`ModuleReferenceRulesTests`, broken on a branch), a merge conflict of **Merge main into next**, and tests deleted since (the console's
  `EmbeddedRunnerTests`, Build's `BuildServerTests`, Store's `StoreDataChangedTests`, two steps of Sync's `golden-path.spec.ts`).
- One of them is fixed here (CI-17's work): `ServerStartupTests.A_listen_setting_that_is_a_list...` of the console, the Runner and the Workspace
  named two ports found by binding port 0 and letting them go; it now takes them from `TestPorts.Free()` and starts again on new ports when the
  ports step finds one taken. The three classes pass on Linux.
- The weekly report: `scripts/promotion.py report` (the promotion run's summary) marks each retried test by whether the flake list names it and
  lists the list's entries without a merged fix (`scripts/tests/test_promotion.py`, 3 new tests).
- The docs: `docs/ci-lessons.md`, "The workflows" (every workflow by tier, when it starts, what it does), kept complete by
  `scripts/check_workflow_list.py` (3 tests); `docs/agent-workflow.md`, "What CI runs for a branch"; `docs/releases.md` already describes tier 3
  as the stable release's gate. "What exists today" in `planning/CI.md` names the report and the Test loop.

## Left

- A fix task for each new entry: they say "no fix task yet". Writing the tasks is the session's (planning), so the list is in the report.
  Groups that look like one cause each: a fake recorder read while it is written (`EmailChannelTests`, as `DataChangeNotifierTests`); the Runner
  scheduler's "Gave up waiting for N runs" on SQLite on Windows (two more tests, beside `A_loop_that_stalled...`); Gateway tests on Windows
  (`AppsModuleTests`, `ViewsModuleTests` twice, `HostingEndpointTests`, `EndToEndTests.Many_handshakes...`); a fixed port 8816 in
  `GroupStateTests`; two jobs near their limits (Build's runtime package on Windows at 20 minutes, the console's browser stories at 30).

## Defaults taken

- An entry for a rerun is added only for a failure that passed on the retry or the rerun (a flake); a test that failed twice, or one deleted
  since, gets none. Example: `ModuleReferenceRulesTests(module: "Views")` failed twice in four runs and is not on the list.
- A retried test counts as on the list when its method name is in the list's text, or begins with a name the list shortens with `...`.
  Example: `A_plan_run_with_parallel_3_ends_with_the_same_data...` matches the CI-40 entry's `A_plan_run_with_parallel_3...`.
- The "weekly run" is the promotion run (twice a day), whose report carries the list.
