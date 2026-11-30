# SANDBOX-2: work in progress

## Built so far

- The library `Shared/src/DbDataKit.Sandbox`, moved from the prototype in `DbDataKit.Sandbox.Tests`:
  - `SandboxRequest` (the request, with the new field `variables`) and `SandboxResult` (exit code, output, timed out, and one of refused,
    unavailable or failure; output past `MaxOutputBytes` is cut and flagged).
  - `SandboxRequestCheck`: every check of "What the launcher checks", plus the variables (plain names, no NUL, a count and a size ceiling, a name
    given twice), a NUL in the command or a folder.
  - `SandboxLauncher`: fills in every option of the container, pulls a listed image on its first run, refuses a second request for a run that is
    running, sets the administrator's container runtime (`runsc` for gVisor), serves a Unix socket with the caller's account read from
    `SO_PEERCRED` (now a set of served accounts), and reads a request whole (at most 1 MiB) before it answers, so a refused caller reads its refusal.
  - `DockerApi`: the Docker API client (Docker or rootful Podman), with a ping and a distinct `ContainerPlatformUnavailableException` when nothing
    answers on the socket.
  - `SandboxClient`: what the Runner and the Workspace will call; a missing or silent launcher comes back as `Unavailable`.
  - `SandboxMissingSetting`: reads `sandbox.missing` (`refuse`, `allow`, anything else fails naming the file), the refusal message of the subject,
    and `Decide` (a result whose sandbox was unavailable is refused at `refuse`, labelled Unsandboxed (allowed) at `allow`).
- Tests (`DbDataKit.Sandbox.Tests`): the prototype's tests on the library, plus variables, the container body, the runtime (gVisor's kernel),
  output cut, a run already running, an account not served, no platform, no launcher, the setting.
- A caller in a container: `DbDataKit.Sandbox.TestCaller` runs in `mcr.microsoft.com/dotnet/runtime:10.0` as the test's account, with the
  launcher's folder mounted at `/sandbox`, sends the same request through the mounted socket and reads the run's output in the mounted `runs`.
- CI (`.github/workflows/_shared.yml`): the Shared job runs the new tests on runc; a job of its own, `Sandbox launcher under gVisor
  (ubuntu-24.04)`, installs Ubuntu 24.04's `runsc` through the apt cache, registers it (ptrace, `--network=none`, `--systemd-cgroup`) and runs
  `SandboxLauncherTests` under it. Green on run 46438410256 (44 of 44 under gVisor). Ubuntu 26.04's runsc panics at random
  (`docs/ci-lessons.md`).

## Not built yet

- The service `dbdatakit-sandbox` (a host program and its settings file: root, runtimes, account, ceilings, served accounts, runtime) and the
  Linux install of the Runner and the Workspace that sets it up: Docker or Podman, the launcher's account, the sandbox account, the folders.
- The owners and modes of the launcher's folders: today a run's folder is open to every account (the prototype's mode). How a package's files reach
  `shared`, and how a caller writes a run's inputs before the run, when callers may not create folders under `runs` (a link there would be bound
  at `/work`).
- The Runner and the Workspace calling the launcher: reading `sandbox.missing` from `server.yaml`, the label on the run and the audit row at
  `allow`.
- Removing a run's folder after the run (files the sandbox account wrote are its own).
- Answered by the owner (the run's folder): the launcher creates the run's folder when it accepts the run, reachable only by the sandbox account
  and the calling service; the caller writes the run's inputs into it before the run starts; the launcher deletes it once the caller says it has
  read the outputs, and when it starts it removes any folder a crash left behind.
- Answered by the owner (the run as a handle, replacing the delete step and D5): the launcher names the run's folder with an id of its own; the
  caller's run id is only a label for logs and the audit. The client is `await using var run = await sandbox.CreateRunAsync(request)`: it opens a
  connection to the launcher that stays open for the run's life, and only that connection writes the inputs, starts the run and reads the outputs.
  There is no request that deletes a folder by name. When the connection closes, by `DisposeAsync` or because the caller died, the launcher stops
  the container if it still runs and deletes the folder. At its own start it removes the folders a crash of the launcher left behind.

## Open questions

- Q1: An existing Runner or Workspace upgraded to this version has no `sandbox.missing` line. Example: Ana upgrades a Runner on a Linux machine
  without Docker; her nightly integration runs. Does it fail (as a new install) or keep running unsandboxed until she sets the line?
  `SandboxMissingSetting.Parse` returns null for a missing line so the caller can decide.
  Answered by the owner: an upgrade never allows a task to run unsandboxed on its own; only an administrator with the right to do so makes
  that choice. A missing line is read as refuse, the same as a new install.
- Q2: Under gVisor the process limit counts gVisor's own processes and threads. Example: Ben's run asks for 64 processes under `runsc` and a
  pipeline in it fails with exit 2 and no output, while the same run passes under runc; the tests ask for 1024 under gVisor. Options: add an allowance to the limit under `runsc`; tell administrators to raise the ceiling;
  leave the process limit to runc only.
  Answered by the owner: under `runsc` the launcher adds a fixed allowance for gVisor's own processes to the limit the run asked for, so a
  run's limit means the same on runc and gVisor; the administrator's ceiling still applies to the total.

- Q3: Where the program `dbdatakit-sandbox` lives and ships. It is a host of its own, installed beside the Runner and the Workspace, not a
  library. Example: Ana installs a Runner on Ubuntu with the install script; the script also installs `dbdatakit-sandbox` as a systemd unit. Options:
  a product folder of its own (`DbDataSandbox/`, with its own release entry); a host inside `DbDataRunner/` that the Workspace's install also
  installs; a command of an existing executable (`dbdatarunner sandbox serve`). Recommendation: its own small folder and executable, since the
  launcher's account is as trusted as root and should run the least code.
  Answered by the owner: its own small program in its own folder, packaged with the Runner and the Workspace.

- Q4: Which gVisor an administrator installs. Ubuntu 24.04's `runsc` works; 26.04's panics at random. Example: Ana sets the launcher's runtime to
  `runsc` on a new Ubuntu 26.04 machine and some runs end with exit 2. Options: name supported runsc builds in the install docs; install gVisor's
  own release (pinned and hash-checked) instead of the distribution's; check runsc with a probe run when the launcher starts and refuse to start
  with a message. Recommendation: the probe at start, plus the pinned release.
  Answered by the owner: the probe run at start, plus gVisor's own release, pinned and hash-checked.

## Defaults taken

- D1: the request's field for variables is `variables`, a JSON object of name to value. Example: `"variables": {"ORDER": "42"}` sets `ORDER=42`;
  `env`, Docker's own name, stays refused by name.
  Accepted by the owner.
- D2: a variable's name is letters, digits and underscores, not starting with a digit, up to 128 characters; at most 64 variables and 64 KiB in all;
  no name is refused for what it is (`LD_PRELOAD` is allowed: it reaches only the sandboxed process).
  Accepted by the owner.
- D3: the launcher keeps at most 1 MiB of each output stream and reads at most 1 MiB of a request.
  Answered by the owner: no limit is hard-coded; each has a default and an option in the launcher's settings file.
- D4: the first runtime in a default list is `dotnet`, `mcr.microsoft.com/dotnet/runtime:10.0`, by tag (not yet written into code: the list is the
  settings file's, which the service part adds).
  Answered by the owner: pinned by digest, not by tag, and updated with each release.
- D5: a request for a run whose name is already running is refused ("The run 'x' is already running."), instead of sharing its folder.
  Accepted by the owner.
