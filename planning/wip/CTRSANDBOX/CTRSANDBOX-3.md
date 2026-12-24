# CTRSANDBOX-3 (work in progress)

Built: `DockerApi.RuntimesAsync` (GET /info); `HostRuns.ContainerRuntime` and `HostRuns.ContainerRuntimeAsync` (runsc where registered, else runc
with one warning); every run and share container gets `HostConfig.Runtime` and gVisor's process allowance; `limits` answers what a request may ask
for. The host asks once at its start (HostProgram). The runtime names are defined once (`SandboxLauncherSettings.RuncRuntime`, `GvisorRuntime`).
Docs: host-service.md, "gVisor". Tests: `HostRunsRuntimeTests` (both cases); the gVisor CI job runs the host-service hosted task under runsc.

Choice: a host-service machine gets install-gvisor.sh and gvisor.pin from the repository at the release's commit (docs); no release asset.

Left: release note, the row, resolve this file.
