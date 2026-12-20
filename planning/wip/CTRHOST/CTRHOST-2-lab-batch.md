# The lab's Windows batch (owner, 2026-12-20)

The work below is best built, tested or measured in the test-domain lab (`testenv/windows-domain`: `dc1` and `srv1`, Windows Server 2025 under KVM
on the owner's Ubuntu host, AMD Ryzen 9 5900). Do it in this order. Each part's results go into the product doc it names; this file is a brief and
leaves the branch with the rest of `planning/wip/` before a pull request.

## 0. Bring this branch up to date first

`backup/ctrhost-2` is about 490 commits behind `dev`. Merge `dev` into it before anything else. What changed on `dev` that touches this work:

- **PR #684 (CTRHOST-30), the Hyper-V stop hang.** On GitHub's `windows-2025` runners (Hyper-V nested in Azure VMs), Hyper-V never finished turning
  the keeper's VM off once Hyper-V sockets (hv_sock) had been opened to its guest, and more often the more were opened (0 connections: 32 of 32
  stops clean; 30 connections: 8 of 8 hung). The keeper's channel now runs over TCP on the keeper's internal switch under Hyper-V (guest
  `10.78.70.<n>:7870`, accepting only `10.78.70.1`); KVM keeps vsock. The keeper turns a VM off only once it has seen the guest down, otherwise the
  stop fails and names `--force`. `docs/vm-keeper.md` ("The channel", "Stopping the VM", "What a Windows VM needs from its machine") has the runs.
- **The same PR bounded the wslc launcher's Terminate at 60 s** (`WslcContainers.TerminateLimit`, `Shared/src/DbDataKit.Sandbox.Wslc/WslcContainers.cs`)
  and added `docs/sandbox.md`, "When a session does not end" (114 of 114 sessions ended in CI). This conflicts with the owner's direction in
  `CTRHOST-2.md` (Terminate gets 3 minutes, no call abandoned on a timeout, one linear owner). The owner's direction wins: the linear owner replaces
  that bound, and the doc section takes the lab's counts.
- **PR #681 to #683 (CTRHOST-8, 32, 6):** the Windows front, the Windows service `DbDataKit` that runs the suite in the keeper's VM
  (`dbdatakit service install`, `host.yaml` with `platform: vm`), the VM host's journal in the Application event log, and `dbdatakit config show`.
  `docs/host-service.md`, "On Windows, in the VM keeper's VM".

## 1. CTRHOST-2: continue as `CTRHOST-2.md` says

Unchanged, and first: the linear session owner, the standard scenarios' counts on 3.1.0 and 3.0.5, long-call times, then recovery. One addition from
#684's result: record, per cycle, how many connections the host process had open into the session when Terminate was called, so the wslc counts can
be read beside the Hyper-V finding (connections opened to a VM, then a teardown that hangs).

## 2. CTRHOST-31 and the lab half of CTRHOST-29: Hyper-V nested in the lab

Commit this part on its own branch, `backup/ctrhost-31`, starting from `dev`.

1. Turn on the Hyper-V role on `srv1` (a restart is fine in the lab). Keep the memory within `srv1`'s 16 GB: SQL Server takes 4 GB, so do not run a
   wslc session and the keeper's VM at the same time, and give the VM 4 GB.
2. **As the lab is:** run `DbDataHost/tests/check-vm.ps1` 20 times on `srv1` and count the stops that hang. With the TCP channel the runners showed
   none; a hang here, with no Hyper-V socket opened, is a second cause and is the most important result of this part.
3. **The hv_sock comparison:** run the probe deleted by #684, `DbDataHost/tests/probe-hyperv-stop.ps1` at commit
   `1ef695b170cf7f3f60cdcd0e3fa0749709e519cd` (still with the hv_sock channel), variants `no-channel` and `runs-30`, 8 stops each. This says whether
   the hv_sock hang belongs to Azure's nesting or to nested Hyper-V in general. Run it from a scratch copy; do not bring the probe back into the
   repository.
4. **Then CTRHOST-31's changes, one at a time, repeating 2 (and the wslc command-line repro: load a Python image, then terminate the session) after
   each:**
   1. Virtualization-based security on `srv1`: the README says the VMs boot with BIOS and no TPM, so it is off; confirm with Device Guard's status.
   2. `<hyperv mode='passthrough'/>` in `lab.sh` for `srv1`, then the host's kernel and QEMU at Ubuntu's newer series.
   3. `srv1` with UEFI firmware and a virtual TPM, virtualization-based security on, then off.
   4. A Windows Server 2022 image beside the 2025 one.
   5. The same Windows VM under VMware Workstation Pro on the same host, with "Virtualize AMD-V/RVI" on (KVM's VMs stopped while it runs). This
      is the nearest the lab gets to the owner's target, a Windows VM on VMware ESXi.
5. Results: the counts for each change go into `docs/vm-keeper.md`, "What a Windows VM needs from its machine", beside the runners' table, as the
   list of what to ask for in a Windows VM (Windows version, nested virtualization exposed, virtualization-based security). Settings that help go
   into `lab.sh` and the lab's README. Remove the CTRHOST-31 row; CTRHOST-29 keeps only the ESXi count unless the lab's VMware run covers it.

## 3. The Windows service and its front in a real domain (CTRHOST-8 and CTRHOST-32, checked by hand)

CI checks these on a runner with no domain. In the lab, on `srv1` (a domain member), on `backup/ctrhost-31` or a branch of its own:

1. `dbdatakit service install` on `srv1` with the release built from `dev`; the services join; `dbdatakit status`, `config show` and `logs` work.
2. From `dc1`, as an ordinary domain user, open the console at `https://srv1.lab.test/` through the front: Windows sign-in with Kerberos, not NTLM
   (check the ticket with `klist`), the person's user principal name and groups reach the identity home, and the client's address reaches the
   service in the signed header.
3. The front's certificate renewal and key refresh (keys every minute over the channel, certificates every hour) over a few hours with the service
   left running; restart `srv1` and check the VM and the services come back with Windows; stop the service and check the stop takes the bounded
   time and never forces the VM off; `service uninstall`.
4. The results and any steps a reader needs go into `docs/host-service.md` ("The Windows front", "On Windows, in the VM keeper's VM"); what this
   shows about Windows sign-in goes into APPHOSTING-8's row (the Identity README's steps and results).

## 4. After CTRHOST-2 merges: CTRSANDBOX-4

Runs from the Runner's container on Windows with wslc, as its row in `planning/CTRSANDBOX.md` says.

## 5. ODBCPROXY-7: Analysis Services in the lab

As its row in `planning/ODBCPROXY.md` (on `dev`) says, on its own branch `backup/odbcproxy-7` from `dev`: a fourth VM, `ssas1`, built by the lab's
Ansible, with SSAS Tabular under a domain account, CI's conformance model reset to a known state before each run, and domain groups in each role
the suite needs. The host has about 10 GB to spare with `dc1` and `srv1` running, so `ssas1` gets 4 GB; if that does not fit beside the keeper's
VM on `srv1`, run them at different times and say so in the README. Once the semantic suite passes against it from `srv1`, ODBCPROXY-5 (SSAS
through the proxy) can be checked there too.

## Not for the lab

- The open proposals CTRHOST-P59 to P64 wait for the owner; build nothing that depends on a different answer.

## Report to the owner

For each part: the counts first (stops, hangs, the setting under test), then what changed in the code and docs, then anything that needs the owner.
Name the branch and commit where each part is pushed.
