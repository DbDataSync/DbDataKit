# SANDBOX-16: the Workspace installs and checks its own Bun (work in progress, paused)

## Built so far (pushed)

- `BunPin` (bun.pin compiled into DbDataKit.Apps.Bundling), `BunLocator` finds `bun/` in the program's folder, `BunLocator.Check` refuses
  any Bun whose SHA-256 is neither pinned nor in `apps.allowedBunSha256`, naming path, source and hash. Workspace readiness, builds,
  `result.json` (`pinned`, `allowed_by`) and the Builds tab label use it. Tests: Apps.Bundling.Tests 57/57, WorkspaceBuildTests 17 run
  (1 skipped by design), BuildsPanel vitest 5/5, console `tsc -b`.
- `DbDataWorkspace/scripts/package.sh` puts the pinned Bun and `bun.pin` in `bun/`; checked by hand (linux-x64 package, the smoke steps pass).
- `scripts/fetch-bun.sh --archives` and `BUN_RELEASE_BASE`, `.github/actions/bun-cache`, `scripts/check_bun_cache.py` (+ tests); every
  job that fetches Bun and the Workspace release job use the cache; `install.sh` keeps file modes on the Python unzip.
- Docs: docs/apps.md, the Workspace README and dist.json, the Apps.Bundling README, ci-lessons, a ui-editors row, release notes.
- planning/SANDBOX.md: the SANDBOX-16 row is removed; SANDBOX-P45 to SANDBOX-P49 added.
- `next` (with #544) merged in; every scripts/check_*.py and scripts/tests pass.

## Left before ready

- Build the dependents after the merge: Shared `DbDataKit.Authoring.Server.Tests`, `DbDataGateway.Tests`, `DbDataKit.Server.Servers.Tests`,
  `DbDataWorkspace.Tests` (was running when paused); run the whole Workspace suite once.
- `dotnet publish` the console and start it (a .csproj changed: the embedded bun.pin).
- Then delete this file again (its content is already in SANDBOX-P45 to P49) and report ready.

## Defaults and questions

All are written as SANDBOX-P45 (the package carries Bun), P46 (a named Bun wins over the package's), P47 (`apps.allowedBunSha256`),
P48 (the Gateway's `apps build` keeps its rules) and P49 (Bun's licence in the package, awaiting the owner).
