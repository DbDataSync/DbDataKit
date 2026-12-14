# CTRSANDBOX-1: work in progress

## Built so far

- nothing yet; reading the code (DbDataKit.Host, DbDataKit.Sandbox, the Runner's and the Workspace's sandbox callers).

## Plan

- Client side (DbDataKit.Sandbox): an interface for "a sandbox a service asks for runs", the launcher's client and a new client of the host's
  endpoint; a service in a host container (DBDATAKIT_HOST_ENDPOINT set) asks the host.
- Host side (DbDataKit.Host): the calls `limits`, `share` and `run` on the host API for the Runner and the Workspace; a run is a fresh volume and
  container from the runtime image, the relay as its first process, inputs and outputs copied with tar in the run's container as its user.

## Open questions

## Defaults taken
