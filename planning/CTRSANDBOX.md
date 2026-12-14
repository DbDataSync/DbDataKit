# CTRSANDBOX: sandboxed runs under the host service

## Goal

The host service starts sandboxed runs beside the service containers, in the same Docker daemon or wslc session, from a minimal runtime image with
its own user; each run sees only its own folder and reaches the Runner's socket directly on both platforms. The overall design is the plan
[CONTAINERS](plans/CONTAINERS.md) and its [direction](plans/CONTAINERS/DIRECTION.md).

## What exists today

- The Runner and the Workspace ask the sandbox launcher for a run; the launcher starts a container with no network and the run's folders, after
  checking each request (`SandboxRequestCheck`) and sealing shared folders (`docs/sandbox.md`).
- On Windows the run's folder is shared from Windows, so a run reaches `runner.sock` through the relay in its container
  (`DbDataKit.Sandbox.Relay`, `docs/sandbox.md`, "The run's one channel on Windows").
- SANDBOX chose host folders for runs over Docker's named volumes with a subpath (`planning/SANDBOX.md`, "The sandbox"); wslc has no subpaths: a
  named volume is a whole virtual disk.
- On Linux, a Runner or a Workspace in a container of the host service asks the host for each run through its endpoint (`docs/host-service.md`,
  "Sandboxed runs"): the host checks the request with `SandboxRequestCheck`, starts the run from the image `runtime` of `host.yaml` with a fresh
  volume, copies the files in and out with `tar` in the run's container, carries the run's connections to the service, and keeps each service's
  shares as volumes it filled once. A service outside a host container still asks the launcher.
