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
| CTRSANDBOX-1 | The Runner's and the Workspace's containers ask the host service for a sandboxed run through their own endpoint of the host API (CTRHOST-3); the host checks the request with the launcher's checks (`SandboxRequestCheck`), its paths and the run's channel as CTRSANDBOX-P2 decides how a caller in a container hands over the run's inputs and gets its outputs; the run starts from the runtime image in the same daemon as the services, with no network, its own user and only its own files; a run gets no keytab, ticket cache or `KRB5*` variable | CTRHOST-3, CTRIMAGE-9 | M | on Linux, a task declaring `hosted-connections` runs sandboxed from a Runner container, and a Workspace app build runs the same way; a test checks that a run sees no Kerberos file or variable |
| CTRSANDBOX-2 | A volume per run on Linux, with the run's channel to the Runner as CTRSANDBOX-P2 decides, and the launcher's rules for sealed shared folders and no listing restated for volumes | CTRSANDBOX-1, CTRIMAGE-11 | M | a test checks that run A sees neither run B's files nor any service's socket |
| CTRSANDBOX-3 | gVisor on Linux: when `runsc` is registered with Docker, the host uses it for runs (with `--host-uds=open`, SANDBOX-29's registration); when it is not, the host warns once at start | CTRSANDBOX-1, SANDBOX-29 | S | tests of both cases |
| CTRSANDBOX-4 | Runs from the containers on Windows with wslc: the Runner's container asks the host for a run in the wslc session, with a volume per run and the run's channel as on Linux; the relay for runs as it is today goes (its framing stays if CTRSANDBOX-P2 keeps it for the run's channel) | CTRHOST-2, CTRSANDBOX-2 | M | a task declaring `hosted-connections` runs sandboxed from a Runner container in a job of `sandbox-wslc.yml`; the relay's old run path is gone |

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

### CTRSANDBOX-P2: how a Runner in a container hands a run its files and talks to it (default, awaiting the owner)

**Context.** Today the Runner and the Workspace write a run's inputs into its folder on the host by path, stage a package's shared folders the same
way, read the outputs back, and listen on `runner.sock` in that folder (`docs/sandbox.md`, "A run and its folder", "Sharing files with runs").
A Runner in a container has no path on the host, a running container cannot be given a new mount, and on wslc a socket in a folder shared from
Windows does not reach another container (the spike's CI run). A volume per run is cheap on wslc (about 0.7 s).

**Scenario.** Ben's integration runs on a Runner in a container. Its run needs the package's files, a run folder of its own and the Runner's socket.
The run's container starts after the Runner's, so the Runner cannot see the run's volume, and the run cannot see the Runner's.

**Options.**

1. The host brokers both, the same way on both platforms. The host makes the run's volume, copies in the inputs the Runner sends through its
   endpoint, mounts each package version's shared files as a read-only volume it made and sealed once, starts the run with the relay as its first
   process, carries the relay's frames to the Runner's endpoint, and hands the outputs back when the Runner asks. The relay stays as the run's channel.
2. On Linux the Runner's runs folder is a host folder mounted into the Runner, a run mounts its own subfolder and reaches `runner.sock` there, as
   today; on Windows the host brokers as in option 1. Two paths to build and test.
3. Docker's volume subpaths on Linux (the Runner's volume holds `runs/<id>`, and the run mounts that subpath), and option 1 on Windows. Podman's
   support is unchecked, and SANDBOX chose against subpaths earlier.

**Recommendation.** Option 1: one way for both platforms, it works with containers already running, and package versions become sealed read-only
volumes (SANDBOX-13 then removes a volume). It keeps the relay, which the plan meant to remove, as the run's channel on both platforms; CTRSANDBOX-4
changes accordingly. CTRIMAGE-11 checks it on wslc.

## Shared areas touched

- `DbDataKit.Sandbox*`, `DbDataKit.Runner`, `DbDataKit.Authoring.Server` (the Workspace's app builds), `docs/sandbox.md`.
