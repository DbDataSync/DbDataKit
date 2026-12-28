# WINDOWSVM: the keeper's Linux VM on Windows hosts

## Goal

The keeper's Linux VM runs and stops cleanly on every Windows host the suite targets (Hyper-V on hardware, Hyper-V nested in a Windows VM on VMware
ESXi, and the test-domain lab), and the sandboxed runs inside it use gVisor. This is low priority.

## What exists today

The VM keeper `dbdatakit vm` runs the unchanged Linux host in a VM on a Windows machine (`docs/vm-keeper.md`). Its stops are counted on GitHub's
`windows-2025` runners and in the lab (`docs/vm-keeper.md`, "What a Windows VM needs from its machine" and "The test-domain lab"). On Linux the host
runs sandboxed runs on gVisor's `runsc` where it is registered (`docs/host-service.md`, "gVisor").

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| WINDOWSVM-1 | **The keeper's VM stops on a Hyper-V like the target's.** On GitHub's `windows-2025` runners (Azure VMs running Hyper-V nested), Hyper-V left the keeper's VM between running and off for 3 to 10 minutes after its guest shut down, once Hyper-V sockets had been opened to the guest; with the channel over TCP the stops are clean on the runners and in the lab (`docs/vm-keeper.md`, "What a Windows VM needs from its machine"). Left: the same count of stops of `DbDataHost/tests/check-vm.ps1` on Hyper-V nested in a Windows VM on VMware ESXi, the primary target, and on Hyper-V on hardware; a hang there, with no Hyper-V socket opened, is a second cause the runners and the lab did not show. Why not now: low priority (owner, 2026-12-28); no runner or lab VM runs on ESXi; the nested Linux VM is the default path and the owner has the more thorough testing come with the implementation | none | S | the counts of clean stops over repeated runs of `check-vm.ps1` on ESXi and on hardware are in `docs/vm-keeper.md` (checked by hand, since no runner is either) |
| WINDOWSVM-2 | **The nested Windows hypervisor in the lab, the changes not tried.** The lab's baseline is counted (`docs/vm-keeper.md`, "The test-domain lab"). Left, each counted the same way (`check-vm.ps1` repeated): the VM's Hyper-V integration services (Shutdown, Heartbeat, Guest Service Interface) off one at a time; `HYPERV_MODE=passthrough` in `lab.conf` and the host's kernel and QEMU at Ubuntu's newer series; `srv1` with UEFI and a virtual TPM, virtualization-based security running with memory integrity, then off. Needs the owner for the kernel and QEMU (sudo). Why not now: low priority (owner, 2026-12-28); the nested Linux VM is the default path, the lab's baseline is stable, and the owner has the more thorough testing come with the implementation | WINDOWSVM-1 | M | the lab's counts for each change are in `docs/vm-keeper.md` and the lab's settings that help are in `lab.conf` (checked by hand in the lab, since no runner can run it) |
| WINDOWSVM-3 | **gVisor in the keeper's VM.** The seed disk (`docs/vm-keeper.md`, "The seed disk") carries gVisor's `runsc` with its pinned hash, and the seed installs it and registers it with the VM's container platform with `--host-uds=open`, as `install-gvisor.sh` does on Linux, so a Windows install's sandboxed runs use it by default (the host runs its runs on `runsc` where it is registered, `docs/host-service.md`, "gVisor") Why not now: low priority (owner, 2026-12-28); its branch `backup/ctrhost-40` (pull request #747) is parked. | none | S | the keeper's VM job in CI runs a sandboxed run under `runsc` in a VM made by `dbdatakit service install` |

## Proposed decisions

None.
