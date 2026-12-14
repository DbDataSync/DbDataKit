# CTRHOST-5 (work in progress)

## Built so far

- Nothing yet: reading the host API code (`Shared/src/DbDataKit.Host/HostApi.cs`, `Shared/src/DbDataKit.Secrets.Store/HostKeyProtector.cs`,
  `Shared/src/DbDataKit.Sandbox/HostSandboxClient.cs`).

## Plan

- Host API version 2 (calls `health`, `logs`); the host answers versions 1 and 2; a client falls back to version 1 against a host that speaks 1.
- The call matrix as one table in `HostApi`, tested call by call and service by service.
- `dbdatakit <command it does not know>` runs `dbdatakit-console <command>` in the console's container; the answer is checked text, never run.

## Open questions and defaults

(none yet)
