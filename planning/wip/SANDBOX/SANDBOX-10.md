# SANDBOX-10 (work in progress)

## Built so far

- the launcher prototype and its tests in `Shared/tests/DbDataKit.Sandbox.Tests` (the same project, csproj and solution lines as sandbox-1, so
  the branches merge cleanly); 26 tests pass on Docker 29 as root and as an account in the docker group; 25 of 26 on rootless Podman 4.9 on
  cgroup v1 (the limits are ignored there)
- CI: the Linux leg of `_shared.yml` requires Docker; a ci-lessons section
- measured by hand: start times (runc, gVisor ptrace, Podman rootless), the warm container and its cleaning

## Not built

- the findings in planning/SANDBOX.md, "What the launcher spike found"; the wslc research; the proposal SANDBOX-P4

## Open questions

## Defaults taken

- the sandbox account in the prototype is 65534 (nobody) and the run's folder is opened to every account (0777): a real launcher needs its own
  account or root to give the folder to a dedicated sandbox uid
