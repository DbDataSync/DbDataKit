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
| CTRSANDBOX-1 | The Runner's and the Workspace's containers ask the host service for a sandboxed run through their own endpoint of the host API (`docs/host-service.md`, "The host API"); the host checks the request with the launcher's checks (`SandboxRequestCheck`), with the host as the broker of the run's files and channel: the caller sends the run's inputs through its endpoint and the host copies them into the run's volume with `tar -x` run in the run's container as the run's user before its command starts, and takes the outputs back with `tar -c` after the command ends (wslc has no call that copies files into a container or a volume); each package version's shared files are a read-only volume the host made, filled once by a container of its own, and sealed; the run's first process is the relay, whose frames the host carries to the caller's endpoint; the host hands the outputs back when the caller asks; the run starts from the runtime image in the same daemon as the services, with no network, its own user and only its own files; a run gets no keytab, ticket cache or `KRB5*` variable | none | M | on Linux, a task declaring `hosted-connections` runs sandboxed from a Runner container, and a Workspace app build runs the same way; a test checks that a run sees no Kerberos file or variable |
| CTRSANDBOX-2 | A volume per run on Linux, with the run's channel through the relay and the host (CTRSANDBOX-1), package versions' shared files as sealed read-only volumes (SANDBOX-13 then removes a volume), and the launcher's rules for sealed shared folders and no listing restated for volumes | CTRSANDBOX-1 | M | a test checks that run A sees neither run B's files nor any service's socket |
| CTRSANDBOX-3 | gVisor on Linux: when `runsc` is registered with Docker, the host uses it for runs (with `--host-uds=open`, SANDBOX-29's registration); when it is not, the host warns once at start | CTRSANDBOX-1, SANDBOX-29 | S | tests of both cases |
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

- RUNNER-2 and RUNNER-3 (limits per task, an account per task) are to be rewritten against runs started by the host service: a run's limits and
  user are the container's.

## Proposed decisions

## Shared areas touched

- `DbDataKit.Sandbox*`, `DbDataKit.Runner`, `DbDataKit.Authoring.Server` (the Workspace's app builds), `docs/sandbox.md`.
