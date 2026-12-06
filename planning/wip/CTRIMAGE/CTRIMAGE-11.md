# CTRIMAGE-11: spike check S25 (work in progress)

## Built so far

- The check's code, shared by both platforms: `Shared/tests/DbDataKit.Containers.Spike.Probe/HostChannel.cs` (linked into the Windows spike and
  its tests): the host's API stand-in (`HostApi`), in-memory connections (`PipeEnd`), and the three parts (`HostChannelCheck`).
- On wslc: `WslcHostContainers.cs` (a second session with no host loopback), `Checks.S25`, `spike.ps1 run` runs S25 after S13.
- Under Docker: `spike-probe host-check` (`DockerHost.cs`), a step of the job `spike-images`.
- The probe's `relay --socket | --connect`, `run-task`, and `call --repeat --count-bytes`.
- Tests: `HostChannelTests` (the host side with the relay in memory).
- Run locally under Docker (not CI): all three parts pass.

## Not yet

- CI runs on Windows and Linux; results into SPIKE.md and DIRECTION.md.
- The branch trigger `backup/ctrimage-11` in `sandbox-wslc.yml` comes out before the branch is ready.

## Defaults taken

- D1. S25 runs in a second wslc session, started with host loopback off, beside the spike's main session (which keeps it on for S13).
  Example: `spike.ps1 run` reaches S25; the service starts `dbdatakit-spike-s25` with storage `WslcData-s25`, loads the images,
  runs the check and ends the session.
- D2. Connections the host carries into a container (the run's calls to the Runner) go through a second relay process in the Runner's container,
  `spike-probe relay --connect <socket>`, because `RelayChannel` numbers connections from 1 on each side, so one channel cannot carry connections
  opened from both ends.
- D3. The host copies a run's inputs with `tar -x` run as a process in the run's container (as the run's user) after the relay listens and before
  the command starts; it fills the package volume once through a container of its own (the base image, as root, every capability dropped);
  it takes the outputs back with `tar -c` run in the run's container after the command ends.
- D4. On Linux, S25 checks the same relay transport under Docker (`docker exec -i`), not the host's socket mounted into the container that
  CTRHOST-P2 chose for Linux.

## Findings for later tasks

- `RelayChannel` ends every connection it carries when one connection's stream fails with an exception it does not expect (`PumpAsync`'s last
  catch). The spike's first in-memory connection threw `InvalidOperationException` when read after its close, and the whole channel broke; the
  next call to the host hung. The host's own connections must answer a read after close with the end of the stream.
