# CTRHOST-28: the Windows pass of the VM spike

## Built so far

- A probe workflow (`.github/workflows/vm-hyperv.yml`, run on pushes to this branch) that shows what GitHub's Windows Server 2025 runner allows:
  the Hyper-V role and its WMI API, the Host Compute Service.

## Not yet

- Everything else of the row.

## Choices

## Open questions

- Can the Hyper-V role be turned on in CI without a restart?
