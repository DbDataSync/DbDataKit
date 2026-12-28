# CTRHOST-41 (work in progress)

Built so far:
- The profile `Shared/src/DbDataKit.Host/dbdatakit-container.apparmor`, embedded in the host's program; `dbdatakit container apparmor` prints it.
- install.sh writes and loads it on Podman with AppArmor.
- The host names it on every container it starts (services, state, vault node, egress sidecar, sandboxed runs) where Podman reports AppArmor.
- `dbdatakit check` starts a short container under it and reports Podman's error or a refused signal.
- `dbdatakit-runner runs cancel <run id>`, for the CI check to cancel a running task.

Not built yet: docs, the CI job on Ubuntu with rootful Podman.

Choices:
- The host's own container keeps Podman's default profile: it runs without no-new-privileges, so its processes are not stacked.
  Example: `podman exec dbdatakit sh -c 'sleep 9 & kill $!'` works today.
- install.sh writes the profile only on Podman with AppArmor; on Docker it writes nothing.
