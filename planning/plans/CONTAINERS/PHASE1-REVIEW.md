# CONTAINERS: readiness review of phase 1

A read-only review (2026-12-06) of whether each phase-1 task of the plan [CONTAINERS](../CONTAINERS.md) can be handed to a worker before the
owner's run of the spike in the test-domain lab. It checked each row against the code it changes. **(V)** marks what it verified in the code or
docs, **(I)** what it inferred. The session applied it the same day; [PHASES.md](PHASES.md) has the phases and lanes that came out of it.

## Verdict

Phase 1 can start before the lab run. It needs none of the four results still open: start at boot, Kerberos in wslc on a domain host, the front
from a second machine, and the soak (V, DIRECTION's "Still to prove"). The fallback, a Linux VM managed by the host service, runs the same images and
host.

What phase 1 lacks is three designs, each now a proposed decision:

- how a service's state login and password are made (CTRHOST-P1);
- how a container reaches the host service on Windows, where host loopback stays off (CTRHOST-P2);
- how a Runner in a container hands a run its files and talks to it (CTRSANDBOX-P2).

It also needs a no-domain check on wslc for the last two, now CTRIMAGE-11 (spike check S25).

## The tasks, and what changed

| Task | Verdict | Applied |
| --- | --- | --- |
| CLOUDDEV-8 | Ready with small edits | One database, with a login and schemas per service made by `state init --topology install --apply`. The database is named from the checkout. The session-start hook is from #447's branch. Done-when: the test checks the settings with fake servers (`test_dev_instance.py` runs fakes, V); the real start is checked by hand. |
| CTRIMAGE-4 | Not M | SQLite is the state engine of the product suites' tests too: about 54 test files in the Gateway's suite, 38 in the Runner's (`new RunnerHarness(StateEngineIds.Sqlite)`), 25 in the console's, and some 30 more projects (V). Split into CTRIMAGE-4 (every suite on PostgreSQL, L) and CTRIMAGE-8 (the engine removed, M). |
| CTRIMAGE-6 | Scope and order | The three names are in 290, 244 and 116 files (V). The row now lists what is not renamed and adds `scripts/check_program_names.py`. It comes before the images, so they are written once, and after CLOUDDEV-8 (both edit `scripts/dev-instance.sh`). |
| CTRIMAGE-2 | Changes, split | It starts from the spike's Dockerfiles. Today's compose check joins by announcement and `instance confirm` (V), which INSTALLER-18 replaces, so it now depends on INSTALLER-18. Health checks call `health check`, as today's images do (V). It installs packages through the apt cache, DuckDB's and the native library's caches. Split into CTRIMAGE-2 (base, console, Gateway) and CTRIMAGE-9 (Runner, Workspace, runtime image; neither service has a Dockerfile today, V). |
| CTRIMAGE-3 | Needs the file list | A service has one folder today, with settings, state, secrets and certificate (V, `SuiteEnvironment.cs`). The row now lists what goes to the host folder and what to the volume. Only the Gateway has a local channel today (V); the others get theirs with INSTALLER-7. The channel's folder must be writable under a read-only root (V, `LocalChannelOptions.cs`). |
| CTRHOST-1 | Split | Four tasks: CTRHOST-1 (the program, library, settings format, fixed options, health, restart, adopting containers after its own restart), CTRHOST-9 (the join), CTRHOST-10 (state), CTRHOST-11 (the install on Linux). The release of the images and the host is CTRIMAGE-10. `dist/install.sh` is bound to one product per release (V). |
| INSTALLER-21 | Design | It was circular with CTRHOST-1. Who makes a login's password is CTRHOST-P1. |
| CTRHOST-3 | Design, Windows | Windows cannot connect to a Unix socket in the VM, and host loopback stays off. The spike proved container to container, never container to host (V). Transport: CTRHOST-P2, proven by CTRIMAGE-11. The protector is picked by operating system in eight places (V); the row now names a new protector kind chosen by a setting. Backup moved to BACKUPRESTORE-2. The host API is registered as an open format now. |
| CTRSANDBOX-1 | Design | Callers exchange a run's files by path on the host (V, `SandboxLauncher.cs`), which a Runner in a container cannot do: CTRSANDBOX-P2. Its wslc half moved to CTRSANDBOX-4. |
| CTRSANDBOX-2 | Hold, split | The spike did not show a run on its own volume reaching `runner.sock` (V). It is now Linux only, after CTRIMAGE-11; the relay removal and the Windows job are CTRSANDBOX-4 in phase 2. |

## Risks of starting before the lab run

- **The rework risk is the host API's transport and a run's file exchange on wslc.** The lab does not test either. A no-domain CI check does
  (CTRIMAGE-11). CTRHOST-3, CTRSANDBOX-1 and CTRSANDBOX-2 wait for it.
- **Separate container networks are unproven on wslc** (I). The spike used one session network. CTRIMAGE-11 checks two.
- **CTRIMAGE-6 could rename install code that CTRIMAGE-5 deletes.** Its scope now says what is not renamed.
- **CTRIMAGE-4 makes every suite need an engine.** That costs CI time, and there may be flakes while it lands.

## Gaps it found, now tasks

| Task | What |
| --- | --- |
| CTRIMAGE-11 | Spike check S25: the host's transport, two networks, and a run's channel on wslc |
| CTRIMAGE-12 | The owner's run of the spike in the lab, split from CTRIMAGE-1. CTRIMAGE-1 leaves the subject when its branch merges, so the tasks that need only its CI half are not blocked by the owner's run. |
| CTRIMAGE-10 | The release builds and pushes the images, and releases the host service |
| CLOUDDEV-9 | The images from a checkout, in the development docs |
| CTRHOST-12 | The protected files' text for phase 1 |
| CTRHOST-1 | Also writes the host service's product doc and its section of `docs/install.md` |

## Not checked

- The embedding model's size and licence.
- Podman.
