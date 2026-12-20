# CTRHOST-30 (work in progress)

Built so far:
- `DbDataHost/tests/probe-hyperv-stop.ps1` (records the runner image, Windows build with UBR, the Azure host, CPUID 0x40000002, CPU, VBS, HVCI): makes the keeper's VM as check-vm.ps1 does, stops it N times, the first with the keeper's settings,
  then with one setting changed; records per stop clean / hang / turned off / other, with the machine's CPU, Windows build, VBS and HVCI.
- `.github/workflows/vm-hyperv-stop-probe.yml`: a matrix of 13 variants on windows-2025, and one table in the run's summary.

Not yet: the runs, the table in docs/vm-keeper.md, the CTRHOST-29 row, the keeper change if a setting helps, removing the probe.

Choices:
- The probe's later starts are Start-VM, not `dbdatakit vm start`, since the keeper's start turns the virtual TPM on again. Example: in the
  no-tpm job, stop 1 is with the TPM, stops 2-4 without it.
- With the shutdown integration service off, Hyper-V cannot ask the guest to shut down, so the guest runs `systemctl poweroff` itself first.
- The VSS integration service is varied too ("each integration service").

Run 1 (50595412701, the variant applied after a first stop with the keeper's settings): 13 first stops with the keeper's settings, 12 hung,
1 clean; no hung VM was off after 20 minutes, so no job reached its variant's stops (only time-sync off, once: hang). With console=ttyS0 the
serial output stops mid-line during systemd's shutdown (lvm2-monitor), before the kernel's last line. Every runner: VBS running, HVCI not
running, image win25-vs2026 20261213.340.1, Windows 26100.34034; AMD EPYC 7763 / 9V74 / 9V45 and Intel Xeon Platinum 8573C; 13 Azure hosts.
Run 2: the probe defines the VM with the variant before its first start (the keeper's start stops at a loopback port it refuses, after it
defines the VM), two jobs per variant, a hang ends the job after 5 minutes.
