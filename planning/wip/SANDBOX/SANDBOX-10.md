# SANDBOX-10: wslc on GitHub's Windows Server 2025 runner

## Built so far

- `.github/workflows/sandbox-wslc.yml`: a first job that only discovers what the runner has (wslc, WSL, virtualization). It also runs on pushes to
  `backup/sandbox-10` while the check is being built; that trigger leaves before the branch is ready.

## Not built yet

- the probe program, the service under a local account with a profile, the service under a virtual account, the policy check, the results in
  `planning/SANDBOX.md`.

## Open questions

## Defaults taken
