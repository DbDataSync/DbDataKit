# Draft: wslc reliability report for microsoft/WSL

A draft for the owner to read, correct and post. Nothing here has been sent. Each part below is written to be one issue, or one part of an issue,
with what to run, what happened and what was expected. The numbers are from the lab (`testenv/windows-domain/`: Windows Server 2025 24H2 build
26100.32230, 6 processors, 14 GB, no Windows updates, Defender on) on WSL 3.0.5 and 3.1.0 (a pre-release); the counts are in
`docs/host-service.md`, "After a crash" and "What wslc does that the host handles".

How we use wslc: a Windows service under a virtual account (`NT SERVICE\DbDataKitSpike`) keeps one wslc session through the C# projection
(`Microsoft.WSL.Containers` 3.0.5) with the session's storage in a folder of its own, two service containers, a volume each made with
`WslcCreateSessionVhdVolume`, and a network. The service is started by the service manager at boot and restarted five seconds after it ends.

## 0. The smallest repro: `wslc system session terminate` never returns after `wslc load`

Only wslc's own command line and a stock image; nothing else of ours runs. On a fresh Windows Server 2025 (24H2, build 26100.32230, 6 processors, 14 GB,
restarted before each attempt), wslc 3.0.5 and 3.1.0:

```
docker save mirror.gcr.io/library/python:3-alpine -o python.tar     (on another machine; wslc pull fails over a remote session)
wslc load --input python.tar          -> Loaded image: mirror.gcr.io/library/python:3-alpine   (7 s; 0.6 s when the image is already there)
wslc system session terminate         -> does not return
```

Counts (hung = no return within 180 s; one attempt with a 900 s limit did not return either):
- `load`, then `terminate`: 3.1.0 5 of 5 hung (and the 900 s attempt); 3.0.5 5 of 5 hung. Without a load, on 3.0.5: nothing 3 of 3 returned, 50 downloads 3 of 3 returned.
- `wslc images` (no load), then `terminate`, and nothing else: returns in 0.7 s, 3.1.0 3 of 3.
- a container with a published port and no request, `stop`, `remove`, `terminate` (no load in the attempt): returns, 3 of 3. One request: returns, 3 of 3.
- 50 concurrent `curl.exe` downloads of 16 MiB from `python -m http.server` in the container, then `stop`, `remove`, `terminate` (no load in the attempt): hung
  3 of 7 on 3.1.0, although all 50 downloads finished in 2 seconds. At the stop 53 connections were in TimeWait on the published port and none were established.
Things that do not help (3.1.0, the same recipe): a guest `sync` in an ephemeral container after the load 0 of 5 returned, a `wslc images` after the load 0 of 5,
a wait before terminating of 2 s 0 of 5, 30 s 0 of 3, 120 s 0 of 3; Windows Defender exclusions for the session storage and `.vhdx` 1 of 5 returned, with
real-time protection off as well 1 of 5 returned (the baseline returned 1 of 3 and 0 of 5 earlier). The load itself took under a second each time.
After the hang `wslc system session list` still lists the session (`wslc-cli-admin-Administrator`), `wslc images` is answered, and only a restart of
Windows ends it. The same service of ours, through the SDK, ends its session without a hang after S02 to S11 and a single request, and hangs after 50
concurrent downloads (7 of 7 with a Windows front on the path, 2 of 3 straight from the published port).

## 1. A session whose process ended keeps the machine from starting a session of that name or on that disk

Run: start the session, use it (load images, make volumes and a network, start and exercise two containers: the checks S02 to S17 of
`Shared/tests/DbDataKit.Containers.Spike`), then end the service's process: either `Restart-Service` (the service releases the session object with
`Dispose`) or `Stop-Process -Force`.

Seen: the next process's `CreateSession` with the same name fails with `0x800700B7` (already exists), or with `0x80070020` (sharing violation:
`Failed to attach disk '...\storage.vhdx' to WSL2: The process cannot access the file because it is being used by another process`), on every attempt
for as long as the machine runs. The old session's `vmwp.exe` is still alive; `taskkill /f` answers "no running instance"; `wslc system session list`
does not list the old session to the administrator or to the service's account (it lists only the new attempt); `hcsdiag list` and `hcsdiag kill` do
not return; `sc stop WSLService` leaves it in `StopPending` and ending its process starts a new one that cannot free the disk; `sc stop vmcompute`
stays in `StopPending`. Only a restart of Windows frees it. The state arises only after the session was used for a few minutes: the same steps right
after the session started, with nothing in it, leave nothing behind.

