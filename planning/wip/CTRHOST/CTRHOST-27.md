# CTRHOST-27: the Linux spike of a Linux VM for Windows

## Built so far

- `Shared/src/DbDataKit.VmKeeper`: pinned OS images (Flatcar 4757.2.5 and .6, Fedora CoreOS 45.20261118.3.1 and 45.20261201.3.2), the
  Ignition writer, the seed disk, the channel protocol, the Linux vsock connector, `IVirtualMachines` with the QEMU/KVM backend, the keeper.

## Not yet

- `dbdatakit vm ...` and `dbdatakit channel serve` in DbDataHost; tests; the CI job and its script; VM-SPIKE.md; docs/vm-keeper.md.

## Choices (each with an example)

- The guest gets the host's release through a read-only seed disk that is a plain tar archive: the keeper writes it, the guest's
  `dbdatakit-seed.service` reads it with `tar`. Example: `dbdatakit vm create ... --release dbdatakit-v1-linux-x64.zip` puts the program in
  /opt/dbdatakit on the data disk at the first boot.
- The channel carries a key the keeper gives the guest in Ignition. Example: a user on the Linux machine who opens a vsock connection to the VM
  without the key is refused, so vsock does not give root in the VM.
- The data disk is one ext4 file system at /var/lib/dbdatakit, with /var/lib/docker, /etc/dbdatakit and /opt/dbdatakit bind-mounted from
  folders on it; the host itself is unchanged.

## Open questions

None yet.
