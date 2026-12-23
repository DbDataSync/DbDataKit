# CODECLEANUP-2 (work in progress)

Built:
- `LineageKeeper` (with `LineageKept` and its tests) and `SyncLineageRuns` (and the three Sync lineage tests that used them) deleted; `docs/lineage.md` says the store is there and no server keeps its graph in it.
- `IInitialLoadEnqueuer` deleted; `LocalRunnerState` moved out of `DbDataSync.State` into the TaskRunner tests as their test double `StoreRunnerState`
  (the RunExecutor tests run passes over Sync's state stores and read them back; production uses `ProtocolRunnerState`).
  `LocalRunnerStateInitialLoadTests` deleted (the runner's own rule is `DrainBulkLoadsTests`); the cross-engine race test does the enqueue itself.
- Comments that named the four rewritten.

Choice: the test double keeps the RunExecutor suites unchanged rather than porting them to `ProtocolRunnerState` (a rewrite of seven suites).
Example: `RunExecutorTests` builds `new StoreRunnerState(runs, queue, ...)` and asserts on `TaskRunStore` rows as before.

Left: the names stay in `DbDataSync/architecture/` (CODECLEANUP-4 deletes the folder) and in CODEQUALITY's findings list.
