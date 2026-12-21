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

## The environment (on record)

- srv1: Windows Server 2025 Standard Evaluation, build 10.0.26100.32230 (5.1.26100.7462 PowerShell), BIOS mode Legacy (SeaBIOS), no Secure Boot,
  no TPM, 6 vCPUs, 14336 MiB, Hyper-V role installed and running (HypervisorPresent True, `hypervisorlaunchtype Auto`), host AMD Ryzen 9 5900X.
- Host: Ubuntu 26.04, kernel 7.0.0-48-generic, QEMU 10.2.1, libvirt 12.0.0, `kvm_amd nested=1`, `svm` in /proc/cpuinfo. srv1's libvirt definition:
  `host-passthrough`, machine pc-q35-10.2, `<hyperv mode='custom'>` with relaxed, vapic, spinlocks 8191, vpindex, runtime, synic, stimer, reset,
  frequencies, and the `hypervclock` timer. `virsh domcapabilities` offers more (vendor_id, reenlightenment, tlbflush, ipi, avic, emsr_bitmap,
  xmm_input) and libvirt 12 takes `<hyperv mode='passthrough'/>`.
- srv1 is stable: no unexpected restarts, vmms Running, memory free at least 6.6 GiB at the lowest during a run with the keeper's VM at 4096 MiB.

## VBS (the owner's first experiment)

Win32_DeviceGuard, before and after the Hyper-V role, and after the keys below and a restart:

```
VirtualizationBasedSecurityStatus : 2        (msinfo32: "Virtualization-based security: Running")
SecurityServicesConfigured        : {0}
SecurityServicesRunning           : {0}
SecurityFeaturesEnabled           : {0}
AvailableSecurityProperties       : {1}      (Base Virtualization Support)
RequiredSecurityProperties        : {0}
```

The README said VBS is off in the lab. It is not, in the sense the status property has: status 2 means the hypervisor is up, which Windows reads as VBS
running with no security service (no Credential Guard, no memory integrity, no `lsaiso` process). It was 2 before the Hyper-V role too (WSL's
hypervisor). I set `EnableVirtualizationBasedSecurity=0`, `RequirePlatformSecurityFeatures=0`, `Scenarios\HypervisorEnforcedCodeIntegrity\Enabled=0`,
`Scenarios\CredentialGuard\Enabled=0`, `Lsa\LsaCfgFlags=0` and the same two under `HKLM\SOFTWARE\Policies\Microsoft\Windows\DeviceGuard`, restarted,
and the output above did not change: it cannot be turned lower while the hypervisor runs, and the hypervisor is what Hyper-V and WSL are. So the lab
is in the runners' state (the runners had "VBS running, memory integrity off"). The VBS-on comparison (memory integrity and Credential Guard
running, which needs UEFI and a virtual TPM) is the real experiment and comes after the baseline.

## Counts so far (srv1 as it is: BIOS, custom enlightenments, VBS status 2 with no service)

Keeper's VM 4096 MiB, 2 vCPUs, `check-vm.ps1` scratch copy; each run is a boot, services, sandboxed task, upgrade (stop + start), rollback
(stop + start), a final stop.

| What | Result |
| --- | --- |
| first working run (by hand, evidence: boot 167 s, services joined 67 s later, sandboxed task 30 s, upgrade and rollback kept the data, final stop 26 s, VM off) | clean, 845 s |
| 3 consecutive runs after the VBS keys and a restart | 3 of 3 clean (832, 805, 898 s; final stop 26, 29, 29 s) |
| `wslc load` of a Python image, then `wslc system session terminate`, srv1 restarted before each | 5 of 5 did not return within 420 s (load took 7 to 8 s each) |

The first attempt of the check on srv1 failed before any stop: `ssh` refused the key file (the check granted it to `Administrator`, the domain
account is `LAB\Administrator`). Fixed in `check-vm.ps1`.

## Where to resume

The 20-run loop (`C:\ctr31\loop.ps1 vbs-off20 20`, a scheduled task of LAB\Administrator, results in `C:\ctr31\results-vbs-off20.jsonl`) is
running on srv1. Next, in the owner's order: the hv_sock probe from `C:\ctr31\hv` (variants `no-channel`, `runs-30`, 8 stops each; the keeper and the
probe are from commit 82893683a, the last before the channel moved to TCP; the probe's own commit 1ef695b17 has the TCP keeper), the integration
services variants, `<hyperv mode='passthrough'/>` (lab.sh already has `HYPERV_MODE`), UEFI with a virtual TPM and VBS on (srv1 is BIOS/MBR: needs
`mbr2gpt` or a rebuilt image), then what needs the owner (Server 2022 ISO, VMware Workstation, newer kernel and QEMU).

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
