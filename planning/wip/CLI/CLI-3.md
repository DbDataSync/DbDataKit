# CLI-3: the Workspace calls Sync in process (draft)

Drafted on `backup/draft-cli-sync` by a drafting worker: compile-only, with the few test classes named below run. Not ready.

## Built

- `Shared/src/DbDataKit.Sync.Libraries`: the code of `DbDataSync.Libraries` moved here with its namespace (`DbDataSync.Libraries`) kept;
  `DbDataSync/src/DbDataSync.Libraries` is now an empty project that only references the shared library, so the projects that reference it build unchanged. It forwards no type: `NoForwardedTypesTests` (Sync.Cli.Tests) refuses a forwarder in a Sync assembly.
- `Shared/src/DbDataKit.Sync.Packaging`: `ReplicationSetPackage`, `BuiltReplicationSet`, `PublishedReplication`, `SetPackageFile` (namespace
  `DbDataSync.TaskRunner.Runner` kept) and `RunnerTaskNames` (namespace `DbDataSync.State` kept) moved here; new `ReplicationSetTemplates` reads the
  tasks a set declares from the embedded `replication-set-tasks.yaml`, and new `BuiltInDriverCatalog` holds the library of each built-in driver.
  The engine generates the yaml from its jobs (`DbDataSync.TaskRunner/Runner/ReplicationSetTemplateSource.cs`); `ReplicationSetTemplatesTests`
  (TaskRunner.Tests) fails when they differ and `UPDATE_GOLDEN=1` writes it.
- `DbDataKit.Sync.Provisioning/CachedProvisioningPlan.cs`: the offline plan from the catalog cache, moved out of `ProvisioningCommand` (which calls it).
  The dialect of a built-in driver comes from a table by driver type, not from the driver objects. A planner's `ArgumentException` (a table with no
  column) now excludes that mapping with its words instead of ending the command.
- `DbDataKit.Sync.Core/Config/ScriptList.cs`: the script list, moved out of `ScriptCommand` (which calls it).
- `DbDataKit.Authoring.Server`: `SyncProjectKind` checks, packages, lists scripts and plans provisioning in process; `SyncTool` is gone, replaced by
  `SyncPackageSettings` (platform, runtime range, NuGet source). `WorkspaceSettings.SyncExecutable` is gone; `SyncPlatform` stays.
- `ModuleReferenceRulesTests` stays green: Authoring.Server reaches `DbDataKit.Connections` only four references deep (through `Sync.Core`, as it did
  already through `Sync.Provisioning`), and no driver or connection provider.
- The Workspace's sync-kind tests run the real code: no `syncExecutable`, no stand-in; `FakeSync.cs` keeps only the manifest `FakeBuild` uses.
- Planning: the CLI-3 row says where the code moved and names its removal task CLI-16 (new row).

## Shared files the CLI-2 drafter (`backup/draft-cli-build`) also touches

`Shared/src/DbDataKit.Authoring.Server/StandardProjectKinds.cs` (the `sync` parameter only), `ChildProgram.cs` (its summary no longer names
dbdatasync), `DbDataKit.Authoring.Server.csproj` (one reference added), `DbDataWorkspace/src/DbDataWorkspace.Server/WorkspaceServer.cs` (the
`SyncPackageSettings` argument), `WorkspaceSettings.cs` (`SyncExecutable` removed), `DbDataWorkspace.Tests/WorkspaceHarness.cs` (`syncExecutable`
removed), `FakeSync.cs` (kept for `FakeBuild`'s manifest), `WorkspaceKindBuildTests.cs` and `WorkspaceBuildLineageTests.cs` (the sync program
argument only). `DbDataKit.slnx`, `Shared/DbDataKit.Shared.slnx`, `DbDataSync/Directory.Packages.props`: entries added.

## Left

