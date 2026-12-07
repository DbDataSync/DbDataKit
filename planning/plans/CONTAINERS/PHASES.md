# CONTAINERS: phases, and what the plan adds, retires and defers

The plan [CONTAINERS](../CONTAINERS.md) in phases, what it takes to prove it, and the net change in planned work against what it retires and
defers, as rewritten on 2026-12-06 from the [review](REVIEW.md), the [review of the other subjects](PLANNING-REVIEW.md) and the owner's answers.

Sizes are counted as points: S = 1, M = 3, L = 8. They compare amounts of planned work; they are not estimates of time.

## Proving the plan

Proving it takes two tasks and one run by the owner:

1. **The spike, CTRIMAGE-1 (L)**: a spike package built by a worker and run in CI for every check that needs no domain ([SPIKE.md](SPIKE.md)),
   with its Kerberos checks against a Samba AD domain controller in CI.
2. **The test-domain lab, CTRIMAGE-7 (M)**: a domain controller and a domain member as VMs on the owner's Ubuntu machine, built by Packer, a script
   and Ansible.
3. **The owner's run in the test domain**: `spike.ps1` in phases on a domain-joined Windows Server with wslc, a second machine for the checks from
   outside, a restart, and a soak of a few days; `results.zip` sent back.
4. **A session writes the results into DIRECTION** and changes the tasks they decide.

The Linux half needs no separate proof: Docker on Linux is what the sandbox already runs on. CTRIMAGE-2 and CTRHOST-1 prove it as they are built.
Kerberos on Linux is in the spike (S23).

**The gate:** phase 1 is Linux work and starts now (owner, 2026-12-06): the spike's CI run already answered what phase 1 needed from Windows
(a volume per run, no host loopback, users per image), and phase 1's images and Linux host service are needed whichever way the Windows run goes
(the fallback, a Linux VM the host service manages, runs the same images). Phase 2 does not wait for the owner's run in the test-domain lab either (owner, 2026-12-06): the owner's installs are for testing, and the lab can
change only CTRHOST-2's start at boot and CTRHOST-8's path from another machine, as small follow-ups. The lab run (CTRIMAGE-12) is the check before
a release that is not for testing. KERBEROS-2, -3 and -5 come after phase 2's core, since test installs need neither SQL Server nor Kerberos sign-in
to other services; people's Windows sign-in on Windows is the front's (CTRHOST-8).

## Phases

| Phase | Outcome | Tasks | New points |
| --- | --- | --- | --- |
| 0. Prove | The design's risks checked on Windows with wslc and in a test domain | CTRIMAGE-1 (L); CTRIMAGE-7, the lab (M); CTRIMAGE-11, check S25 (S); CTRIMAGE-12, the owner's run (S) | 13 |
| 1. Linux base | The four services run from their images under the host service on Linux, each with its own user, volume, key and endpoint; runs with a volume each; every suite on PostgreSQL and SQLite gone; the images released | CLOUDDEV-8, CTRHOST-9, CTRHOST-12, CLOUDDEV-9 (S); CTRIMAGE-6, -2, -9, -3, -8, -10, CTRHOST-1, -3, -10, -11, CTRSANDBOX-1, -2 (M); CTRIMAGE-4 (L); INSTALLER-18 (S) and INSTALLER-21 (M) existing | 48 |
| 2. Windows and sign-in | The same on Windows with wslc; the front with Windows sign-in and client addresses; Kerberos to databases and HTTP; Windows sign-in on Linux; the old install paths removed | CTRHOST-2, CTRSANDBOX-4, CTRHOST-8, KERBEROS-2, KERBEROS-3, KERBEROS-5, CTRIMAGE-5 (M each); APPHOSTING-5 (S, existing, moved earlier) | 21 |
| 3. Windows-only drivers | Windows-only and 32-bit ODBC drivers, and SSAS with ADOMD.NET, read through the proxy | ODBCPROXY-1 to ODBCPROXY-5 (M each) | 15 |
| 4. Operations | Upgrades by image with a way back, the host API frozen, the event log and commands, gVisor, the protected files | CTRHOST-4, CTRHOST-5 (M); CTRHOST-6, CTRSANDBOX-3, CTRHOST-7 (S) | 9 |
| **Total** | | 38 new tasks | **106** |

