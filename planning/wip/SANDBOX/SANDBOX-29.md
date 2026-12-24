# SANDBOX-29 (work in progress)

Built: `install-gvisor.sh` registers runsc with `--host-uds=open`; the gVisor CI job runs the hosted-task probe of `SandboxedTaskTests` under
runsc; `docs/sandbox.md`, "gVisor", says what the flag allows. Fixed beside it: `runsc --version | head -n 1` under pipefail could stop the
script silently (SIGPIPE); it reads with `sed -n 1p`.

Checked locally: the probe passes under runsc with the flag and under runc; under runsc without the flag it fails with "Connection refused".

Left: resolve this file, remove the row, clear references in CTRSANDBOX and CTRHOST.
