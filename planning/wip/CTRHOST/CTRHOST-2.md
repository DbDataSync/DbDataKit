# CTRHOST-2: where the work stands

(The owner's brief follows below the line; this part is kept current.)

## Built so far

- `PlatformCalls`, `SessionStop`, `SessionStart` in `Shared/src/DbDataKit.Sandbox` with tests in `Shared/tests/DbDataKit.Sandbox.Tests`: a platform call on a
  thread of its own with a time limit, the session's clean stop order, the start with remedies, back-off and the "Windows must be restarted" notice.
- Lab tools in `testenv/windows-domain/spike-tools/`: `remedy.py` (reproduce the stuck session after a kill and try each remedy in turn); in the spike:
  `POST /spike-control/exec`, `POST /spike-control/next-session`, and `dbdatakit-spike session-flags` (a probe of the session flags
  `WSLCSessionFlagsPersistent` and `OpenExisting` through wslc's compatibility COM interface).

## The owner's direction (replaces the priority below; read first)

The stuck-session cases are recovery cases. First make the standard scenarios solid, make recovery simple and known (documented where not obvious).
Code that manages wslc must be linear and direct: part of the hangs may be self-inflicted by our own structure (Terminate on another thread, calls
abandoned on a timeout, our own concurrency and disposal instead of `using` / `await using` and async/await). No thread switching and no
multi-threaded access to the API. Startup and shutdown are straight-line code in one async function that serves requests from a simple queue. A wslc
call may take a minute or two before it errors and the error may say why: do not cut calls off at 8 s and throw that away.

Order: (1) review our wslc code first and list in this file every place that starts a thread or uses Task.Run for an API call, abandons a call on a
timeout, fires and forgets, leaves handlers/streams/containers/sessions undisposed (COM/WinRT objects freed by the finalizer), calls the API from
more than one thread, or relies on timing; (2) one linear owner of the session (`WslcSessionOwner`, IAsyncDisposable, in
Shared/src/DbDataKit.Sandbox.Wslc): one Channel request queue and one reader loop, no Task.Run, no abandoned calls, deterministic disposal order
(handlers removed, streams closed, containers stopped with SIGTERM and a timeout, deleted, session terminated and released); a watchdog may only
read a timestamp and log "call X has run N s"; the same type in the host and the sandbox launcher; a switch in the spike to use it; old tests stay;
(3) measure the standard scenarios on 3.1.0 and 3.0.5: (a) 30 cycles of start session, two service containers, a request through each, graceful
stop, start; (b) the same with S15/S17 traffic before each stop; (c) graceful restart of the host process with containers running; per cycle every
call's duration and any error with full HRESULT and message; variants A (today), B (clean order with threads/timeouts), C (linear owner), at least 5
repetitions each on both versions, counts into docs/host-service.md replacing TBD-STOP-COUNTS; (4) Terminate and session start get 3 minutes, log
their time and exact error; variant D = C plus draining the front's upstream connections to published ports before Terminate; (5) recovery stays
simple: log HRESULT and message, back off, say "Windows must be restarted"; document what works and what was tried, with counts, in a short "If a
session will not start" section; no more remedies; Persistent/OpenExisting only documented (test it after heavy use only with time left); (6) then the
rest of the brief. Report: standard-scenario numbers first, then the review of our code, then long-call times and errors, then recovery, then what is
not done. Stop any file server on 192.168.150.1 when done (none is running now).

## Review of our wslc code (step 1; each item is a place to change or justify)

Threads, Task.Run and abandoned calls
- `Shared/src/DbDataKit.Sandbox/PlatformCalls.cs`: starts a `new Thread` per call and abandons it on timeout. Replaced by the linear owner.
- `SessionStop.cs`: runs every step through PlatformCalls (threads), stops and deletes containers in parallel (`Task.WhenAll`: concurrent API calls from
  several threads), abandons Terminate after 8 s, and skips Release when Terminate "timed out" (the session object is then never disposed).
- `SessionStart.cs`: start through PlatformCalls (3 minutes, abandoned), then a second start at once after each remedy (a second concurrent start if the first is still running).
- `WslcContainers.StartSession`: PlatformCalls for `Start` (abandoned after 3 minutes); `Dispose` runs `SessionStop` with `.GetAwaiter().GetResult()`, and its
  steps run on other threads, so Stop/Delete/Terminate/Dispose are called from threads other than the one that created the session.
- `WslcSessionStart.cs`, `WslcCommand.cs`: processes with time limits (fine: they are other processes), but `WslcSessionStart` makes a session per attempt on the
  threads of PlatformCalls.
- Spike `SpikeSession.cs`: `Task.Run(() => StartSession(...))` (line ~140), `EndWithin` (`Task.Run` for Terminate/Dispose, abandoned after 60 s),
  `StartSession` under `lock (gate)` doing blocking calls (`GetAwaiter().GetResult()` for LoadImage and exec) so any caller thread may hold the API; the
  watchdog loop calls `GetImages` (API) from its own thread while checks call the API from request threads: the session is used from many threads.
- Spike `WslcHostContainers.cs` (S25): `Task.Run` for Terminate/Dispose with a limit; `Task.WhenAny(.., Task.Delay)` timeouts on exec that go on without the process.
- Fire and forget: `_ = channel.Start()` and `_ = CopyErrorsAsync(...)` in `WslcContainers.Run.StartCommandAsync` and in `WslcHostContainers` (`_ = CopyErrorsAsync`);
  both read process streams on thread-pool threads and are never awaited at disposal.

Handlers, streams, objects released by the finalizer
- `WslcContainers.Run.Watch`: handlers are removed only in the new `Detach` (called from Dispose); `RemoveAsync` and `Delete` do not call it, so a run
  removed through the launcher's normal path keeps its handlers attached until the objects are collected.
- `Run.StartCommandAsync`: the relay's output streams (`WslcReadStream`) are disposed in `CloseRelayAsync` only for the stdin/stdout pair; the standard-error stream
  wrapper (`CopyErrorsAsync`) is never disposed.
- `Run.Delete`: `started?.Dispose()` and `Container.Dispose()` run after Delete, but `Process` objects of `Container.CreateProcess` in `ExecAsync`-style calls
  are not all disposed (spike: `WslcHostContainers.Exec` creates a process and disposes only `if (owns)`).
- Spike `SpikeSession`: `Container` and `Process` objects are kept in a dictionary, handlers added with lambdas that are never removed (lines ~552, 626, 643);
  `container.Dispose()` is called on restart without removing handlers or closing streams; processes made by `Exec`/`RunAsync` are not disposed on every path.
- `Session`: `Terminated` handler (`started.Terminated += ...`) is never removed; the old `Session` is released only by `EndWithin` Dispose on a thread.
- The projection's objects are WinRT/COM; `Dispose` releases the reference deterministically, but wherever a path throws before a `Dispose` or only
  the dictionary is cleared (`containers.Clear()`), release is left to the finalizer.

Several threads and timing
- Events (`OutputReceived`, `Exited`, `Terminated`) arrive on wslc's threads and are handled with `lock`s and `TrySetResult`; the `Terminated` handler
  intentionally takes no lock because the thread that ends a session holds it (a lock-order workaround).
- Timing: `Thread.Sleep(500)` / `Task.Delay` polling in `WaitUntilServing`; `StartAsync(relay)` waits for a relay to "listen" with a time limit;
  `Checks` use fixed delays; the watchdog calls the API every 10 s.
- Our own `Dispose` of the sandbox launcher (`WslcContainers.Dispose`) is synchronous and blocks on the thread-based stop.

## Where to resume

Pushed: everything up to the commit "docs, the Windows host section (first part)" on origin/backup/ctrhost-2. Pull request 636 merged; dev is merged into this branch (0b895d23c). The spike build with the lab switches is deployed on srv1 (wslc 3.1.0): `clean-stop.on` in
`C:\ProgramData\DbDataKitSpike` selects the host's stop order, `/spike-control/exec` and `/next-session` exist, and `dbdatakit-spike session-flags`
probes wslc's session flags. Lab scratch files (bench results, built program zip) are in the session's scratchpad, not in the repository.

Lab results so far, all on wslc 3.1.0 (`remedy.py`, the checks S02 to S17 first, then the stop):
- Clean stop order (SessionStop): Terminate timed out in 3 of 3; today's graceful stop: stuck 3 of 3; a kill: stuck 3 of 3 (0x80070020 or 0x800700B7).
- No remedy freed a stuck session in any run: wslc list/terminate (as the service account and as an administrator; the old session is listed only when
  Terminate hung, and terminate returns 0 without freeing it), hcsdiag (hangs), ending vmwp (taskkill: no running instance) and wslcsession, force-stopping
  WSLService (restarts, disk still held), vmcompute (StopPending), another session name over the same storage (disk held). Only a restart of Windows frees it.
- Bisect of what leaves a session whose Terminate hangs (clean order): S02 alone, S06 to S11, S13/S14 and light traffic (1 or 20 requests direct or
  through the front) are fine (0 of 2 each); S15 alone and S17 alone hang Terminate (2 of 2 each): heavy traffic through the published ports.
- Session flags (3.1.0, probe): a session made with Persistent (1) survives the kill of its creator and `Persistent|OpenExisting` (3) reopens it in 3 ms;
  with flags None the session ends with its creator. Not yet tried after heavy use, nor on 3.0.5.

Still to do, in order: (1) done (counts above); (2) `scripts/cli-repro`-style test with wslc's own CLI
(a published port, a 1 GiB download, then terminate; `wslc --session X` does not create a session: first make it with `dbdatakit-spike session-flags create X <storage> 1 --hold`; script kept in the session scratchpad as cli-repro.ps1) for the report to microsoft/wsl;
(3) the same series on 3.0.5 (`lab.sh revert`, `lab.sh spike <zip>`, deploy the build, 3 runs each of clean, today, kill; flags probe); (4) fill TBD-STOP-COUNTS and
TBD-CRASH in docs/host-service.md (After a crash: nothing frees it, the host backs off and says Windows must be restarted; the counts), the recommendation
of the tested WSL version (dist/wsl.json says 3.1.0 now), proposed decision CTRHOST-P4 (persistent sessions through wslc's compatibility COM interface
instead of the public SDK; recommendation: ask Microsoft for the flags and build nothing now); (5) rewrite the CTRHOST-2 row in planning/CTRHOST.md to what is
left (the Windows host program, wslc IServiceContainers/IContainerProcesses, Scoop install, the CI job, gateway lab checks 1 to 9, the safe.directory
check, DPAPI master key run), delete this file, run `python3 -I scripts/checks.py --tests`.

Not done: the Windows host program itself, the sandbox-wslc.yml job that installs with Scoop, gateway lab checks 1 to 9, the safe.directory run.

---

# Brief for the lab session: CTRHOST-2, the host service on Windows with wslc

You are the worker for CTRHOST-2 in `planning/CTRHOST.md` (read its row on `dev`). You can reach the Windows lab (`testenv/windows-domain/`: `srv1`, `dc1`, `cli1`), so build and test on `srv1` directly instead of waiting for CI on every change. CI's `sandbox-wslc.yml` job is still the test that says the task is done.

Read first: `planning/ROLES.md` and `.claude/agents/worker.md`; `docs/host-service.md` (how the Linux host works: the host API, the relay, sandboxed runs); `docs/code-standards.md`; and your own `planning/plans/CONTAINERS/SPIKE.md` on `backup/ctrimage-12`, especially "What this means for the host service (from the lab)".

## Step 1: finish CTRIMAGE-12

The spike's results come first, because they change CTRHOST-2.

- On `backup/ctrimage-12`, write the results into `planning/plans/CONTAINERS/DIRECTION.md` and change the tasks they decide, as SPIKE.md's "What the results decide" says.
- Change the CTRHOST-2 row too (see "What CTRHOST-2 changes to").
- Delete `planning/wip/CTRIMAGE/CTRIMAGE-12.md`, open the pull request into `dev`, and merge it when it is green.
- The open lab items stay in CTRIMAGE-12 only if they are cheap now: the spike setting for the LDAP server, then S20 and S21 again under wslc. Otherwise write each finding into the doc of the task it belongs to (KERBEROS-3 or KERBEROS-5). Do not add new task rows.

## Step 2: build CTRHOST-2 on `backup/ctrhost-2`, from `dev` once step 1 has merged

### What CTRHOST-2 changes to, from the lab's findings

1. **Recovering after a crash.** The row's plan was to wait for the stuck session name and then restart `WSLService`. The lab showed that does not work (5 of 5 runs on 3.0.5, 4 of 5 on 3.1.0).
   - Try these in the lab, in order, after S02 to S17 have used the session:
     - list and end the old session with wslc's own command line: `wslc system session list`, then `wslc --session <name> system session terminate`. Run them as the service's account and as an administrator, and record what each sees (sessions live in a COM server per user, so an administrator may not see the service's session). Run the terminate as a separate process with a time limit;
     - end the old session's `vmwp.exe`;
     - stop `WSLService` by force;
     - start under a new session name, keeping the services' volumes;
     - open the existing session with `WSLCSessionFlagsOpenExisting`, through WSL's internal session-manager interface (`CreateSession` / `CreateSession2`). The public SDK's `WslcCreateSession` always passes `WSLCSessionFlagsNone` (`src/windows/WslcSDK/wslcsdk.cpp` in microsoft/WSL), so this means calling that interface ourselves. Find where the flag is defined, and test it on the versions you test (3.0.5 and 3.1.0), not only on WSL's master branch. Microsoft does not support that interface for outside callers and may change it, so build this remedy only if it is clearly the most reliable one, and say so. Either way, add a request for the flag in the public SDK to the draft report to microsoft/wsl.
   - Why the name stays taken, as far as WSL's code shows (not yet tested): when the process is killed, Windows releases its reference to the session. The session's destructor then calls `Terminate` and waits for the termination to complete. If that wait never finishes, the name stays taken.
   - Build the first remedy that recovers reliably, and record the counts in `docs/host-service.md`.
   - If none works, the host stops retrying in a tight loop and backs off. It then shows "Windows must be restarted" on the console's posture page and in the event log. It never restarts Windows by itself.
   - **Nothing in wslc cleans up after a crash.** As far as WSL's code shows (master branch; check it on the versions you test), a session ends only when it is terminated, when its VM exits on its own, or when its last reference is released. When the process that made it dies, WSL aborts only the call in progress. The SDK's `Timeout` setting is the start-up timeout (how long WSL waits for the container engine in the VM), not an idle timeout. wslc's own idle timeout (`IdleTimeoutSec`, 30 s by default, not set by the SDK) stops only the VM: the session and its name stay, and the next call starts the VM again. So recovery is the host's job at its next start, with the remedies above, and every wslc call the host makes has a time limit and runs where a hang cannot block the host.
   - **The order of a clean stop.** Today no code stops a container cleanly before the session ends. The sandbox launcher's `Dispose` (`WslcContainers.cs:287`) force-deletes the runs' containers and then calls `Terminate`. The spike's `StopAsync` releases the session with its containers still running. The host service, and the launcher's `Dispose`, follow this order:
     1. Remove the event handlers on every open process stream and container, and close those streams (standard input, output and error of each process, the relays included).
     2. Stop each container with `SIGTERM` and a timeout (`WslcStopContainer`), so the services finish their writes to the state database.
     3. Delete the containers.
     4. `Terminate` the session, on a thread of its own with a time limit, then release it.

     Networks and volumes are left in place; they are not part of the stop. In the lab, compare how often `Terminate` hangs (after S02 to S17, as in the S04 runs) with this order and with today's, and write the counts into `docs/host-service.md`. The order is used whatever the counts show.
   - **The other wslc problems seen in CI and the lab**, which the host has to survive:
     - `Terminate` sometimes never returns (4 of 9 spike runs on CI; the second session's end in 1 of 3 lab runs on 3.0.5 and 2 of 3 on 3.1.0). The session then stays running with its disk attached.
     - `WSLService` cannot stop while such a session exists (`StopPending`), so restarting it is no remedy, and only restarting Windows clears it.
     - The first start after a `WSLService` restart can block for about two minutes on COM activation (`0x80080005`; 2 of 3 on 3.0.5, none of 3 on 3.1.0).
     - `wsl --shutdown` does not end a wslc session.
     - A container filling the session's memory can make the whole VM stop answering, and every object of that session then fails with `0x80010108`. The host treats that as the session's end and starts a new one.
     - On CI, a wslc call sometimes waited for good and the runner stopped answering (7 of 74 dispatches of one branch).
     - The probe running as a service under a local account, with its session storage in that account's profile, hung every time; storage in its own folder worked. Keep the session's storage under `C:\ProgramData\DbDataKit\WslcData`.
     - A port proxy on a published port stops the session from starting (`0x8007271D`) and leaves a `wslcsession` process per attempt.
     Each of these goes into `docs/host-service.md` with how the host handles it, and into the draft report to microsoft/wsl.
2. **Installing WSL.** Scoop's install does what the lab did by hand:
   - turns on `Microsoft-Windows-Subsystem-Linux` and `VirtualMachinePlatform`;
   - installs the tested WSL MSI, whose version is defined once and is the same one the start-up check compares against;
   - says a restart is needed when it is.
   - No `winget`.
3. **Ports.** Published ports listen on `127.0.0.1` only, and other machines come in through the front (CTRHOST-8). The host never puts a port proxy on a published port, because that stops the session from starting.
4. **Host loopback stays off; the gateway network is the way to the outside.** Reaching a Windows service on the same machine (a local SQL Server, the ODBC proxy) is not built into CTRHOST-2 itself:
   - The gateway network (CTRHOST-25, `network: gateway` in host.yaml) is built and tested on Docker on Linux, and is being merged into `dev`. Each service sits on internal-only networks; its one route out is the egress sidecar `dbdatakit-egress` (nftables plus dnsmasq, the only container with NET_ADMIN), which resolves and forwards only the names and ports on that service's `outbound` list, the machine's own ports marked `host` among them. Read `docs/host-service.md`, "The gateway network".
   - Its part "On Windows (wslc)" lists what the gateway needs from wslc and lab checks 1 to 9 (whether the session uses NAT or Consommé, whether a wslc network can route through a container, nftables in wslc's kernel, and the rest). Run them in the lab and write the results there; that is the part of CTRHOST-25 still open, along with Podman.
   - If the checks show the gateway can run on wslc, the Windows host offers `network: gateway` as Linux does. If they show it cannot, report it with your recommendation (for example, the host relaying named Windows ports).
5. **Memory.** wslc does not stop a container that uses more memory than the session has. Watch each container's memory, and restart a container that goes over its budget, as the row already says.
6. **`safe.directory`.** Before building it, run the spike on wslc to check the Gateway's `config/` repository in its host folder.
7. **Host folders are slow for small files** (1.4 s to write 500 files, against 0.1 s on a volume). Use volumes for anything with many small files. Keep a host folder only where Windows has to see the files.
8. **WSL version.** Test on both 3.0.5 and 3.1.0; 3.1.0 fixes the two-minute block when `WSLService` restarts. Make whichever you recommend the tested version, and say why.

### Rules

- There are no keys or passwords in environment variables or files. The master key is protected by DPAPI for the machine (`HostMasterKey`), and a service's secrets go through its own `secret set --stdin`.
- The suite has no stable release yet, so add no compatibility code.
- Shared code goes under `Shared/src`. Use the existing `IContainerProcesses` and `DbDataKit.Sandbox.Wslc`; do not build a second container interface.
- Never skip a test, and never raise a CI time limit.
- Commits start with `CTRHOST-2:`. Push every commit as soon as it is made, and keep `planning/wip/CTRHOST/CTRHOST-2.md` up to date. Merge `dev` into your branch whenever `dev` moves.
- Decide the choices the task leaves open and build what you recommend. Fix what you find in this task; add no task rows or proposals for follow-up work. Only a choice the owner has to make (security posture, something promised publicly) comes back, with your recommendation.
- A report to microsoft/wsl is a public post: draft it for the owner, and do not post it.
- Done when: a job of `sandbox-wslc.yml` installs with Scoop and the four services answer their health checks. Report the branch, the commit and that run.

This brief is a wip file, so `dev` cannot take it. Delete it from `backup/ctrimage-12` together with CTRIMAGE-12's wip file. Start `backup/ctrhost-2` with it as `planning/wip/CTRHOST/CTRHOST-2.md`, and keep that file as the task's work in progress.