Expected: ending the client of a session, or releasing it, ends the session or leaves it where a client can reach it again; at the least, a way to end
it from outside (the numbers are in `docs/host-service.md`).

## 2. `Terminate` does not return

Seen: in about 4 of 9 runs on a hosted runner and in lab runs on both versions, `Terminate` of a session in use never returns; the session keeps its
VM and its disk. `WSLService` cannot then stop. Ending the containers first (stop, delete) and closing every process stream before `Terminate`
changes how often (the counts are in `docs/host-service.md`).

## 3. The public SDK cannot open a session that exists

`WslcCreateSession` always passes `WSLCSessionFlagsNone` to `IWSLCCompatSessionManager::CreateSession`
(`src/windows/WslcSDK/wslcsdk.cpp`, 3.0.5 and 3.1.0). The interface already takes `WSLCSessionFlagsPersistent` (the session stays active after its COM
reference is released) and `WSLCSessionFlagsOpenExisting` (open the session if the name is in use). Called directly with a hand-written COM client
(after `CoSetProxyBlanket` with the impersonation level), on 3.1.0: a session made with `Persistent` stays listed after its creator process was
killed, and `CreateSession` with `Persistent | OpenExisting` returned it at once (3 ms, against 32 ms for a new session); with flags `None`, ending the
creator ended the session. Request: a way in the public SDK to pass these two flags, and a call to open an existing session by name. That would
let a host service survive its own crash without ending the containers.

## 4. `wsl --shutdown` does not end a wslc session

`wsl --shutdown` returns and the session keeps running (3 of 3 runs on each version). Restarting `WSLService` ends it.

## 5. The first start after `WSLService` restarts can block for about two minutes

COM activation of the session manager fails with `0x80080005` for about two minutes (2 of 3 on 3.0.5; none of 3 on 3.1.0).

## 6. A container that fills the session's memory

A container that allocates more than the session's memory (5 GiB in a 4 GiB session) is not stopped; the VM's memory rises to its limit, and the host
sees the session's calls fail with `0x80010108`. wslc limits only the whole VM, and the cgroup of a container shows `memory.max` as `max`. Request: a
memory limit per container.

## 7. A port proxy on a published port stops the session from starting

With `netsh interface portproxy` listening on a port the session publishes (`0.0.0.0:18492`), every start fails with `0x8007271D` and leaves a
`wslcsession` process behind (24 after 15 minutes). Removing the proxy fixes it.

## 8. A session's storage in a service account's profile hangs

A session started by a service under a local account, with its storage in that account's profile, hung every time; the same session with its storage
in a folder of its own worked.

## 9. A wslc call that never returns

On a hosted runner, 7 of 74 dispatches of one branch stopped because a wslc call waited for good. Every call the host makes has a time limit
because of this.

## 10. Request: Persistent and OpenExisting in the public SDK

The public SDK always passes `WSLCSessionFlagsNone`. Because a session whose last reference is released is terminated, and `Terminate` after an image load
or after many concurrent connections to a published port does not return (above), a host service that restarts or crashes cannot keep its session. Please
let `WslcCreateSession` take the existing `Persistent` and `OpenExisting` flags, and add a way to open a session by name. Counts from the lab (3.1.0): an
SDK `LoadImage` after the session started left it unable to end 4 of 5 times with the usual stop and 3 of 5 with a straight-line stop; 50 concurrent
downloads through published ports left it unable to end 7 of 7 times with each of three stops; the controls ended in under 2 s 10 of 10 times. Through the
compatibility interface a `Persistent` session stayed listed after its creator was killed 3 of 3 times and `Persistent|OpenExisting` reopened it 10 of 10 times in
3 ms; the session made that way answered every call with `E_FAIL`, so what a valid session needs from its creator should be documented.
