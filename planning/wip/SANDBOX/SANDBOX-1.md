# SANDBOX-1 (work in progress)

## Built so far

- Research of MXC from the NuGet package 1.1.0 (nuspec, LICENSE.md, README.md) and the repository github.com/microsoft/mxc (docs, source) at df29980.
- Bubblewrap checked on Ubuntu 24.04 (kernel 6.18): as root and as an ordinary account; under systemd units with the suite's hardening; in the
  suite's container image (`mcr.microsoft.com/dotnet/aspnet:10.0`, user 1654) with Docker's defaults and relaxed settings; start cost measured.

## Not built yet

- The Linux test in CI (`Shared/tests/DbDataKit.Sandbox.Tests`), the CI step that installs Bubblewrap.
- The findings written into planning/SANDBOX.md, "The sandbox"; the proposal; the Windows 11 manual check.

## Open questions

(none yet)

## Defaults taken

- The Linux test is a C# test project under `Shared/tests`, not a repository-check script: SANDBOX-2's tests of `DbDataKit.Sandbox` continue in it,
  and the Shared job already allows user namespaces on Linux. Example: a person changing `DbDataKit.Sandbox` later runs `dotnet test --project
  tests/DbDataKit.Sandbox.Tests` from `Shared/`.
