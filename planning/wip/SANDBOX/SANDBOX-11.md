# SANDBOX-11: the sandbox launcher on Windows over wslc (work in progress)

## Built so far

- nothing yet; started from origin/next 4b8cac77e.

## Plan

1. `DbDataKit.Sandbox`: the launcher drives a container platform through an interface (Docker's API on Linux, wslc on Windows); a caller is
   an account read from the connection (uid and gid on Linux, SID on Windows); the protocol runs over a stream, so a named pipe serves it on Windows;
   run folders and shares get Windows access lists; the client connects to a named pipe.
2. `DbDataKit.Sandbox.Wslc` (Windows): one wslc session kept running, a fresh container per run.
3. `dbdatakit-sandbox` on Windows: a Windows service under `NT SERVICE\DbDataSandbox`, its install, the WSL policy values.
4. Tests in `.github/workflows/sandbox-wslc.yml` on windows-2025; docs.

## Open questions

## Defaults taken
