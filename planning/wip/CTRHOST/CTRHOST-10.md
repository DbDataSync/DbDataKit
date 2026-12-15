# CTRHOST-10 (work in progress)

Built: `dbdatakit state logins [<service>] --admin <login>` and `state reset <service> --admin <login>` on an external PostgreSQL or SQL Server
(`Shared/src/DbDataKit.Host/HostStateLogins.cs`, `ServiceHost.MakeStateLoginAsync`), the state container's logins on the same code, docs, tests
(fake, both engines, check-state.sh `admin`). Left: the SQL Server run of check-state.sh `admin` locally, then CTRHOST-4.

Choices (written into docs/host-service.md, "An external server"): `state grants` and `state password` stay beside `state logins` for
administrators who make every login themselves; the database must exist (the host does not make it); `state logins` keeps a login whose running
service holds its password; nothing changes on the server before the service has a container.