- The "Done when": the Workspace's sync-kind tests pass in CI with no `dbdatasync` on the machine. Locally the sync classes pass (below); nothing yet
  proves the absence of the program (CI's Workspace job does not install it; a check of that is left to the finisher).
- `WorkspaceSyncScriptTests.The_real_program_lists_and_tests_the_templates_script_and_the_skeletons_of_the_other_slots` still runs `dbdatasync
  script test` itself (gated on `DBDATAKIT_TEST_DBDATASYNC`); before CLI-6 it moves to the set's `script-test` task or to `ScriptSampleTest` in
  Sync's own tests.
- Docs still describe the child program: `DbDataWorkspace/CLAUDE.md` (the `sync` kind), `docs/ui-coverage.md` (row of the Provisioning tab),
  `docs/authoring-metadata.md:371` (names `provisioning plan --from-cache`), `docs/architecture.md` "Planned architecture changes" (CLI-7).
  `planning/WORKSPACEISOLATION.md` lists `SyncTool`, `SyncExecutable` and `script list on a copy` as staying; that subject's rows need the
  new state once this lands (not edited here: not finished).
- Release note for `docs/release-notes-pending.md`: the Workspace no longer needs `dbdatasync`; the setting `SyncExecutable` is gone.
- The full Sync suite and the Workspace suite were not run; DbDataSync.Libraries.Tests, State.Tests and the Cli.Tests outside the classes below were
  built (Cli.Tests, TaskRunner.Tests) or not built (Libraries.Tests, State.Tests, Drivers.*.Tests).

## Defaults taken (proposals until the owner answers)

- **The moved types keep their old namespaces** until CLI-16, as SYNCAUTHORING-7 did. Example: `Shared/src/DbDataKit.Sync.Packaging/ReplicationSetPackage.cs`
  declares `namespace DbDataSync.TaskRunner.Runner`, so Sync's tests compile unchanged; CLI-16 renames it. Other option: the new namespace now and
  every `using` changed in Sync's code and tests.
- **The set's task declarations are an embedded copy the engine's test keeps current**, not reflected from the job classes, so the Workspace does
  not load Sync's engine and drivers. Example: a person adds an input to `DrainJob`; `ReplicationSetTemplatesTests` fails naming
  `replication-set-tasks.yaml`, they run it with `UPDATE_GOLDEN=1` and commit the file. Other option: move the job declarations (input, progress
  and slot types) into a shared contract library.
- **The package's runtime range is the release line of the Workspace server's version** (`2026.12.x` for `2026.12.3`), where `dbdatasync` used its
  own version. Example: a Workspace of 2026.12.3 makes a package that accepts `dbdatasync-runtime` 2026.12.x.
- **The libraries of a set are restored from nuget.org by the Workspace's own process, not through its outbound gate**, as the child program did.
  Example: a person builds a sync project whose connection is SQL Server; the Workspace downloads Microsoft.Data.SqlClient for `linux-x64`.
  `DbDataKit.Scripting`'s resolver takes no HTTP handler today; CLI-8 gives the integration restore the gate's handler, and the same would cover
  this. Question for the owner: should the sync restore go through the outbound gate (`nuget.restore`) in this task?
- **The draft is read in place, not on a copy**: the readers are read-only (`ConfigRepository.ReadOnly`) with a secret store that holds and
  resolves nothing. Example: the scripts list of a draft no longer copies the draft to a temporary folder first.
- **Tests that make a package need nuget.org** (`A_package_is_made_for_the_platform...`, `WorkspaceKindBuildTests.A_replication_set_builds...`):
  they restore Microsoft.Data.SqlClient and Npgsql. Other option: a local feed in the test (`SyncPackageSettings.NuGetSource`).

## Tests run

- `DbDataSync.TaskRunner.Tests`: `ReplicationSetTemplatesTests`, `ReplicationSetPackageTests`, `SyncRuntimePackageTests`: 23 passed.
- `DbDataSync.Cli.Tests` (Category!=Integration): `ProvisioningCommandTests`, `SyncCliTests`, script and package command tests: 35 passed.
- `DbDataKit.Serving.Abstractions.Tests` `ModuleReferenceRulesTests`: 20 passed.
- `DbDataWorkspace.Tests`: `WorkspaceSyncKindTests`, `WorkspaceSyncProvisioningTests`, `WorkspaceSyncScriptTests`, `WorkspaceSyncOfflineCheckTests`,
  `WorkspaceSyncDesignerTests`: 65, 64 passed, 1 skipped (the skeleton test, no `DBDATAKIT_TEST_DBDATASYNC`); `WorkspaceKindBuildTests` 3 passed;
  `WorkspaceKindsTests` 8 passed.
