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
