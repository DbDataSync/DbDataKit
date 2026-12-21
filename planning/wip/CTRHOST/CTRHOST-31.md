# CTRHOST-31 (and the lab half of CTRHOST-29): Hyper-V nested in the lab

Branch `backup/ctrhost-31`, from `dev`. Lab: `/mnt/data/dbdatakit-lab/lab`, machine `srv1` (192.168.150.20), Windows Server 2025 Standard Evaluation
build 26100, under KVM on an AMD Ryzen 9 5900, `host-passthrough`, nested on.

## Setup done on srv1 (each is a change to the lab VM)

- libvirt snapshot `ctr31-base` (srv1 shut off, taken before anything else; `clean` is the 3.0.5 base).
- Hyper-V role and management tools installed (`Install-WindowsFeature Hyper-V -IncludeManagementTools`), restart.
- PowerShell 7.4.7 (MSI) and Python 3.12.8 installed for `check-vm.ps1` (`#Requires -Version 7.4`, `fetch_os_image.py`).
- `C:\ctr31`: the check's inputs, built on the host from this checkout: images archive (`docker save` of the console, Gateway, Runner, runtime and
  postgres:17), the host's Linux release zip, the keeper's win-x64 build (self-contained, since srv1 has no .NET), the sample package, and
  `repo\` (the check, `HyperVHang.psm1`, `fetch_os_image.py`, `os-images.json`). Served from the host with `http.server` on 192.168.150.1:8099.
- The loop (`loop.ps1`, scratch, not committed) runs a scratch copy of `check-vm.ps1` with the VM's memory 4096 MiB instead of 6144 and records a
  line per run in `C:\ctr31\results-<label>.jsonl` and the free memory every 20 s.

## Counts

(filled in as the runs finish)

## Where to resume

Setup done; first single run in progress.

## Added by the owner (coordinator message, 2026-12-20), to do beside the list above, each with counts

1. VBS: state on srv1 first (Win32_DeviceGuard, msinfo32). Found: status 2 "Running" with no service configured or running, "Base Virtualization
   Support" available, BIOS mode Legacy, no Secure Boot; the hypervisor is loaded for WSL/Hyper-V. Make it off (registry EnableVirtualizationBasedSecurity=0,
   Credential Guard/LSA flags, restart), confirm not running, then the full set as the baseline (20 check runs, hv_sock probe variants, wslc repro).
   Later UEFI + vTPM with VBS on for the comparison.
2. The keeper's VM integration services: 20 runs with Shutdown disabled, Heartbeat and Guest Service Interface as separate variants, then enabled; which
   are on by default; stop time; what the keeper's "seen the guest down" check sees. The wslc session's VM is made by HCS: no switch.
3. Nested virtualization checked and fixed in lab.sh before the counts count (kvm_amd nested, svm exposed, hypervisor running in srv1, hyperv passthrough,
   else explicit enlightenments one group at a time, hypervclock); ESXi equivalents in docs/vm-keeper.md's list.

## Found while setting up

- check-vm.ps1 granted the ssh key to `$env:USERNAME` (`Administrator`), which on a domain-joined machine is not the domain account that runs the check:
  ssh refused the key as too open. Fixed to the account with its domain (WindowsIdentity.Name).
