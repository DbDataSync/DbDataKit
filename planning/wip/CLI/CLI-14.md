# CLI-14: work in progress

Drafted on `backup/draft-cli-sync`, after CLI-3. Compile-only checks plus the test classes named below.

## Built

- `Shared/src/DbDataKit.Sync.Libraries/RepositoryLibraries.cs`: install (a catalog id stands for its package), restore, list and uninstall of a
  repository's libraries. Listing reads each `library.csx` and whether `lib/` exists; it loads no assembly (the command line's `library list` still
  loads them, to say whether each one resolves). `RequireName` refuses an id that could leave `libraries/` or `drivers/`.
- `Shared/src/DbDataKit.Sync.Drivers.Descriptor/RepositoryDrivers.cs`: install of a descriptor driver (from a ready-made template or the minimal one,
  installing or reusing its library) and of a compiled driver (its package restored into the driver's store, a `driver.csx` written), restore, list
  and uninstall. `CompiledDriverManifest` moved there from `DbDataSync.Drivers.Descriptor` with its namespace kept; `DriverTemplates` moved there from
  the command line. The shared descriptor library now references `DbDataKit.Sync.Libraries` (its description says so).
- `dbdatasync library install|uninstall` and `dbdatasync driver install|sync|list|uninstall` call the shared code; their words and output are unchanged,
  except that a driver install now refuses an id that is already installed before it installs the library (the command line installed the library
  first, then refused).
- The Workspace (`Shared/src/DbDataKit.Authoring.Server/SyncRepositoryTools.cs`, `ISyncRepositoryTools`, implemented by `SyncProjectKind`) and its routes
  in `WorkspaceManagement.cs` (lines added after the sync Designer's routes, nothing else changed):
  - `GET .../sync/libraries`, `POST .../sync/libraries/install|sync|uninstall`;
  - `GET .../sync/drivers` (with the ready-made templates), `POST .../sync/drivers/install|uninstall`;
  - `POST .../sync/lineage` with `{"verb": "graph"|"impact"|"provenance", "node", "kind", "depth"}`, the same documents as `dbdatasync lineage`.
  Reads need a viewer, installs an author; each install and uninstall is audited (`sync.library.install`, ...).
- Test: `DbDataWorkspace/tests/DbDataWorkspace.Tests/WorkspaceSyncRepositoryTests.cs` (7 tests): a library and a driver installed, listed and removed;
  ids that could leave their folder refused; a version required; the lineage graph, an impact and an unknown node.

## Left

- `library validate` as a task of the set on a Runner (the second half of "Done when"). Design: a job `library-validate` in
  `DbDataSync.TaskRunner` (inputs `library`, `connection`), declared like `script-test` with only the connection it names, added to
  `ReplicationSetTemplateSource` and the embedded `replication-set-tasks.yaml` regenerated (`UPDATE_GOLDEN=1`); the job runs what
  `LibraryCommand.ValidateAsync` runs (`LibraryValidationRunner`). Then the Workspace's sync project stages and runs it through the console as the
  Scripts tab does `script-test`, and a test runs it on a Runner in `dev`.
- The screen: no Workspace page calls the new routes yet. The row "Sync connections, drivers, libraries" of `docs/ui-editors.md` is unchanged until
  a screen exists.
- `driver sync` has no Workspace route (a compiled driver's store is restored when the package is made); add one if the screen needs it.
- Docs: the routes in `DbDataWorkspace`'s docs and `docs/authoring-metadata.md`; a release note (the command line's driver install refuses an
  existing id before installing its library).
- Full suites not run: Sync's `Category=Integration`, `DbDataSync.Drivers.Loader.Tests` (all of its tests are integration tests; it compiles).

## Defaults (each awaiting the owner)

- **Installs write into the draft directly, not through the file operations.** Example: Ada, an author, installs `mysql-connector` 2.4.0 in her
  draft; `libraries/MySqlConnector/library.csx` and `library.lock` appear in the draft as changed files, the store `lib/` is ignored by git. Any
  author of the project can call the route on any draft of it, as the sync Designer's bulk-create can; the file routes may check more (the draft's
  owner). Option: route the writes through the workspace operations so the same checks and records apply.
- **Restores go to nuget.org (or the server's NuGet source) without the outbound gate**, as the package restore of CLI-3 does. Example: an author
  installs a library; the Workspace server downloads the package. CLI-8 adds the gate's handler.
- **The Workspace does not print the compatibility warnings** the command line prints after an install (members a built-in driver uses that the
  installed library lacks): they need the built-in drivers' assemblies, which open data and are not reachable from this server.
- **New shared code is in the namespaces `DbDataKit.Sync.Libraries` and `DbDataKit.Sync.Drivers.Descriptor`**, while the moved types keep their old
  `DbDataSync.*` namespaces until CLI-16.

## Shared files touched

`DbDataSync/src/DbDataSync.Cli/DriverCommand.cs` and `LibraryCommand.cs`, `Shared/src/DbDataKit.Authoring.Server/WorkspaceManagement.cs` (lines
added only), `Shared/src/DbDataKit.Sync.Drivers.Descriptor/DbDataKit.Sync.Drivers.Descriptor.csproj`. None of the child-program code the build
drafter changes.

## Tests run

- `WorkspaceSyncRepositoryTests`, `WorkspaceSyncKindTests`, `WorkspaceSyncProvisioningTests`: 27 passed.
- `ModuleReferenceRulesTests`: 20 passed.
- `DbDataSync.Cli.Tests` `NoForwardedTypesTests` and `SyncCliTests`: 9 passed (the whole class set before the forwarders were removed: 78 passed, 1
  skipped, 1 failed, the forwarder test, now fixed).
