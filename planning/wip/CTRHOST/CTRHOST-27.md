# CTRHOST-27: the Linux spike of a Linux VM for Windows

## Built so far

- `Shared/src/DbDataKit.VmKeeper`: pinned OS images (Flatcar 4757.2.5 and .6, Fedora CoreOS 45.20261118.3.1 and 45.20261201.3.2), the
  Ignition writer, the seed disk, the channel protocol, the Linux vsock connector and listener, `IVirtualMachines` with the QEMU/KVM backend,
  the keeper. Tests in `Shared/tests/DbDataKit.VmKeeper.Tests`.
- `dbdatakit vm create|start|stop|status|upgrade|rollback|run` and `dbdatakit channel listen` in DbDataHost; the host runs without ICU.
- The CI job `vm` (console workflow), one leg per system, with `DbDataHost/tests/check-vm.sh` and `fetch_os_image.py`; a sample task
  `sandboxed` that succeeds only in the sandbox.
- docs/vm-keeper.md, the host doc's mentions, two formats (`vm-record`, `vm-channel`), release notes.
- Locally under TCG (no KVM, no vsock here): Flatcar boot, seed, upgrade, rollback; Fedora CoreOS boot, labels, seed, channel listening,
  upgrade.

## Not yet

- The CI run of the job (the "Done when"); VM-SPIKE.md with the CI timings; the subject file; the proposals.

## Choices (each with an example)

- The guest gets the host's release through a read-only seed disk that is a plain tar archive. Example: `dbdatakit vm create ... --release
  dbdatakit-v1-linux-x64.zip` puts the program in /opt/dbdatakit on the data disk at the first boot. (docs/vm-keeper.md)
- The channel carries a key the keeper gives the guest in Ignition. Example: a user on the Linux machine who opens a vsock connection to the VM
  without the key is refused, so vsock does not give root in the VM. Significant (security): proposal.
- The data disk is one ext4 file system at /var/lib/dbdatakit, with /var/lib/docker, /etc/dbdatakit and /opt/dbdatakit bind-mounted from
  folders on it; the host itself is unchanged. (docs/vm-keeper.md)
- The guest's listener is the host program (`channel listen`), not a systemd socket: Fedora CoreOS's policy denies init_t listen on vsock.
- Ignition formats the data disk without mounting it: it relabels every file under a path it mounts.
- Both systems run in CI on each pull request that touches the host (two legs). Significant (cost): part of the recommendation proposal.

## Open questions

- Flatcar or Fedora CoreOS: a proposal with the recommendation.
