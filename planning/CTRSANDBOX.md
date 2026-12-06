# CTRSANDBOX: sandboxed runs under the host service

## Goal

The host service starts sandboxed runs beside the service containers, in the same Docker daemon or wslc session, and a run reaches the Runner's
socket directly on both platforms. The overall design is the plan [CONTAINERS](plans/CONTAINERS.md) and its
[direction](plans/CONTAINERS/DIRECTION.md).

## What exists today

- The Runner asks the sandbox launcher for a run; the launcher starts a container with no network and the run's folders (`docs/sandbox.md`).
- On Windows the run's folder is shared from Windows, so a run reaches `runner.sock` through the relay in its container
  (`DbDataKit.Sandbox.Relay`, `docs/sandbox.md`, "The run's one channel on Windows").
- gVisor is optional on Linux (`install-gvisor.sh`); wslc cannot run it.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CTRSANDBOX-1 | The Runner's container asks the host service for a sandboxed run over the host API; the host starts it in the same daemon or session as the services, with no network and only the run's volume | CTRHOST-2 | M | a task declaring `hosted-connections` runs sandboxed from a Runner container, on Linux and in a job of `sandbox-wslc.yml` |
| CTRSANDBOX-2 | Run folders on a volume shared by the Runner's container and the run's container, so `runner.sock` works directly; the relay for runs is removed (its framing stays only if the host API uses it) | CTRSANDBOX-1 | S | the Windows job passes with no relay, and the relay's run path is gone |
| CTRSANDBOX-3 | gVisor on Linux: when `runsc` is registered with Docker, the host uses it for runs (with `--host-uds=open`); when it is not, the host warns once at start | CTRSANDBOX-1 | S | tests of both cases |

## Open designs

### A separate session for runs on Windows

A second wslc session (a second VM) for sandboxed runs would keep a container escape from a run away from the services. The run's socket then has no
shared volume to cross, so the run would need a channel such as the relay again. Later hardening, optional.

## Needs from other subjects

## Proposed decisions

## Shared areas touched

- `DbDataKit.Sandbox*`, `DbDataKit.Runner`, `docs/sandbox.md`.
