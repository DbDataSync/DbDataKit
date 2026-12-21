# CTRHOST-34: the host as a container, the proof (work in progress)

## Built so far

Nothing yet: the plan below.

## Plan

- `dist/images/Dockerfile.host`: Ubuntu with systemd-creds and the TPM libraries, the self-contained program in /opt/dbdatakit.
- `HostContainerSpec` (DbDataKit.Host): the host container's definition made from host.yaml, created through `IHostContainers` (Docker's API).
- `dbdatakit host install|wrapper|health|handover|platform`; serve in a container: JSON log lines, relay copied into `<folders>/relay`, the lock
  waited for, a ready mark for the platform's health check, the record `<folders>/host/`, the control socket for a handover, the channel listener.
- `journal` in a container reads the container's log through the platform's API (follow, since, after a cursor).
- CI: the job `host-image` (Docker: install, platform restart, crash, wrapper with and without a host, handover, refused handover, journal; rootful
  Podman's podman-restart.service), and a phase of `vm` (the host image in the VM, `vm run` through its channel, the SELinux label).

## Findings and choices

- Podman 4.9 (Ubuntu 24.04): podman-restart.service starts only containers whose policy is `always` (`--filter restart-policy=always`), and
  Podman treats `unless-stopped` like `always`. A host container with `unless-stopped` would not come back at a boot.
