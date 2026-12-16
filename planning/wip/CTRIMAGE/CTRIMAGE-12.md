# CTRIMAGE-12: work in progress

The owner's first run of the test-domain lab (`testenv/windows-domain/`), started 2026-12-13 on the owner's Ubuntu 26.04 machine (24 threads, 31 GB,
KVM, nested virtualization on). The fixes below are the ones the run needed so far; the lab is not built yet.

## Built so far (fixes the run found)

- `packer/windows-server.pkr.hcl`, `packer/guest/install-guest-tools.ps1`: the build hung for hours after the first provisioner. The virtio guest tools
  installer resets the network card, which cuts the WinRM connection of the command that runs it, and Packer waits for an answer that never comes. A
  first try that started the installers from the WinRM session in a hidden process did nothing, since the session's child processes end with it. The
  installers now run as a one-shot scheduled task (SYSTEM), the command returns at once, a `windows-restart` after a 4-minute pause reconnects, and a
  last step prints `C:\lab\guest-tools.log` and fails when no QEMU service exists. The Server Core image built in 25 minutes this way (both MSIs exit
  0, `QEMU-GA` running); the Desktop image built too.
- `ansible/roles/base`, `roles/sql_server`, `requirements.yml`: `win_firewall_rule` is in `community.windows`, not `ansible.windows`; both roles used
  the wrong name, and `community.windows` joins the requirements.
- `ansible/roles/wsl/tasks/main.yml`: a fresh Server 2025 has `Microsoft-Windows-Subsystem-Linux` and `VirtualMachinePlatform` off, and then `wsl.exe` is a
  stub that answers "not installed" to `wsl.exe --install --no-distribution` (srv1, build 26100.32230, updates not installed). A new first task turns
  both features on and restarts when Windows asks. Not run yet.

## Open questions

- Answered by the run (2026-12-14): with both features enabled and the VM restarted, `wsl.exe --install --no-distribution` and `wsl.exe --status` on srv1
  still answer "The Windows Subsystem for Linux is not installed" (the inbox `wsl.exe` is a stub). The role needs `wsl_msi` (WSL 3.0.5 is the latest release:
  `https://github.com/microsoft/WSL/releases/download/3.0.5/wsl.3.0.5.0.x64.msi`, 368 MB), which downloads inside the VM.
- A hang of the Windows Update script on the first image (the first stuck build) was first blamed on the updates, but the log shows it was the guest
  tools step. Windows updates are untested: the images in the owner's pool were built with `WINDOWS_UPDATES=false`.

## Defaults taken

- The owner's copy of `lab.conf` (not in the repository) has smaller sizes than `lab.conf`: `IMAGE_DISK_GB=60`, dc1 60 GB, srv1 100 GB and 14336 MB, to
  keep the lab inside the owner's disk and memory. Example: preflight on a 31 GB machine with the VMs at 18.4 GB passes.
- The pool is outside the default path, so the owner gave `libvirt-qemu` execute permission on the folder above it (`setfacl -m u:libvirt-qemu:x
  /mnt/data`); without it the VM's disks cannot be opened. Example: `lab.sh create` failed with "Permission denied" for `dc1.qcow2` until then.

## Answered by the owner (2026-12-14)

- The owner agreed to the WSL download: `roles/wsl/defaults/main.yml` sets `wsl_msi` to the WSL 3.0.5 x64 MSI of the `microsoft/WSL` release, which
  srv1 downloads itself (368 MB).
- The SQL Server installer's download step (`roles/sql_server`) ran `installer.exe /Action=Download ... /Quiet` for about 50 minutes with no connection and no
  media. The installer's own log (`C:\Program Files\Microsoft SQL Server\160\SSEI\LogFiles\`) says why: the installer the default link
  (`go.microsoft.com/fwlink/p/?linkid=2215158`, `SQL2022-SSEI-Dev.exe`, modified 2025-01-29, version 16.2211.5693.3) fetches is "no longer supported": Microsoft's
  manifest requires 16.2607.0.1 or newer, and the installer shows that as a window that `/Quiet` never closes. The SQL Server 2022 Developer link is dead.
  A first try added `/IAcceptSqlServerLicenseTerms` to the download command (the owner agreed to the licence); it was not the cause and is reverted.
  Open: which edition and which installer the lab uses now (see the owner's answer).

## The run's result so far (2026-12-14)

- The lab built on the owner's machine: both images (Server Core 25 minutes, Desktop Experience about the same, `WINDOWS_UPDATES=false`), `lab.sh create`,
  `provision` (dc1 and srv1, `failed=0`) and the snapshot `clean`. `spike.ps1` has not been run in it yet.
- The SQL Server 2022 Developer installer link is expired (see above), and `winget` on Server 2025 fails to open its package index (`0x8a15000f`, the log
  names `PreIndexedPackageSourceFactory`); the `sql_server` role now installs SQL Server Express from its full package `SQLEXPR_x64_ENU.exe` (settings
  `SQL_SERVER_PACKAGE` and `SQL_SERVER_PACKAGE_URL` in `lab.conf`). The owner asked for `winget`; this is a default taken because it does not work here.
- Updates (`WINDOWS_UPDATES=true`) are still untested.

## The spike's results (2026-12-15)

Recorded in `planning/plans/CONTAINERS/SPIKE.md`, "What the lab found (domain)". The results files are in the owner's lab folder (`results-2026-12-15/`).
- `lab.sh create` now reserves the address of a VM added to a lab whose network exists (`cli1` started on a DHCP address and was unreachable); the
  `cli1` of the owner's `lab.conf` has the features `sql_server,iis_windows_auth` and 4096 MB, so the spike's SQL Server and IIS checks run against another machine.
- Open: the soak (days), S23 (needs a Linux machine with Docker in the domain), the spike has no setting for the LDAP server (the 500 in S21 and the LDAP failure in S20 most likely follow from reading LDAP by the domain's name; the
  same package under Docker passes with the domain controller named): a package change, then S20 and S21 again in wslc.

## wslc 3.0.5 and 3.1.0 (2026-12-16)

Recorded in `planning/plans/CONTAINERS/SPIKE.md`, "wslc 3.0.5 and 3.1.0 compared (lab)". `srv1` is left on wslc 3.1.0 (installed over 3.0.5), with the spike
installed; the other two VMs and the `clean` snapshots are on 3.0.5. Defaults taken: 3.1.0 is a pre-release, and the owner asked for the test.
