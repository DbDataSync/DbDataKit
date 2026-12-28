# WINDOWSVM: the keeper's Linux VM on Windows hosts

## Goal

The keeper's Linux VM runs and stops cleanly on every Windows host the suite targets (Hyper-V on hardware, Hyper-V nested in a Windows VM on VMware
ESXi, and the test-domain lab), and the sandboxed runs inside it use gVisor.

## What exists today

The Windows service DbDataKit runs the keeper's VM on Hyper-V, with the unchanged Linux host inside it (`docs/vm-keeper.md`). Its stops are counted on GitHub's
`windows-2025` runners and in the lab (`docs/vm-keeper.md`, "What a Windows VM needs from its machine" and "The test-domain lab"); no ESXi host has been tried.
CI's open design "Self-hosted runners from the test-domain lab" (`planning/CI.md`) would give an ESXi runner; WINDOWSVM-1 and -2 are counted by hand
until it exists.

The keeper's VM runs the sandboxed runs on gVisor (`docs/vm-keeper.md`, "gVisor"). The Windows Scoop package downloads gVisor's own archive from
the address in `DbDataSandbox/src/DbDataSandbox/gvisor.pin`, checked against the pin's hash; the keeper checks it again, puts it on the seed disk,
and the seed unpacks `runsc` and its helpers onto the data disk and registers `runsc` with the VM's Docker, and a unit registers it again at each
boot. `dbdatakit status` says what the runs run on, and `check-vm.sh`, `check-vm.ps1` and `check-windows-host.ps1` require gVisor.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| WINDOWSVM-1 | **The keeper's VM stops on a Hyper-V like the target's.** On GitHub's `windows-2025` runners (Azure VMs running Hyper-V nested), Hyper-V left the keeper's VM between running and off for 3 to 10 minutes after its guest shut down, once Hyper-V sockets had been opened to the guest; with the channel over TCP the stops are clean on the runners and in the lab (`docs/vm-keeper.md`, "What a Windows VM needs from its machine"). Left: the same count of stops of `DbDataHost/tests/check-vm.ps1` on Hyper-V nested in a Windows VM on VMware ESXi, the primary target, and on Hyper-V on hardware; a hang there, with no Hyper-V socket opened, is a second cause the runners and the lab did not show. Why not now: low priority (owner, 2026-12-28); no runner or lab VM runs on ESXi; the nested Linux VM is the default path and the owner has the more thorough testing come with the implementation | none | S | the counts of clean stops over repeated runs of `check-vm.ps1` on ESXi and on hardware are in `docs/vm-keeper.md` (checked by hand, since no runner is either) |
| WINDOWSVM-2 | **The nested Windows hypervisor in the lab, the changes not tried.** The lab's baseline is counted (`docs/vm-keeper.md`, "The test-domain lab"). Left, each counted the same way (`check-vm.ps1` repeated): the VM's Hyper-V integration services (Shutdown, Heartbeat, Guest Service Interface) off one at a time; `HYPERV_MODE=passthrough` in `lab.conf` and the host's kernel and QEMU at Ubuntu's newer series; `srv1` with UEFI and a virtual TPM, virtualization-based security running with memory integrity, then off. Needs the owner for the kernel and QEMU (sudo). Why not now: low priority (owner, 2026-12-28); the nested Linux VM is the default path, the lab's baseline is stable, and the owner has the more thorough testing come with the implementation | WINDOWSVM-1 | M | the lab's counts for each change are in `docs/vm-keeper.md` and the lab's settings that help are in `lab.conf` (checked by hand in the lab, since no runner can run it) |

## Proposed decisions

None.
