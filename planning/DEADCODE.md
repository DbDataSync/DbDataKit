# DEADCODE: code kept though nothing uses it

## Goal

Code that the suite no longer uses, or uses only partly, but that is tested and may be useful again. It's listed here so nobody mistakes it for live
code and nobody deletes it as a chore. An item leaves when something uses it again, or when it gets in the way of a change and is deleted with that
change.

## What exists today

- The Runner's per-process limits (`ProcessLimits`, `CgroupV2`, the memory watchdog): the cgroup path almost never applies inside the Runner's
  container, and the watchdog still guards memory for tasks run outside the sandbox.
- Sync's published marker (`Shared/src/DbDataKit.Sync.Libraries/PublishedDefinition.cs`: `PublishedDefinition`, `PublishedMarker`, `PublishState`,
  `DefinitionDigest`, and `PublishedDefinitionTests`): nothing writes or reads it since the command lines stopped publishing to a Runner.
- The Bubblewrap network tests (`Shared/tests/DbDataKit.Sandbox.Tests/BubblewrapNetworkTests.cs`), the steps "Install Bubblewrap" and "Require
  Bubblewrap" of `_shared.yml` with their comment (`DBDATAKIT_TEST_REQUIRE_BWRAP`; "Allow user namespaces" stays for the network-namespace tests),
  and the section "Process sandboxes (Bubblewrap)" of `docs/ci-lessons.md`: they test a Bubblewrap path that no product code uses.
- The command-line adapter of operations (`OperationVerbs`, `Shared/src/DbDataKit.Operations/OperationVerbs.cs`): no product code serves an operation
  as a command-line verb once CLI-5 removes the verbs marked operation; kept, with its tests, for when command lines are planned again.
- The Gateway's `export install --rid win-x64` (`ExportCommand.cs`): the export component is installed only on Linux.
- `LineageStore` (`Shared/src/DbDataKit.Lineage/LineageStore.cs`): nothing outside its tests calls it.
- Sync's local run stores (`DbDataSync/src/DbDataSync.State`: `TaskRunStore`, `VerificationResultStore`, `RunLockStore`, `WorkQueueStore`, with
  `LogWriter`) and `LocalRunnerConfig` (`Shared/src/DbDataKit.Sync.Core/Config/IRunnerConfig.cs`): used mostly by tests since runs moved to the Runner.
- `TargetPositionLog`'s MySQL and Oracle branches (`Shared/src/DbDataKit.Sync.Drivers.Abstractions/TargetPositionLog.cs`): no caller reaches them.
- Switching the primary of a tracked connection (`TrackingSettings.SwitchPrimaryAsync` in `Shared/src/DbDataKit.State/Tracking/TrackingSettings.cs`, audited as
  `tracking.switch_primary`, described in the State library's README): no route or screen calls it; it looks like a feature never wired up.
- The `group` state layout (`state init --topology group`, `StateTopologyKind.Group` in `Shared/src/DbDataKit.State.Cli/StateTopology.cs`, and its
  cases in `StateInitTests`): the host service puts every service's state in one database in the `install` layout, each service with its own login and schemas, so only
  `state init` uses `group`: its tests (`StateInitTests`, `GatewayStateSettingsTests`, `ConsoleStateSettingsFileTests`) and the `state init` lines of the
  READMEs (`DbDataKit/README.md`, `DbDataWorkspace/README.md`, `DbDataGateway/README.md`, the State.Cli README).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |

## Needs from other subjects

## Proposed decisions

## Shared areas touched

- `Shared/src/DbDataKit.Runner` (process limits).