Phases 3 and 4 do not depend on each other and can run side by side. Within a phase, the order of the plan file is the order of the work.

Phase 1 grew from 25 to 48 points after its readiness review ([PHASE1-REVIEW.md](PHASE1-REVIEW.md)) checked each row against the code: SQLite is
the state engine of every product's tests, not only of the state library (CTRIMAGE-4 became L, and removing the engine became CTRIMAGE-8); the
images, the host service and the release were each more than one task; and the run's files and the host's transport need designs (CTRHOST-P1,
CTRHOST-P2, CTRSANDBOX-P2) and a check on wslc (CTRIMAGE-11).

**Lanes in phase 1.** Three lanes, each one worker at a time, since the tasks of a lane edit the same files:

- **A, state:** CLOUDDEV-8, then CTRIMAGE-4, then CTRIMAGE-8. It touches nearly every test project.
- **B, images:** CTRIMAGE-6 alone in a batch of its own after CLOUDDEV-8 (both edit `scripts/dev-instance.sh`), then INSTALLER-18, CTRIMAGE-2,
  CTRIMAGE-9 and CTRIMAGE-3 in order (all edit `dist/compose` and the Dockerfiles).
- **C, host:** CTRIMAGE-11 now (Windows CI only); after lane B's CTRIMAGE-3: CTRHOST-1, CTRHOST-9, CTRHOST-3, INSTALLER-21, CTRHOST-10, CTRIMAGE-10,
  CTRHOST-11, CLOUDDEV-9, CTRSANDBOX-1, CTRSANDBOX-2 (all edit `DbDataKit.Sandbox*` and the host's library).

Lanes A and B meet only at CTRIMAGE-6; lane C does not touch the test harnesses.

## What the plan retires, defers and changes

### Retired: removed from planning, replaced by the plan's work

| Task | Size | Why | Replaced by |
| --- | --- | --- | --- |
| INSTALLER-17: the Scoop scripts shrink, the update procedure | M | Scoop installs the host service only | CTRHOST-2 |
| INSTALLER-22: the Runner's release, MSI and Windows service | M | no Runner runs as a Windows service | none |
| INSTALLER-26: images for the Runner and the Workspace | M | one base image and one image per service | CTRIMAGE-2 |
| SANDBOX-14: review how the launcher is installed and updated | S | the launcher becomes the host service | CTRHOST-1, CTRHOST-2 |
| SANDBOX-23: the runtime image for wslc published by the release | S | the minimal runtime image | CTRIMAGE-2 |
| SYNC-4: a replication on a Windows Runner | M | every Runner runs the Linux image | none |
| CONNECTIONS-3: SMB proven on a Windows domain host | S | the `smb` kind's Windows path goes; SMB from containers is later | KERBEROS, open design |
| KERBEROS-1: check Kerberos from a keytab by hand | S | folded into the spike | CTRIMAGE-1 (S19 to S23) |
| **Total** | **16 points, 8 tasks** | | |

### Deferred: moved to open designs, no tasks

| Work | Size | Why |
| --- | --- | --- |
| CERTIFICATES' eight tasks (enroller, CA check, importer, replacing, trust lists, three renewals) | 20 points (6 M, 2 S) | the enroller cannot run in a Linux container; low priority (owner); on Windows the front serves the machine store's certificates and AD CS autoenrollment renews them |
| KERBEROS' SMB through `libsmbclient` (KERBEROS-4) | 3 points (M) | the owner accepts less SMB support for now |
| **Total** | **23 points, 9 tasks** | |

### To retire when phase 1 or 2 lands

These stay until SQLite and the Windows legs are gone, then go with them (noted in CI, RUNNER and PAGEFORMAT):

| Work | Size | When |
| --- | --- | --- |
| CI-21, CI-22, CI-24, CI-27, CI-44 (Windows and SQLite flakes) | 5 points (5 S) | CTRIMAGE-4, CTRIMAGE-5 |
| CI-45's Windows and SQLite groups (about half of an L) | about 4 points | CTRIMAGE-4, CTRIMAGE-5 |
| CI-P49 (SQLite's write-ahead log) and the open design on Windows legs | a proposal and an open design | CTRIMAGE-4, CTRIMAGE-5 |
| RUNNER-3 (an account per task, a `setuid` helper, L) and RUNNER-2 (cgroup limits, S) | rewritten against containers per run; most of RUNNER-3 goes | CTRSANDBOX-1 |
| PAGEFORMAT-12 (the export component as zips, an image and a Windows leg, M) | shrinks to Chromium and fonts in the base image | CTRIMAGE-2 |
| **Total** | **about 9 points of CI work, and most of an L in RUNNER** | |

### Changed in place

- **INSTALLER:** its goal loses hosting. INSTALLER-7 runs admin commands in the container, INSTALLER-19 keeps only the rows of the old pairing,
  INSTALLER-20 loses the MSI, INSTALLER-21 takes its settings from the host service, and INSTALLER-28 upgrades by image.
- **SANDBOX:** SANDBOX-13 and SANDBOX-30 are the host service's requests and settings. The volumes decision is reopened by CTRSANDBOX-2, and the
  wslc support statement is corrected.
- **SYNC-2** shrinks to `linux-x64` only. The plan SYNCDONE loses INSTALLER-22 and SYNC-4.
- **TESTING-4's** fixture is the host service and the images.
- **CONNECTIONS-1** offers a Kerberos account and the proxy's source.
- **APPHOSTING-8** keeps Entra; its Windows sign-in moves to CTRHOST-8 and KERBEROS-5.
- **BACKUPRESTORE-1 to -3** take in the volumes and the host's master key, and share the rollback's test.
- **CLI:** its open design "One program for every service, or one per service" is settled; the identity home on its own stays open.
- **PARKED:** the MSI upgrade item goes, and notes are added on Windows sign-in and on state logins.
- **README:** CERTIFICATES' status is open design (the owner's word); the goals of the changed subjects are updated.

## The net change

| | Points | Tasks |
| --- | --- | --- |
| New planned work (phases 0 to 4) | 106 | 38 |
| Retired | 16 | 8 |
| Deferred to open designs | 23 | 9 |
| To retire as phases land (CI, and most of RUNNER-3) | about 15 | about 7 |
| **Net added to planned work** | **about 52** | |

**What the numbers leave out**, and what decides the plan more than they do: the work the suite stops carrying. That is:

- the MSI and its jobs;
- per-service Windows and systemd hosting, with its folder ownership and access-list rules;
- the Windows runs of four suites;
- about 30 rows of the flake backlog;
- SQLite as a third state engine;
- the relay's path through a folder shared from Windows (the relay itself stays, as the run's channel on both platforms);
- each install-path bug that comes from those.

