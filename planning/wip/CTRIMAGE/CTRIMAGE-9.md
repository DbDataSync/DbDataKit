# CTRIMAGE-9 (work in progress)

## Built so far

- `dist/images/Dockerfile.runner` (10103, 7840) and `Dockerfile.workspace` (10104, 7860): `USER`, entry point `server run --listen
  https://0.0.0.0:<port>`, `health check` health check, data in `/data`.
- `dist/images/Dockerfile.runtime` replaces `DbDataSandbox/runtime-image` (deleted): the same pinned .NET runtime image, user 65534, `tar` checked
  at build time, setuid/setgid bits removed, no entry point; the wslc check builds it (`launcher-check.ps1 -Dockerfile`).
- `dist/compose/gateway.yml` is now `services.yml` with the Runner and the Workspace and a join one-off each (`console-settings-services.yaml`);
  `check.sh --build-refresh <runtime package>` runs `build-refresh.sh` in the Runner's container (verified on this machine against a Runner run as a
  process: the refresh succeeds as the task `cafe/dev/refresh`).
- The `images` job: publishes the Build runtime package, builds the five images, checks each, runs services.yml with the Build refresh.
- Docs: install.md, sandbox.md, apps-testing.md; release notes; dist tests.

## Not built yet

- CI's proof (dispatched run on the branch).

## Defaults taken

- The runtime image's user is 65534 (nobody), as the old runtime image and the launcher's `sandbox_uid` default. Example: a wslc run starts as
  65534; the Linux launcher passes `--user 65534` as before.
- The launcher's `runtimes` setting does not name the new image yet: it is not published (CTRIMAGE-10). Example: `runtimes.wslc.yaml` still lists
  none; the wslc check builds the image and lists it by hand.
- The compose test gives the Build task its logins through the Runner's environment (`DBDATAKIT_RUNNER_TASK_ENVIRONMENT`) and a package with no
  connection slot, in place of a connection in the Runner's catalog bound to the slot. Example: `build-refresh.sh` installs `cafe` with one task
  `refresh`, which reads `DBDATAKIT_BUILD_POSTGRES_*` from the Runner.

## Open questions

(none)
