# SANDBOX-9 (work in progress)

## Built so far

- `DbDataKit.Apps.Bundling`: `AppBuildSandbox` and `BunAppBundler.Sandbox`. A build from a package store with a sandbox shares the pinned Bun
  (`apps/bun/<sha256 of the program>`) and the store (`apps/package-store/<digest of store.json>`) once into the launcher's `shared` folder,
  checks both shared copies on every build, writes the source's copy into the run's folder with `node_modules` a link to the shared store, runs
  `bun build` in the container and copies `.bundle/` out before the run closes. No launcher: `sandbox.missing` refuse fails naming the setting;
  allow runs as today (network namespace) with a note "Unsandboxed (allowed): ...".
- Tests: `SandboxedBuildTests` (Shared, Apps.Bundling.Tests): container build succeeds; a bundler that reads a state file and connects fails and
  says so; refuse; allow in the namespace (connect fails; a real build succeeds labelled).

## Not built yet

- The Workspace server passing its `sandbox:` section to the build; the build's result and the Builds tab saying sandboxed / unsandboxed.
- docs/apps.md, docs/sandbox.md text.

## Defaults taken (proposals for the owner)

- Bun in the container: no new image. The Bun the Workspace already uses (bun.pin, hash-checked) is shared read-only and run in the release's
  `dotnet` runtime image (mcr.microsoft.com, already pinned by digest). Example: Ana's Workspace builds `sales`; the launcher starts the dotnet
  runtime image with `/input/apps/bun/<hash>/bun build ...`. Alternative: `oven/bun@sha256:...` from Docker Hub as a runtime `bun`.
- The draft's copy goes into the run's folder (deleted with the run), not into `shared` (which nothing removes). Example: 40 builds a day leave
  nothing behind under `shared`; only Bun and each store version are shared, once.
- Limits of a build: 1024 MB, 1 CPU, 256 processes, the time limit `apps.buildTimeoutSeconds` (over the launcher's ceiling of 600 s, the launcher
  refuses the build naming the field).