These are ongoing costs, not tasks, and they shrink every later subject that touches installs, state or CI.

### Compared with the plan as first written

Earlier today the plan had 24 tasks. It now has 38 new ones; phase 1's readiness review added eleven of them (CTRIMAGE-8 to -12, CTRHOST-9 to -12,
CTRSANDBOX-4 and CLOUDDEV-9).

- **Added:**
  - CTRHOST-8 (the Windows front, which keeps Windows sign-in and real client addresses on Windows);
  - KERBEROS-5 (Windows sign-in on Linux);
  - ODBCPROXY-5 (SSAS through the proxy with ADOMD.NET);
  - CTRIMAGE-7 (the test-domain lab, built from parts that self-hosted CI runners can reuse later: CI's open design "Self-hosted runners from
    the test-domain lab");
  - CLOUDDEV-8 (the development instance on PostgreSQL).
- **Changed:**
  - the spike grew from S to L, and takes in KERBEROS-1;
  - KERBEROS-4 moved to an open design;
  - the security changes went into CTRIMAGE-2, CTRIMAGE-3, CTRHOST-1, CTRHOST-3, CTRHOST-5 and CTRSANDBOX-1 and -2, mostly without new tasks.

## Work that needs review, removal or improvement

The full list, subject by subject, is [PLANNING-REVIEW.md](PLANNING-REVIEW.md). These items are worth the owner's decision soonest.

### Decisions the plan needs

- **SSAS** (ODBCPROXY-P1): answered by the owner, 2026-12-06: ADOMD.NET in the proxy (ODBCPROXY-5).
- **The shared VM on Windows** (CTRSANDBOX-P1): answered by the owner, 2026-12-06: accepted, with opt-outs for runs that start often.
- **Sequencing:** DOCSREVIEW-8 and -9 run after CTRHOST-7, so the install, security and state docs are not approved just before they are
  rewritten.

### Cheap clean-ups that cut noise

- **Plans to remove or trim:** CIFLOW is finished; AGENTDEV keeps 6 of 22 tasks; SEEDSANDSAMPLES keeps 4 of 14.
- **Subjects to close:**
  - SYNCAUTHORING has one task and about 3,000 words of history;
  - WORKSPACEISOLATION has one task and an inventory to move to docs;
  - CLOUDDEV has one check by hand, plus CLOUDDEV-8.
- **Stale rows:**
  - REPORTCATALOGS-2: the package is built;
  - MASTERDATA-1 and -9: the trigger is built, and both have the same test;
  - ERRORDETAILS-8 and -9: the counts;
  - TRUSTZONES-9: a type name;
  - WORKSPACEISOLATION: the programs it starts;
  - RUNNER's goal.

### Placement

- **RUNNER-13**, a fix for a credential leak, sits last in an order-18 subject. Raise it.
- **PUBLISHING-6** (S) waits behind an L chain in KNOWLEDGE. Split KNOWLEDGE-4 so it can go first.
- **CODECLEANUP-7 to -11** run after the CONTAINERS deletions, so files about to go are not cleaned first.

### Rows too large to hand to one worker

Split these:

- AGENTTOOLS-7, -8 and -9;
- CI-45;
- CHANNELS-2;
- LINEAGE-1;
- MASTERDATA-4;
- KNOWLEDGE-2 and -10;
- PAGEFORMAT-1, -2, -4, -7 and -16;
- TRUSTZONES-12 and -17.

## Where the work stands (end of the planning session, 2026-12-06)

For the next session to pick up. `python3 -I scripts/plan_status.py CONTAINERS` shows the same from the branches.

- **Merged into `next`:** CTRIMAGE-1 (the spike's CI half, PR #596) and CLOUDDEV-8 (the development instance on PostgreSQL, PR #597). Both reach
  `main` with the daily promotion run.
- **Ready for a batch:** `backup/ctrimage-11` (spike check S25, passed on wslc and Docker). The owner answered its CTRIMAGE-P13 to P15 on 2026-12-07:
  one relay per container for both directions (the new task CTRHOST-13, before CTRHOST-3), a run's files copied with `tar` in the run's container,
  and the relay on Linux too (CTRHOST-3 and DIRECTION changed).
- **Ready for a batch, too:** `backup/ctrimage-6` (the program rename, head cbc095710; 312 files). It carries CTRIMAGE-P16 to P20 for the owner. It
  and CTRIMAGE-4 change some of the same test files (its report lists them), so the reviewer combines them with care.
- **In progress, with a wip file to resume from:** `backup/ctrimage-4` (every suite on PostgreSQL). Done: the Runner, the Workspace, about 25
  Shared suites and the console's suite (810 tests pass on PostgreSQL and SQL Server, in 1,240 s against about 690 s on SQLite: watch the console
  job's 20-minute limit). Left, in order: the Servers suite (`SingleServerSetupTests` to fix), one clean whole Gateway run (the last one was spoiled
  by testenv's PostgreSQL crashing with Docker's default 64 MB of shared memory; `postgres` now asks for 256 MB, which a recreated container picks
  up), Build's and Sync's tests by the owner's SQLite answer, then making the branch ready. Its five defaults are approved by the owner.
- **Waiting for the owner's run:** `backup/ctrimage-7` (the test-domain lab); its run is CTRIMAGE-12, the check before a release not for testing.
- **For a session after the promotion run:** carry CLOUDDEV-P21 to P24's outcomes (accepted by the owner, recorded under each proposal in
  `planning/CLOUDDEV.md`) into `docs/cloud-dev.md` and remove the proposals.
- **Next in each lane:** A: CTRIMAGE-4, then CTRIMAGE-8. B: CTRIMAGE-6, then INSTALLER-18, CTRIMAGE-2, CTRIMAGE-9, CTRIMAGE-3. C: after CTRIMAGE-3,
  CTRHOST-1 and the rest of lane C; then phase 2 (CTRHOST-2, CTRSANDBOX-4, APPHOSTING-5, CTRHOST-8, CTRIMAGE-5), which no longer waits for the lab.
