# CTRHOST-26: a host joins its services to a console on another machine

## Built so far

Nothing yet.

## Plan

- `DbDataKit.Join` (Shared/src): the join's parts a host needs without the web stack (token text and key, Ed25519 key, base64url,
  thumbprints, join-request.yaml, pinned connection) moved out of DbDataKit.Web, plus the host's join protocol and its client.
- Console: a host token (`setup invite host runner gateway:sales`, the Add a server screen's "Services on a machine"), the routes
  `POST /api/v1/join/host` (spends the token, records the machine and its key) and `POST /api/v1/join/host/token` (a fresh service
  token for a service the machine may join), the machines in the console's state, `host list` / `host forget`.
- Host: `dbdatakit join`, `console:` in host.yaml, remote joins in `serve`, management ports published, `prefix` setting.
- `pair` refused in a container the host started.
- Tests: console unit tests, host unit tests, `DbDataHost/tests/check-remote-join.sh` in the images job.

## Choices (with examples)

- The host keeps a key of its own (`host-keys/console/`, sealed like the master key with `master_key: tpm`); the console records the
  machine by its public key. Example: a Workspace added to `services:` a month later: at the host's next start it signs a request with
  that key, the console mints a 15-minute token for the Workspace, the host writes its join request.
- The token names services; a host whose host.yaml names a service the token does not is refused before the token is spent.
