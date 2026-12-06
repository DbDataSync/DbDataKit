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
- gVisor is optional on Linux (`install-gvisor.sh`); wslc cannot run it. SANDBOX-29 registers `runsc` with `--host-uds=open`.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CTRSANDBOX-1 | The Runner's and the Workspace's containers ask the host service for a sandboxed run through their own endpoint of the host API (CTRHOST-3); the host checks the request with the launcher's checks, unchanged (`SandboxRequestCheck`), and starts the run from the runtime image in the same daemon or session as the services, with no network, its own user and only the run's folder; a run gets no keytab, ticket cache or `KRB5*` variable | CTRHOST-3, CTRIMAGE-2 | M | a task declaring `hosted-connections` runs sandboxed from a Runner container on Linux and in a job of `sandbox-wslc.yml`; a Workspace app build runs the same way; a test checks that a run sees no Kerberos file or variable |
| CTRSANDBOX-2 | A volume per run that reaches `runner.sock` directly: the spike found a volume per run cheap on wslc (about 0.7 s for a run with its own volume) and a socket in a per-run host folder unreachable from another container; on Linux, a Docker volume per run the same way. The launcher's rules for sealed shared folders and no listing are restated for the choice. The relay for runs is removed (its framing stays only if the host API uses it) | CTRSANDBOX-1, CTRIMAGE-1 | M | the Windows job passes with no relay; a test checks that run A sees neither run B's folder nor any service's socket; the relay's run path is gone |
| CTRSANDBOX-3 | gVisor on Linux: when `runsc` is registered with Docker, the host uses it for runs (with `--host-uds=open`, SANDBOX-29's registration); when it is not, the host warns once at start | CTRSANDBOX-1, SANDBOX-29 | S | tests of both cases |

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
shared volume to cross, so the run would need a channel such as the relay again. Later hardening (`planning/plans/CONTAINERS/DIRECTION.md`, "Security").

## Needs from other subjects

- RUNNER-2 and RUNNER-3 (limits per task, an account per task) are to be rewritten against runs started by the host service: a run's limits and
  user are the container's.

## Proposed decisions

## Shared areas touched

- `DbDataKit.Sandbox*`, `DbDataKit.Runner`, `DbDataKit.Authoring.Server` (the Workspace's app builds), `docs/sandbox.md`.
