# CLI-18 (work in progress)

Built:
- `Workspaces.ScratchOf(workspace)`: `workspaces/<project>/<id>.scratch/`, removed first by `Abandon` (abandon and merge), and a stale one cleared by `Create`.
- `IBuildEngine.Seed(root, scratch, seed, scale)` writes `sample-data.duckdb` in the scratch folder (the `file` parameter is gone).
- `InProcessBuildEngine` and `WorkspaceSettings.SyncKind` internal; `InternalsVisibleTo` for `DbDataWorkspace.Tests` and `DbDataKit.Server.Tests`.
- Test: `WorkspaceBuildVerbsTests.The_sample_data_is_written_into_the_drafts_scratch_folder_and_goes_with_the_draft`.
- README: the server's directory lists the scratch folder.

Not done yet: build, tests, checks.
