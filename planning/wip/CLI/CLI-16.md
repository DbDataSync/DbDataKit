# CLI-16 (work in progress)

Built:
- Types of `Shared/src/DbDataKit.Sync.*` in the namespace of their library: `DbDataKit.Sync.Libraries`, `DbDataKit.Sync.Packaging` (ReplicationSetPackage and its records, RunnerTaskNames), `DbDataKit.Sync.Drivers.Descriptor` (CompiledDriverManifest); callers updated.
- `DbDataSync.Libraries` project deleted; its users reference `Sync.Libraries`.
- Wrappers deleted: `BuiltInDriverLibraries.CatalogManifestsFor`, `ProvisioningCommand.Plan`, `ScriptCommand.List`.
- Tests: `Shared/tests/DbDataKit.Sync.Libraries.Tests` (xunit v3) with fixtures under `Shared/tests/fixtures/DbDataKit.Sync.Libraries.*`; `LibraryCommandTests` to `DbDataSync.Cli.Tests`; the MySQL tests to `DbDataSync.State.Tests` (`MySqlLibraryLoadTests`).

Choices:
- The tests that open MySQL stay in Sync's integration job (Shared CI has no MySQL); example: `MySqlLibraryLoadTests` runs in `dbdatasync-ci.yml`'s integration part `rest`.
- Folders whose library was loaded live until the process ends (`BoundLibraryFolders`): the default load context keeps the first folder bound for an assembly.

Left: full builds of the Workspace and console tests, Sync tests, checks, PR.
