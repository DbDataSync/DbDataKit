# CTRHOST-10: state through the host (work in progress)

## Built so far

- host.yaml `state.image` (additive to host/1): the host starts a PostgreSQL container `dbdatakit-state`, one network per service, makes the
  database `dbdatakit` and each service's login; the password goes into the login as a SCRAM verifier and into the service's store through
  `secret set --stdin` in its container.
- `dbdatakit state grants [<service>]` and `dbdatakit state password <service>` for an external server.
- Unit tests with a fake platform.

## Not built yet

- Docker runs of check-images.sh (four services on the host's state container) and check-state.sh (external server through the host's commands).
- Docs, formats note, release notes, planning.

## Defaults taken (to become proposals)

- SQL Server state container not built (postgres only).
- The host's administrator login for an external server not built (needs a database client in the host).