- gVisor is optional on Linux (`install-gvisor.sh`); wslc cannot run it. SANDBOX-29 registers `runsc` with `--host-uds=open`.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CTRSANDBOX-2 | Run isolation on Linux: the volume per run, the run's channel through the relay and the host, and each service's shares as sealed read-only volumes are built (`docs/host-service.md`, "Sandboxed runs"); left: the launcher's rules for sealed shared folders and no listing checked and restated for the host's volumes, and two runs at once kept apart (SANDBOX-13 then removes a share's volume) | none | M | a test checks that run A sees neither run B's files nor any service's socket |
| CTRSANDBOX-3 | gVisor on Linux: when `runsc` is registered with Docker, the host uses it for runs (with `--host-uds=open`, SANDBOX-29's registration); when it is not, the host warns once at start | SANDBOX-29 | S | tests of both cases |
| CTRSANDBOX-4 | Runs from the containers on Windows with wslc: the Runner's container asks the host for a run in the wslc session, with a volume per run and the run's channel as on Linux; the relay stays as the run's channel, carried by the host as on Linux, and the relay's old path through a folder shared from Windows goes | CTRHOST-2, CTRSANDBOX-2 | M | a task declaring `hosted-connections` runs sandboxed from a Runner container in a job of `sandbox-wslc.yml`; the relay's old run path is gone |

## Open designs

### Runs that start often

**What.** Ways around the fixed cost of a fresh volume per run (about 0.7 s on wslc) for work that runs often or all the time, such as a Sync
replication every few seconds, each an administrator's choice and never the default:

- a volume kept per task and reused by its runs, emptied between runs (the run sees only its task's earlier files, not another task's);
- the existing Unsandboxed (allowed) choice for a version an administrator trusts (`planning/SANDBOX.md`, "Moving to the rule, and the escape hatches").

**Why.** Security by default with reasonable opt-outs an administrator decides (owner, 2026-12-06): the volume per run must not add a fixed latency
with no alternative when it causes a problem. Sync and Build run as provided by the suite today, not sandboxed, so this matters once their author code
(scripts, drivers) moves into the sandbox.

**Open questions.** Whether a reused volume is emptied by the host service or by the run's start; how the console and the audit label a task whose
runs share a volume; whether a warm container per task (started once, given runs) is a third option.

### A separate session for runs on Windows

A second wslc session (a second VM) for sandboxed runs would keep a container escape from a run away from the services. The run's socket then has no
shared volume to cross, the host carries the run's relay across sessions, as it does within one. Later hardening (`planning/plans/CONTAINERS/DIRECTION.md`, "Security").

## Needs from other subjects

- CTRHOST-11: the install writes `runtime:` into `/etc/dbdatakit/host.yaml`, with the image `runtime` of the release's `images.json`, so the host
  serves sandboxed runs after an install (`docs/host-service.md`, "The settings file"). Without the line, every run of author code on that machine
  does what `sandbox.missing` says.
- RUNNER-2 and RUNNER-3 (limits per task, an account per task) are to be rewritten against runs started by the host service: a run's limits and
  user are the container's.

## Proposed decisions

### CTRSANDBOX-P3: the image of the runs is an optional line `runtime:` of `host.yaml` (default, awaiting the owner)

Example: Ana installs the host service and lists the Runner in `host.yaml`. With `runtime: ghcr.io/example/dbdatakit-runtime@sha256:...` the
Runner's hosted tasks run sandboxed. Without the line, the host writes a warning at its start, answers each request for a run as unavailable, and the
Runner does what `sandbox.missing` says (refuse, unless she set `allow`).

- Option 1 (built): an optional top-level key, pinned like the services' images; missing means no runs, with the warning.
- Option 2: required whenever `services` lists the Runner or the Workspace; a missing line stops the host's start, naming the key.
- Option 3: no key; the host reads the image `runtime` from the release's `images.json` beside its program.

Recommendation: option 1, with the install writing the line (a need on CTRHOST-11). Option 2 would stop a host whose services need no sandbox;
option 3 ties the host to a file a development host does not have.

### CTRSANDBOX-P4: a service in a host container always asks the host for runs (default, awaiting the owner)

Example: Ben's Runner runs in a container the host started, and its `server.yaml` still has `sandbox.socket: /var/lib/dbdatakit-sandbox/sandbox.sock`
from an earlier install. The Runner finds `DBDATAKIT_HOST_ENDPOINT` set, asks the host for its runs and does not read `socket` or `root`.

- Option 1 (built): `DBDATAKIT_HOST_ENDPOINT` decides; `sandbox.socket` and `sandbox.root` are ignored in a host container.
- Option 2: a setting (`sandbox.via: host | launcher`) chooses, with the host as the default in a host container.
- Option 3: `socket` or `root` in a host container stops the start, naming the lines to remove.

Recommendation: option 1. A launcher socket mounted into a host container would undo the boundary the host draws, and the host never mounts one.

### CTRSANDBOX-P5: the host's ceilings for runs are the launcher's defaults, with no setting (default, awaiting the owner)

Example: a task asks for 4096 MB. The host refuses it as the launcher does with its defaults: "The field 'memoryMb' must be between 16 and 2048."
A request line is at most 64 KB, as every host API call, so a request with a very long command or many variables is refused too.

- Option 1 (built): the launcher's default ceilings (memory 2048 MB, time 600 s, CPUs, processes, `/tmp`), fixed in the host.
- Option 2: a block `runs:` in `host.yaml` with the same keys as the launcher's `limits:`.

Recommendation: option 1 until an administrator needs another ceiling; option 2 is a new settings key and a task of its own.

### CTRSANDBOX-P6: shares are per service, and the host forgets them at its start (default, awaiting the owner)

Example: the Runner shares `orders` 1.4.0 for its first run, and the host fills a volume with it. Every later run of that version reads the same
volume. When the host service restarts, it removes every share volume and every leftover run; the Runner's next run of `orders` 1.4.0 shares it
again, and the host fills a new volume. The Workspace's runs never see the Runner's shares, so the service does not check a shared copy's hashes.

- Option 1 (built): shares per service, remembered in memory, removed at the host's start.
- Option 2: shares kept across restarts, found again by their labels, and checked against a hash the service sends before a run uses them.

Recommendation: option 1. A restart costs one copy of each version in use, and no share outlives the host that sealed it.

### CTRSANDBOX-P7: a run's files wait in the service's `/tmp` (default, awaiting the owner)

Example: the Workspace builds an app. It writes the build's folder under `/tmp/dbdatakit-runs/<run>` in its container, sends it to the host, and
reads the bundle back into the same folder. The folder goes when the run is closed, and the in-memory `/tmp` of the container is empty after a
restart.

- Option 1 (built): the service's temporary folder, which is in memory and bounded in a host container.
- Option 2: a folder in the service's volume, `/volume/runs`, which survives a restart and needs removing at the service's start.

Recommendation: option 1 while runs' files are small (a task's input and output, an app's source and bundle); option 2 if a run's files outgrow
`/tmp`.

### CTRSANDBOX-P8: a run that times out gives back no files, and the relay runs in every run (default, awaiting the owner)

Example: a task runs past its 120 seconds. The host kills it and answers that it timed out; the Runner gets no outputs back, and the run's folder
holds only what it sent. Every run's first process is the relay, also when the request names no relay socket; the relay counts against the run's
memory, and the host adds 64 processes to the run's process limit for it.

- Option 1 (built): as above.
- Option 2: the host copies the outputs back after a time-out too, for a task that writes partial results.

Recommendation: option 1. A run that timed out failed, and the Runner reports its output and log, which the host still answers with.

## Shared areas touched

- `DbDataKit.Sandbox*`, `DbDataKit.Runner`, `DbDataKit.Authoring.Server` (the Workspace's app builds), `docs/sandbox.md`.
