# CONFIG-6 work in progress

Built: `StateAuditLog` in `DbDataKit.State.Api` (management and maintenance kinds, pending queue, legacy import); the Gateway's class and
`StateAuditSink` deleted; Runner, Workspace (server and `outbound set`), identity home use it; `audit` module added to the Workspace's and the
identity host's state; `FileAuditLog` deleted; docs updated.

Not yet: builds and test runs.

Choices (to the product doc):
- A maintenance entry is written at once or throws (the state endpoints undo the switch); only management entries wait in memory.
  Example: an admin turns maintenance on while the state is down: the call answers 500 and maintenance stays off.
- Pending entries are kept in memory only (10,000 at most), lost if the service stops before the state answers.
