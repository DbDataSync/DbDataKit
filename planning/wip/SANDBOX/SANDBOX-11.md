# SANDBOX-11: the sandbox launcher on Windows over wslc (work in progress)

Paused 2026-12-02 for the owner's usage limit. Started from origin/next 4b8cac77e.

## Built so far (pushed)

- `DbDataKit.Sandbox`: `ISandboxContainers` (Docker's API is `DockerContainers`, unchanged behaviour; old `SandboxLauncher(settings, DockerApi)`
  constructor kept); `SandboxCaller` (uid/gid on Linux, SID on Windows); protocol over any stream; `SandboxPipe` (named pipe, access list of served
  SIDs plus the launcher, NETWORK denied, FirstPipeInstance, caller SID read at identification level); run folders and shares with Windows access
  lists; `SandboxClient` connects to `\\.\pipe\<name>`; settings file keys `pipe`, `session` (name, storage, memory_mb, cpus) and `serve` as SIDs
  (`NT SERVICE\X` computed without registration); `SandboxInstall.WindowsSettings`, `RegistryOf`. Tests: `SandboxPlatformTests` (fake platform:
  time limit, leftovers, probe; Windows pipe tests skip on Linux), Windows settings tests. Linux: whole Sandbox suite passed with Docker (86, 3 skipped).
- `Shared/src/DbDataKit.Sandbox.Wslc` (net10.0-windows10.0.26100.0): `WslcContainers`: one session, fresh container per run, network None,
  CapDrop ALL, never Privileged, volumes /work and /input/<path>, proxy variables set empty (wslc otherwise copies Windows' proxy), refuses an image
  whose USER is root or that sets an entry point (read from Inspect), loads `<root>\images\<runtime>.tar` when the image is missing. Builds on Linux;
  NOT run on Windows yet.
- `DbDataSandbox`: multi-targeted (net10.0 and the Windows TFM); `Windows/WindowsLauncher.cs` (serve/check on wslc + pipe; install: copy, settings,
  root ACL for NT SERVICE\DbDataSandbox, service via WindowsServiceControlManager under the virtual account, policy AllowWSLContainerPrivileged=0
  and allowlist entries added); `Windows/WindowsServiceHost.cs`; `sandbox-beside.targets` publishes the Windows build for win-* RIDs (UNTESTED: the
  Runner win-x64 publish was stopped before it finished). `DbDataSandbox/runtime-image/Dockerfile` (runtime:10.0 by digest + USER 65534).
  `runtimes.wslc.yaml` ships no runtime (comment only).

## Left

1. Verify `dotnet publish DbDataRunner/src/DbDataRunner.Server -r win-x64` puts the Windows launcher in sandbox/ (and Workspace); fix
   `scripts/package.sh` checks for Windows (sandbox/dbdatakit-sandbox.dll still holds); the service binary path when only the .dll ships
   (use `dotnet.exe <dll>` like the Linux unit).
2. `Shared/tests/DbDataKit.Sandbox.Wslc.Tests` (Windows TFM, PlatformTarget x64): with our image built by `wslc build` from
   DbDataSandbox/runtime-image and `wslc save`d, loaded into the test session: cannot read outside its folders, cannot connect, CapEff/CapBnd 0,
   runs as 65534, stopped at its time limit; root image refused.
3. `.github/workflows/sandbox-wslc.yml`: build image before setting any allowlist (an allowlist blocks `wslc build`), run DbDataKit.Sandbox.Tests and
   the Wslc tests on windows-2025, install the program as the service and run one request through the pipe; keep the probe and its privileged
   check; add the Wslc and DbDataSandbox paths to its triggers; temporarily add backup/sandbox-11 to push branches to run it (remove before ready).
4. dist/install.ps1: with -InstallService run `sandbox\dbdatakit-sandbox install --serve "NT SERVICE\<product service>"` and start DbDataSandbox.
5. Add the new projects to DbDataKit.slnx and Shared/DbDataSandbox slnf (`check_solution.py`); docs/sandbox.md section "Windows (wslc)" (anchor
   windows-wslc is cited in code comments) with what remains: writable root, NoNewPrivs 0, no per-run memory/CPU/process limit, no init reaper;
   docs/ci-lessons.md entries; release notes; SANDBOX.md row and wslc sections; run every check script; delete bin/obj.

## Open questions

- SANDBOX-P32 (to write): where our wslc runtime image comes from. Example: Ana installs the Workspace on her Windows 11 laptop; the launcher needs
  an image whose USER is unprivileged and no Microsoft image fits (chiseled/distroless set an entry point). Options: (a) the release publishes
  `DbDataSandbox/runtime-image` to ghcr.io pinned by digest and the allowlist names ghcr.io (recommended); (b) install builds it with
  `wslc --session dbdatakit-sandbox build` (blocked once an allowlist is set); (c) ship the image as a tar in `<root>\images`.
  Answered by the owner (2026-12-02): "P32: agreed" — option (a): the release publishes our runtime image to ghcr.io, pinned by digest.
- SANDBOX-P33 (to write): the install's wslc policy holds for every account on the machine. Example: a developer's own `wslc run --privileged` and
  pulls from Docker Hub stop working after the Workspace install. Options: set it (as the task says, recommended with a printed warning), or only
  print the commands.
  Answered by the owner (2026-12-02): "Are we changing a machine wide wslc policy for our own needs? That seems like a bad choice." then "Yes, take P33 that way":
  the install sets no machine-wide wslc policy. The docs list `AllowWSLContainerPrivileged=0` and `WSLContainerRegistryAllowlist` as optional
  hardening an administrator may apply on a machine used only by the suite, saying what each breaks for other users of wslc. The guard is the
  launcher's own: it builds every request, never sets Privileged or adds a capability, and runs only the runtime image in its settings, pinned by
  digest; the CI check keeps asserting a privileged container cannot mount. Remove the policy step from the install code built so far.

## Defaults taken

- Session defaults memory_mb 4096, cpus 2, name dbdatakit-sandbox, storage `<root>\session`; pipe `dbdatakit-sandbox`; root
  `%ProgramData%\DbDataKit\sandbox`; program `%ProgramFiles%\DbDataKit\sandbox`; service DbDataSandbox, delayed automatic start.
- Pipe client connect timeout 10 s (`SandboxClient.PipeConnectTimeout`).
- Container named `dbdatakit-run-<id>` so leftovers are found by run folder (wslc cannot list by label).
