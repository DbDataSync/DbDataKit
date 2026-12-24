# INTEGRATIONS-2 (work in progress)

## Audit (what already stores once)

- The group's artifact store: `PublishArtifacts` and `DefinitionsApi` find a file by SHA-256 before writing; prune deletes a payload only when no kept version names it.
- The Runner's disk cache: objects by hash, views of hard links.
- The console to the Runner: `RunnerPublishClient` asks HEAD and PUTs only what the Runner lacks.

## Places that still copy, and what this task does

- Workspace build store: each build folder holds its own copy -> files of `artifact/` become hard links to `builds/objects/<xx>/<sha>`.
- Console deploy: reads every file of the build from the Workspace on every deploy -> reads only the files the Runner lacks, streamed to disk.
- Runner disk: `ArtifactCache.EvictAsync` is never called -> the staging follower evicts what no served, staged or previous version names.
- Test host run folder: three copies per run (build, stage, run folder) -> moved, not copied.
- Sandbox shares (launcher `shared/runner/packages/<hash>`, host volumes): one copy per version. Outside this subject (SANDBOX, CTRSANDBOX); reported.

## Choices

- New library `DbDataKit.Files` (FileLinks moved from DbDataKit.Runner, ContentFolder new), because the Workspace does not reference the Runner engine.
