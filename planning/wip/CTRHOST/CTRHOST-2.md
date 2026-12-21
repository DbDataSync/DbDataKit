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

## Where to resume (current)

Interim (3.1.0): variant C (linear stop) with a 256 MiB download through the front and through the published port before each stop: run 1 of 5
completed 10 of 10 cycles with no hang (terminate 0.6 to 1.3 s). The threaded stop (B) hung Terminate every time after S15/S17. Wait for the other runs.
Also fixed (own commit): a relay's channel must stop writing before its streams close (`RelayChannel.CloseOwnedAsync`; used by the launcher's
`Run.CloseRelayAsync`, the spike's host channel and `WslcSessionOwner.OwnRelay`), test `An_owner_ends_the_channel_s_writing_before_...`; add it to the
review list as a self-inflicted order problem (Close frame written into a closed pipe).

Built and pushed: `WslcSessionOwner` (one queue, one loop, straight-line start and stop, a watchdog that only reads a timestamp) and `WslcLinearStop`
in Shared/src/DbDataKit.Sandbox.Wslc; the sandbox launcher's `WslcContainers` now starts and ends its session directly (no PlatformCalls, no thread,
each step logged with HRESULT and message). `SessionStart` calls the start directly. Still in the tree for the lab comparison and to be DELETED after
the measurements: `PlatformCalls`, `SessionStop` (variant B, used by the spike's `clean-stop.on`) and their tests; then fix docs that name them.
Spike switches on srv1 (files in `C:\ProgramData\DbDataKitSpike`): none = variant A; `clean-stop.on` = B; `linear-stop.on` = C; with
`drain-front.on` = D (the front's proxy configuration is emptied and 3 s allowed before the stop).
Lab harness: `testenv/windows-domain/spike-tools/cycles.py <label> <A|B|C|D> <cycles> <runs> [--heavy MB]` (a run ends at the first stuck cycle).
Running (3.1.0, started in the background by `cyc310.sh` in the session scratchpad): heavy-traffic runs 5 x cycles(10) for C, A, D, B, then plain 30-cycle
runs 2 x for C and A. Results land in the scratchpad `bench/cycles-w310-*.jsonl`; if the scratchpad is gone, rerun with the same commands.
Next: read those counts; switch srv1 to 3.0.5 (`lab.sh revert`, `lab.sh spike <zip>`, deploy the build as in deploy3.ps1: zip of the published
program folder over `C:\ProgramData\DbDataKitSpike\program`, and `C:\spike\spike.ps1`) and repeat; fill TBD-STOP-COUNTS and TBD-CRASH ("If a
session will not start" section) in docs/host-service.md; the 0-of-9 remedy table (remedy.py runs); delete PlatformCalls/SessionStop; CTRHOST-P4;
run `python3 -I scripts/checks.py --tests`; delete this file when ready.
Not done: the Windows host program, the Scoop install, the CI job, gateway lab checks 1 to 9, safe.directory, persistent-session test after heavy use.

## Reproduction attempts (interim)

Baseline: today's stop (variant A: Restart-Service, session released); wslc 3.1.0; srv1 restarted before every attempt; one traffic piece alone per attempt
(`dbdatakit-spike client piece --name P`, driven by `testenv/windows-domain/spike-tools/recipes.py`); "stuck" = the new process's session does not
start within 120 s (0x800700B7). Counts are stuck / attempts.
- control, no traffic (`none`): 0 / 2.
- S15 pieces: signed request through the front plus forged header through it 0 / 2; unsigned request to the published port 0 / 2; forged header to the published port 0 / 2.
- S17 pieces: gRPC-framed stream through the front (HTTPS, h2) 0 / 2 and straight to the h2c port 0 / 2; 256 MiB over HTTPS/h2 through the front 1 / 2;
  256 MiB over HTTP/1.1 through the front 1 / 2 (so far); 256 MiB straight from the published port: running.
- aborted download (8 MiB read, then dropped) through the front 0 / 2 and straight 0 / 2; client holding a keep-alive connection open at the stop 0 / 2.
- 50 concurrent downloads of 16 MiB (half through the front, half straight): 2 / 2 stuck.
Next: `many` split into many-front, many-direct and many-h2 with counts of 10 and 50, five attempts each, then a control that passes 5 of 5; then the
CLI-only repro (`cli-recipe.ps1`: a container in a session made by the wslc compatibility call, two published ports, the same client, `wslc system
session terminate` with a 180 s limit) to see whether wslc alone hangs; then the best recipe on 3.0.5.

Update: 256 MiB straight from the published port 1 / 2. **50 concurrent downloads of 16 MiB (half through the front, half straight): 7 / 7 stuck**
(2 in the first run, 5 of 5 in the confirmation); at the stop `Get-NetTCPConnection` showed 50 Established and 50 TimeWait on the published ports
(the control has none). The control (no traffic) is 0 / 2 so far; running now: control x3 more, many-direct@50, many-front@50, many@10, many@4 (x3 each).

Counts since the last note (3.1.0, variant A stop, srv1 restarted before each attempt, stuck / attempts):
- control, no traffic: 0 / 5 stuck (5 of 5 pass).
- 50 concurrent downloads of 16 MiB, each on its own connection: half through the front and half straight 5 / 5 stuck (7 / 7 with the first run);
  all 50 through the front 3 / 3; all 50 straight from the published port (no front) 2 / 3.
- fewer connections: 10 concurrent 0 / 3, 4 concurrent 0 / 3. So the threshold lies between 10 and 50 concurrent downloads; the stop found 50
  Established connections on the published ports in the stuck runs.
- 256 MiB single download: through the front HTTP/1.1 1 / 2, HTTPS/h2 1 / 2, straight 1 / 2.
Because the stuck state also arises without the front (straight traffic), the front is not required. The CLI-only repro (cli-recipe.ps1 through cli.py) is
next; the first try of cli.py found srv1 restarting (its reboot wait is being fixed).

CLI-only repro (3.1.0): wslc's own command line, a stock python image (`python -m http.server`, one published port, a 16 MiB file), 50 concurrent
`curl.exe` downloads, then `wslc system session terminate` with a 180 s limit, no code of the suite anywhere (`cli-recipe.ps1`, `cli.py`; the image
is a `docker save` of mirror.gcr.io/library/python:3-alpine loaded with `wslc load`). Attempt 1: terminate TIMEOUT after 180 s (hung); the 50 downloads
all succeeded in 2 s, 53 connections in TimeWait afterwards. More attempts and the control (no downloads) are running.

CLI-only repro, progress (3.1.0; stock python image, curl.exe, `wslc system session terminate` with a 180 s limit; no code of the suite):
- 50 concurrent 16 MiB downloads (python:3-alpine `http.server`): terminate hung 3 / 3 (all 50 downloads succeeded in 2 s).
- one single request: terminate hung 1 / 1 (the `stop` of the container took 10.5 s: python under `sh -c` ignores SIGTERM).
- load of the image tar and nothing else (no container): terminate hung 5 / 5. So `wslc load` itself, or what it leaves, hangs the session's end. This
  confounds the runs above (each began with a load). The control `wslc images` then terminate (no load): exit in 0.7 s, 1 / 1.
- Next (running): the image loaded once beforehand and kept in the session's storage, so an attempt has no load: no container (control), container with
  no request, one request, 50 concurrent downloads, 3 each.
Note: the probe cannot open wslc's own default session (name reserved: 0x80040607), and wslc's own `terminate` is the only way to end it.

CLI-only counts since the last note (3.1.0; hung = `wslc system session terminate` not back in 180 s; srv1 restarted before each attempt):
- no load, no container (control): 0 / 3 hung. A container with a published port and no request: 0 / 3. One request: 0 / 3.
- 50 concurrent curl.exe downloads of 16 MiB against the python container (no load in the attempt): 3 / 7 hung (2 of 3, then 1 of 4).
- `wslc load` of the 54 MiB python tar and nothing else: 5 / 5 hung (and 3 / 3 with a container and 50 downloads after it, 1 / 1 with one request).
So the smallest recipe found is an image load; the 50 downloads hang about 4 of 10 times on their own.

Result of the reproduction work (3.1.0 and 3.0.5): smallest recipe = `wslc load --input <tar>` then `wslc system session terminate`: hangs 5 / 5 on 3.1.0
(and does not return in 900 s) and 5 / 5 on 3.0.5; control without load returns 3 / 3 on each version. 50 concurrent downloads with no load: 3 / 7 hung on 3.1.0,
0 / 3 on 3.0.5. Through the SDK and our service: 50 concurrent downloads leave the session stuck 7 / 7 (front on the path) and 2 / 3 (straight). Draft report:
planning/plans/CONTAINERS/WSL-REPORT.md section 0. srv1 is now on wslc 3.0.5 from the `clean` snapshot (no spike installed; C:\lab has cli-recipe.ps1 and
python.tar); to return to 3.1.0 install the 3.1.0 MSI (dist/wsl.json) and the spike package. Not yet asked: does an SDK `LoadImage` (our service's own load) leave
Terminate hanging; the earlier SDK runs loaded images only at the first start, and their stuck cases came after traffic.

## Current task (owner, 3.1.0 only)

srv1 is back on wslc 3.1.0 (the MSI of dist/wsl.json installed, spike package reinstalled, my build deployed over its program folder; no 3.0.5 runs any more).
Tests, each cell at least 5 attempts, srv1 restarted before each, stuck = next session not started in 120 s, log of Terminate in the service log:
1. SDK LoadImage of C:\lab\python.tar after the session started (`recipes.py`, recipe `load`), then today's stop (A) and the linear stop (C); control none.
2. `many@50` (50 concurrent downloads, half front, half straight) with stop C and D (A was 7 / 7 stuck).
3. If any is stuck with the linear stop, say so plainly: wslc alone leaves the session unable to end; list which parts of our code matter (front, stop order,
   threading, load at start) with counts. Running now: `recipes.py s1 5 load/A load/C` (results `/tmp/bench/recipes-s1.jsonl`, not in the repository).

Result 1 (3.1.0, SDK `LoadImage` of the 54 MiB python tar after the session started, then the stop; stuck = next session not started in 120 s):
stop A (today's) 4 / 5 stuck; stop C (linear, `WslcLinearStop`) 3 / 5 stuck. Control (no load): A 0 / 5 (earlier run), C pending (`recipes.py s3`).
In the C attempts that were not stuck, terminate took 0.7 s; the stuck ones were stuck after the stop (the new process: 0x800700B7 / 0x80070020).
So the load hang is in the SDK path too, and the linear stop does not avoid it. Running: `s2` (many@50 with stops C and D, 7 each), then `s3` (control none/C and none/A, 5 each).

Result 2 (3.1.0, 50 concurrent downloads, half through the front and half straight, then the stop): A 7 / 7 stuck (earlier), **C (linear stop) 7 / 7 stuck,
D (linear stop after the front's upstream clients were closed and 3 s allowed) 7 / 7 stuck.** In the C and D runs the service log shows every step before
Terminate finishing (stop of both containers 0.3 to 0.6 s, delete, release) and then no line for `terminate` at all: Terminate itself did not return
(there is no time limit on it in the linear stop), the service stayed in Stop Pending, and the next session found its name or disk held (0x800700B7 / 0x80070020).
So wslc alone leaves the session unable to end after this traffic; neither the stop order, nor the threading (the linear stop has none), nor the front
(draining it first, and straight-only traffic stuck 2 / 3 before) changes it. Control none/C running (`s3`).
Control none/C: 0 / 5 stuck (terminate 0.6 to 1.3 s). Together with none/A 0 / 5 (earlier): both stops pass the control 10 of 10.
srv1 is left on wslc 3.1.0 with the spike installed (service DbDataKitSpike, build with the lab switches; `recipes.py` needs it). No file server of mine is running.

## Persistent session (owner's direction: the session stays alive outside our service, the service joins it)

Tried on 3.1.0 with the compatibility COM interface (`dbdatakit-spike session-flags`; `--storage-mb`, `--memory-mb`, `--boot-ms` now settable):
- Persistence itself works: a session created with `Persistent` (1) stays listed (`wslc system session list`) after its creator process is killed
  (3 of 3 creators killed), and a new process reopens it with `Persistent|OpenExisting` (3) in 2 to 3 ms: 10 of 10 reopens, each by a new process that was then killed.
- BUT the session my code creates is not usable: every call into it, ours (`OpenContainer`) and the CLI's (`wslc --session pers images`, `load`), answers
  `E_FAIL` (0x80004005, "Unspecified error") after 2.5 s, with the VM running (Hyper-V-Compute shows the compute system). Larger storage (256 GB), 4 GB memory
  and a 120 s boot timeout changed nothing. The SDK's own sessions work with the same settings as far as the IDL shows, so something the SDK or the service
  sets that my hand-written call lacks is missing (the CLI's default session `wslc-cli-<user>` is made by the service-side `EnterSession`, and its name is
  reserved: reopening it gives 0x80040607). Not found yet; needs either the exact settings (read the service source for what a started session needs) or
  creating the session through `IWSLCSessionManager.EnterSession`/`CreateSession` of wslc.idl.
- So tests 1 to 3 of this request (stress after a kill and reopen, a 2-hour soak, what ends a persistent session) are NOT run: they need a working persistent session.
  Also: the SDK's `Session` cannot adopt a session made another way, so joining it means calling the compatibility COM interface for every container, volume,
  network and process call (a second API surface behind one interface, `ISessionProvider`).
Design notes for the host (unchanged by the result): create when `OpenExisting` finds no session (the error then is the "not found" one, to be recorded), otherwise
reopen; compare each running container's labels and configuration fingerprint with what the host wants and recreate only a mismatch; containers keep running while
the host is upgraded; storage under `C:\ProgramData\DbDataKit\WslcData`. 

## Clean shutdown attempts (CLI-only recipe, 3.1.0, srv1 restarted before each attempt; hung = `wslc system session terminate` not back in 180 s)

- Baseline `wslc load --input python.tar` then terminate: 2 / 3 hung (the load took 0.5 to 0.9 s, the image was already there). Control (no load): 0 / 3 hung.
  (Earlier on the same build: 5 / 5 hung, and one terminate did not return in 900 s.)
- A guest `sync` after the load (`wslc run --rm python:3-alpine sync`, waited for): 5 / 5 hung.
- `wslc images` after the load: 5 / 5 hung.
- A settle delay after the load before terminating: 2 s 5 / 5 hung, 30 s 3 / 3 hung, 120 s 3 / 3 hung.
So neither a guest sync, nor a listing, nor waiting two minutes lets Terminate return; the flush hypothesis is not supported (the image was already present, so
nothing new was written, and the hang is as likely with 120 s of idle).
Lab settings: Defender real-time monitoring was ON with no exclusions at the start (`Get-MpPreference`: DisableRealtimeMonitoring False, no exclusion paths or processes).
- Defender exclusions (the CLI session's folder `%LOCALAPPDATA%\wslc`, `C:\ProgramData\DbDataKitSpike\WslcData`, `C:\ProgramData\DbDataKit\WslcData` and the extension `vhdx`): load then terminate hung 4 / 5.
- Defender real-time monitoring off (`Set-MpPreference -DisableRealtimeMonitoring $true`), the exclusions still in place: hung 4 / 5.
Defender settings on srv1 were restored afterwards (real-time monitoring on, no exclusions, no extension; confirmed with `Get-MpPreference`).
So nothing tried makes terminate return: not a guest sync, a listing, a settle delay up to 120 s, Defender exclusions, nor real-time protection off. (3.1.0 only.)
srv1 state: wslc 3.1.0, the spike service DbDataKitSpike set to Disabled (set it to Automatic before the SDK runs), wslc's default session holds the python image,
`C:\lab` holds python.tar and the lab scripts; a non-functional persistent session `pers` is gone after a restart.

## Part 1 counts with the connections at Terminate (3.1.0, the service logs "Connections into the session's published ports as the stop begins")
- 50 concurrent downloads, linear stop: 3 / 3 stuck; connections at the stop: 25 Established and 25 TimeWait (the front's upstream pool and the clients').
- SDK `LoadImage`, linear stop: 2 / 3 stuck; connections at the stop: none. So the load hang is not about open connections; the traffic hang comes with 25 open ones.
- control, linear stop: 0 / 3; connections: none.

## 3.0.5 counts so far (linear stop; recipes.py s5): control 0 / 5 stuck, SDK LoadImage 5 / 5 stuck, 50 concurrent downloads 5 / 5 stuck.
Running (3.0.5): `recipes.py s6 5 load/A many@50/A none/A` (today's stop), then `cycles.py` plain 30 cycles for C and A.

## Where to resume (current, lab batch part 1)
Done: part 0 (dev merged, #684's 60 s bound replaced by the linear stop, docs/sandbox.md "When a session does not end" and docs/host-service.md "What the lab measured" and
"If a session will not start" written, PlatformCalls/SessionStop deleted), clean-shutdown cells (none helps), per-run connection counts at Terminate (3.1.0: 25 established
+ 25 time-wait in the traffic runs, none in the load runs). Left: the 3.0.5 column of the docs table (from s5, s6 and the cycles), the 30-cycle plain counts on both
versions with connections per cycle (cycles.py; 3.1.0 had 50 / 50 per variant before the owner stopped it), the graceful restart of the host process (each cycle of the
harness restarts the service gracefully, so the plain cycles are that scenario), long-call times (a CLI terminate did not return in 900 s once; the SDK's linear stop has no
limit and logs nothing while it has not returned), then release srv1: set `DbDataKitSpike` to Automatic or remove it (`spike.ps1 remove`); Defender is as found; say it is on
wslc 3.0.5 and needs a restart if a stuck session is left.

## srv1 state log (part 1 / lab batch)
- Restored from the `clean` snapshot to wslc 3.0.5 for the 3.0.5 counts; spike package reinstalled with `ansible-playbook` directly (lab.sh refuses the newer lab.conf
  feature `ssas_client`), my build deployed over its program folder, the spike service Automatic. Running `recipes.py s5 5 none/C load/C many@50/C` (3.0.5).
  To return to 3.1.0: install the MSI of dist/wsl.json (see wsl31.ps1 steps in this log) and restart. Defender settings: original (real-time on, no exclusions).
  No Windows feature changes were needed on srv1 so far.

## srv1 RELEASED (lab batch part 1 finished)
srv1: wslc 3.0.5 (from the `clean` snapshot), restarted just now, no VM running (vmwp 0). The spike service `DbDataKitSpike` is installed but Stopped and set to Disabled
(`Set-Service DbDataKitSpike -StartupType Automatic` brings it back; `C:\spike\spike.ps1 remove` removes it); `C:\lab` holds python.tar and the lab scripts; wslc's default session holds
the python image. Defender: real-time monitoring on, no exclusions (as found). No Windows feature was changed on srv1. A restart is not needed. Part 2 may use srv1.
Counts of part 1 are in docs/host-service.md ("What the lab measured"): 3.0.5 control 0 / 5, SDK LoadImage 3 / 5 (today's) and 5 / 5 (linear), 50 concurrent downloads 4 / 5 and 5 / 5; plain
cycles 30 / 30 with each stop. Not done: heavy traffic cycles (the 50-download runs are the heavy case), a Terminate with a 3-minute limit through the SDK (the linear stop has no limit;
the CLI runs used 180 s and 900 s), part 1's recovery code beyond `SessionStart` (no new remedies by the owner's direction), the Windows host program, the Scoop install, the CI job.
