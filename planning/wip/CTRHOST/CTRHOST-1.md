# CTRHOST-1: work in progress

## Built so far

- nothing yet: the branch is started.

## Plan

- `Shared/src/DbDataKit.Host` (library): the settings file `host/1`, the platform interface for starting service containers, Docker's
  implementation of it (reusing `DockerApi` of `DbDataKit.Sandbox`), the folder checks, the host's start, watch and adoption.
- `DbDataHost/` (program `dbdatakit`): `serve`, `check`, `status`.
- Tests on Docker with small stand-in images; docs: `docs/host-service.md`, `docs/install.md`, `docs/formats.json`, `docs/ui-editors.md`.

## Open questions

## Defaults taken
