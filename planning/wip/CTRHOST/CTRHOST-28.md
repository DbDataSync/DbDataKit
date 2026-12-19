# CTRHOST-28: the Windows pass of the VM spike

## Built so far

- `HyperVVirtualMachines` (WMI), `HyperVLayout` (names, addresses, Ignition pairs, guest files), `HyperVSocketConnector`, `FixedVhd`,
  `WindowsAccess`; `GuestPlatform` so the guest's disks, network and data file system differ per platform; Flatcar's Hyper-V image pinned.
- `vm status` prints the VM's address (Hyper-V) and where its console is.
- `DbDataHost/tests/check-vm.ps1`, run by the branch's workflow `vm-hyperv.yml` (to move into dbdatakit-ci.yml as `vm-inputs` and `vm-hyperv`).
- The GitHub Windows Server 2025 runner has the Hyper-V role on already (probe run 50516080243).

## Not yet

- A green run of check-vm.ps1; the doc section "Hyper-V on Windows"; the findings in VM-SPIKE.md; moving the jobs into dbdatakit-ci.yml.

## Choices

- Significant (proposal): the master key is sealed to the VM's virtual TPM by the host's own `master_key: tpm`, the TPM's key protector made
  by Windows' local guardian, instead of a DPAPI-protected key handed over the channel at boot. Example: an administrator copies the VM's folder
  to a laptop; the data disk holds the sealed key, which opens only with the TPM state in the VM's definition on the first machine.
- The VM is defined once and kept (the vTPM's state lives with it); each start sets size, console, disks and the boot order.
- Start at boot is Hyper-V's own (AutomaticStartupAction "start if it ran"), so no Windows service of the keeper runs at boot.
- From this machine the guest is reached at its address on the switch; published ports are NAT mappings for other machines (Windows NAT does
  not forward the loopback address).
- The key protector comes from Windows PowerShell's HgsClient cmdlets (an inbox tool, run as a process like qemu-img on Linux).

## Open questions

- Does the client's address arrive through Windows NAT (needs a second machine: the lab)?
