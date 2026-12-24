# INTEGRATIONS-3: archives that are not NuGet packages (work in progress)

## Built so far

- nothing yet

## Plan

- `archives.yaml` in the project (`schema: archives/1`): each archive by `url` + `sha256`, or `file` in the project; `platform`, `path` (a folder of the archive), `into` (a folder under `bin/`).
- Fetched through the Workspace's outbound gate (`archive.fetch`), checked against the hash, kept once by hash in the build cache (`ContentFolder`), unpacked safely (`DbDataKit.Files.ArchiveUnpacker`) into `files/bin/`.
- The Runner starts the task host with the package's `bin/` first on the loader's path (`LD_LIBRARY_PATH`; `PATH` on Windows), in the sandbox and outside it; the test host too.
- Workspace editor: `archives.yaml` as form and YAML; formats.json entry; ui-editors row.

## Choices

- The declaration is a project file, not a key of `package.yaml` (proposal INTEGRATIONS-P1).

## Open questions

- none yet
