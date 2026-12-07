# CONTAINERS: handoff to the next session

Written 2026-12-07, at the end of the planning session. It replaces the section "Where the work stands" of [PHASES.md](PHASES.md), which a later
session reduces to a link here once `next` has been promoted to `main`. Updated the same day, after the three branches then in progress finished. `python3 -I scripts/plan_status.py CONTAINERS` shows the state from the branches.

## 1. Where the work is

- **Merged into `next`:** batch 23 (CLOUDDEV-8, PR #597), batch 24 (CTRIMAGE-11, spike check S25, and the owner's answers to CTRIMAGE-P13 to
  P15, PR #598). CTRIMAGE-1 (the spike's CI half) went in with PR #596. All reach `main` with the daily promotion run.
- **One batch pull request waiting for the owner's word to merge:** the rename (`backup/ctrimage-6`: the programs, release tags, packages, images
  and install folders renamed `dbdatakit-<service>`, a clean break), the tests' state engine (`backup/ctrimage-4`: `DbDataKit.Testing.State`,
  `DBDATAKIT_TEST_STATE_ENGINE`, the Runner's suite passing on all three engines) and the CI fix CI-46 (`backup/ci-46`: a Shared job with no
  projects no longer fails saving its cache). Its reviewer opened the pull request and stopped before merging; the owner says "merge #<n>". If CI
  failed for a reason in the batch, the reviewer's report names it.
