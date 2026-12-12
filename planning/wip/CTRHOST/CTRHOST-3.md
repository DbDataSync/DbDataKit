# CTRHOST-3: work in progress

## Built so far

- Services: `HostKeyProtector` (kind 4) and `HostApiProtocol` in `DbDataKit.Secrets.Store`; `KeyProtectors.ForService` in
  `DbDataKit.Secrets.Windows` replaces the eight places that chose DPAPI by operating system.
- Host: `HostMasterKey` (a key ring in `<folders>/host-keys`, DPAPI on Windows), `HostApi` (the `key` call), `HostEndpoints` (a relay per
  container, started with Docker's exec), `DockerContainerProcesses`, the relay program `DbDataHost.Relay` beside `dbdatakit` in `relay/`,
  `dbdatakit key export|import`.

## Not built yet

- tests, docs, formats.json, ui-editors, release notes, proposals.

## Defaults taken (to become proposals)

- The relay is mounted from the host (read-only `relay/` folder at `/host/relay`), so the host speaks one framing version.
- The endpoint is named to the service by the variable `DBDATAKIT_HOST_ENDPOINT` (an address, no key).
- The host API is JSON lines.
- The master key is a key ring in `/etc/dbdatakit/host-keys`; `systemd-creds` not built.
