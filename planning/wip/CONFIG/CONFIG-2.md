# CONFIG-2 (work in progress)

## Built so far

- `Shared/src/DbDataKit.Recovery`: the one definition of every key and certificate (`RecoveryKeys`) and kind of configuration (`RecoveryConfigKinds`);
  the report each service gives (`RecoveryReport`, built by `RecoveryReports` from `RecoverySources`); `GET /api/v1/recovery` (`RecoveryEndpoint`).
- The host API's call `config` (`HostConfigReport` in `DbDataKit.Host`): the machine and the caller's service; the console's container, every service.
- `KeyRing.DescribeActive`: the active key's protection and when it became active, without opening it.

## Not built yet

- The services' composition (Runner, Workspace, Gateway, console), the console's `GET /api/recovery`, the screens, the stories, the docs.
- Wiring CONFIG-3 (commit held, central mark), CONFIG-5 (master key rotated), CERTIFICATES-10 once each lands.

## Choices

- The host answers `config` in version 2 of its API (an open format): an image asking an older host is refused and the screen says the host did not
  report. Example: a Runner of this release under the host of the release before shows "The host service did not report the machine".