- **No proposal is open.** The owner answered CTRIMAGE-P13 to P23 and CTRIMAGE-4's defaults 1 to 13 on 2026-12-06 and 2026-12-07.
- **New tasks from those answers:** CTRIMAGE-13 (the product ids renamed to the programs' names, lane B before CTRIMAGE-2), CTRHOST-13 (the relay
  carries connections opened from either end, before CTRHOST-3) and CTRIMAGE-14 (the rest of CTRIMAGE-4, last in the plan's list).

## 2. Waiting for the owner

- **The merge of the batch above.**
- **The lab run** (`backup/ctrimage-7`, then CTRIMAGE-12): when the owner has the Ubuntu machine, they build the lab and run the spike package. A
  session writes the results into DIRECTION and changes the tasks they decide. It does not hold up phases 1 to 3; it is the check before a release
  that is not for testing, and KERBEROS-2 waits for it.
- **After `next` is promoted to `main`:** carry CLOUDDEV-P21 to P24's outcomes (accepted, recorded under each proposal in `planning/CLOUDDEV.md`)
  into `docs/cloud-dev.md` and remove the proposals; reduce PHASES.md's "Where the work stands" to a link to this file.
- **CTRHOST-12, at the end of phase 1:** the owner approves the protected files' text.

## 3. Which model and effort for each task

How to read the table:

- **The session** that talks with the owner, plans and starts agents: Opus 5.5 at medium effort. Use high effort when it writes or reviews a design.
- **Workers:** Sonnet 5.5 for tasks that follow a pattern already in the code or a design already written down to the file. Opus 5.5 for tasks that
  make a new design concrete, change a security boundary, or touch many services at once. No task here suits Haiku 5.5.
- **Fable 5.2 review:** for the tasks marked, a separate review of the finished branch before it is batched, given the code and the task's row, not
  the worker's conclusions. These are the tasks where a mistake is a hole, not a bug: keys, sign-in, the sandbox, the host API's permissions.
- **Raise the effort** when a worker reports a default it took in a security area, fails the same test twice without saying why, or proposes
  splitting its task. Resume it at the next level up, or move the task to Opus.
- **The reviewer:** Opus 5.5 at medium effort; high when a batch combines branches that change the same files.
- **Starting agents at a chosen model and effort:** the owner says so in the session (the Agent tool takes `model` and `effort` only when the owner
  or these instructions ask for them; this table is that instruction).

"Can start" names tasks with nothing left to wait for once the batch above has merged; each lane runs one task at a time.

### Phase 1: on Linux

| Task | Lane | Size | Model and effort | Why | Can start |
| --- | --- | --- | --- | --- | --- |
| CTRIMAGE-8: SQLite refused as a service's state engine | A | M | Sonnet 5.5, high | configuration checks and tests across the services, on a pattern CTRIMAGE-4 sets | yes |
| CTRIMAGE-13: the product ids renamed to the programs' names | B | L | Opus 5.5, medium | a wide rename that reaches stored ids, joins and the console's keys; a clean break, no migration code | yes |
| INSTALLER-18: the quickstart joins through the join request | B | S | Sonnet 5.5, medium | the join request exists; Docker Compose adopts it | yes |
| CTRIMAGE-2: the base image, the console's and the Gateway's images | B | M | Opus 5.5, medium | every native part in one image, a user per service, the setuid check; the spike's Dockerfiles are the start | after CTRIMAGE-13, INSTALLER-18 |
| CTRIMAGE-9: the Runner's, the Workspace's and the runtime image | B | M | Sonnet 5.5, high | follows CTRIMAGE-2 | after CTRIMAGE-2 |
| CTRIMAGE-3: a host folder and a volume per service | B | M | Opus 5.5, high | moves every service's secrets, key ring, certificate and state | after CTRIMAGE-9 |
| CTRHOST-13: the relay carries connections opened from either end | C | S | Opus 5.5, high | a change to a wire framing both ends share, with concurrency; small but easy to get subtly wrong | yes |
| CTRHOST-1: the host service's program and library on Linux | C | M | Opus 5.5, high | a new program; the containers' security options are fixed here | after CTRIMAGE-3 |
| CTRHOST-9: the host joins the services it starts | C | S | Sonnet 5.5, medium | runs a command that exists | after CTRHOST-1 |
| CTRHOST-3: an endpoint per container, a key per service | C | M | Opus 5.5, high, then a Fable 5.2 review | the master key, derived keys, a new key protector kind, which caller is which | after CTRHOST-1, CTRHOST-13 |
| INSTALLER-21: a service writes its state settings from the host's | C | M | Opus 5.5, medium | first-start configuration across four services | after CTRHOST-1 |
| CTRHOST-10: state through the host | C | M | Opus 5.5, high | logins and passwords, given through standard input into each secret store | after CTRHOST-3, INSTALLER-21 |
| CTRIMAGE-10: the release builds the images and the host service | C | M | Sonnet 5.5, high | release workflow work; read `docs/ci-lessons.md` first | after CTRIMAGE-9, CTRHOST-1 |
| CTRHOST-11: the install on Linux | C | M | Sonnet 5.5, high | `install.sh` and an install test | after CTRIMAGE-10, CTRHOST-9 |
| CLOUDDEV-9: the images from a checkout, in the development docs | C | S | Sonnet 5.5, medium | documentation, with the skill `product-docs` | after CTRHOST-1 |
| CTRSANDBOX-1: sandboxed runs started by the host service | C | M | Opus 5.5, high, then a Fable 5.2 review | the sandbox's boundary moves into the host | after CTRHOST-3, CTRIMAGE-9 |
| CTRSANDBOX-2: a volume per run on Linux | C | M | Opus 5.5, high | run isolation and sealed package volumes | after CTRSANDBOX-1 |
| CTRHOST-12: the protected files' text for phase 1 | — | S | Sonnet 5.5, medium | text for the owner's approval | at the end of phase 1 |

### Phase 2: Windows

| Task | Size | Model and effort | Why |
| --- | --- | --- | --- |
| APPHOSTING-5: trusted proxies on the public listener | S | Sonnet 5.5, high | small, but it decides which client address is believed; it can start at any time |
| CTRHOST-2: the host service on Windows with wslc | M | Opus 5.5, high | wslc, Windows access lists and a virtual account, tested only in Windows CI jobs |
| CTRSANDBOX-4: runs from the containers on Windows | M | Opus 5.5, high | the run's channel across the wslc session |
| CTRHOST-8: the Windows front | M | Opus 5.5, high, then a Fable 5.2 review | HTTP.sys, Negotiate, the signed identity header: Windows sign-in for the whole suite |
| CTRIMAGE-5: the old install paths removed | M | Opus 5.5, medium | a large deletion that must keep everything DIRECTION lists under "Kept through the removals" |
| KERBEROS-2: a Kerberos account from a password | M | Opus 5.5, high | key derivation and storage; waits for the lab run |
| KERBEROS-3: SQL Server, PostgreSQL and HTTP sign in with it | M | Opus 5.5, high | |
| KERBEROS-5: Windows sign-in for people on Linux | M | Opus 5.5, high, then a Fable 5.2 review | tickets and group SIDs become a session |

### Phase 3: the ODBC proxy

| Task | Size | Model and effort | Why |
| --- | --- | --- | --- |
| ODBCPROXY-1: the proxy's read-only protocol | M | Opus 5.5, high | a new protocol with TLS pinning and read-only enforcement |
| ODBCPROXY-2: the proxy as a Windows service, x64 and x86 | M | Sonnet 5.5, high | service hosting that exists for other programs |
| ODBCPROXY-3: its configuration published by the console | M | Opus 5.5, medium | a console screen and publishing |
| ODBCPROXY-4: the Runner and the Gateway read through it | M | Opus 5.5, medium | a new connection kind in two services |
| ODBCPROXY-5: SSAS through the proxy with ADOMD.NET | M | Opus 5.5, high | moves the SSAS executor across a process boundary |

### Phase 4: hardening

| Task | Size | Model and effort | Why |
| --- | --- | --- | --- |
| CTRHOST-4: upgrades by image, with a way back | M | Opus 5.5, high | state migrations and rollback on two engines |
| CTRHOST-5: the host API versioned, the call matrix | M | Opus 5.5, high, then a Fable 5.2 review | what each container may ask of the host |
| CTRHOST-6: the event log and the host's commands | S | Sonnet 5.5, medium | |
| CTRSANDBOX-3: gVisor when it is installed | S | Sonnet 5.5, high | |
| CTRIMAGE-14: the rest of the tests' state engine move | M | Sonnet 5.5, high | follows the seam CTRIMAGE-4 built: the Servers suite, two harnesses, Build's and Sync's helpers, a check against provider types in tests, the adapter removed |
| CTRHOST-7: the waiting text into the protected files | S | Opus 5.5, medium | one change across the protected files, and the command examples revisited for the new architecture |

## 4. Rules the owner set in this session that a new session must keep

- Windows sign-in is not removed without a conversation with the owner.
- The rename is a clean break: no migration code, no compatibility messages.
- No feature is lost by accident or for good; a gap while the work moves is fine. Reorder when removing something early would cause trouble; keep
  the owner's order when reordering would cause rework.
- SQLite stays for local, single-process uses and for tests where it helps; it is not a service's state engine.
- Self-hosted CI runners on the public repository never take jobs from forks' pull requests (the lab as a CI runner is an open design, not work).
