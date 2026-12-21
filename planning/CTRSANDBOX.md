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
  shares as volumes it filled once, from folders and regular files only, as the launcher seals a shared folder. Two runs at once see neither each
  other's files nor any service's socket (a Docker test). A service outside a host container still asks the launcher.
- gVisor is optional on Linux (`install-gvisor.sh`); wslc cannot run it. SANDBOX-29 registers `runsc` with `--host-uds=open`.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CTRSANDBOX-3 | gVisor on Linux: when `runsc` is registered with Docker, the host uses it for runs (with `--host-uds=open`, SANDBOX-29's registration); when it is not, the host warns once at start | SANDBOX-29 | S | tests of both cases |
| CTRSANDBOX-4 | Runs from the containers on Windows with wslc: the Runner's container asks the host for a run in the wslc session, with a volume per run and the run's channel as on Linux; the relay stays as the run's channel, carried by the host as on Linux, and the relay's old path through a folder shared from Windows goes. Why not now: wslc is paused until Microsoft releases a more stable wslc; the keeper's VM is the default on Windows (owner, 2026-12-21) | CTRHOST-2 | M | a task declaring `hosted-connections` runs sandboxed from a Runner container in a job of `sandbox-wslc.yml`; the relay's old run path is gone |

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

- RUNNER-2 and RUNNER-3 (limits per task, an account per task) are to be rewritten against runs started by the host service: a run's limits and
  user are the container's.

## Proposed decisions

## Shared areas touched

- `DbDataKit.Sandbox*`, `DbDataKit.Runner`, `DbDataKit.Authoring.Server` (the Workspace's app builds), `docs/sandbox.md`.
