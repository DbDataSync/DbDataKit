# SAMPLEDATA-3 (fix): the Sample tab's route through the console's relay

Built so far:
- confirmed: `POST api/v1/projects/{p}/workspaces/{id}/store-sample` (mapped by `WorkspaceManagement`) was not in `ServerProducts.WorkspaceRoutes`,
  so the console refused it (403) whoever signed in; the browser story fakes the relay and did not see it. Added (viewer, as the server checks).
- found by the new general test: the Workspace's outbound list (`GET /api/v1/outbound`, `POST /api/v1/outbound/check`, `PUT /api/v1/outbound`,
  the card on the Workspaces page, from TRUSTZONES-14) was not relayed either. Added with the roles `OutboundApi` checks (viewer, admin, admin).
- `ConsoleWorkspaceTests`: the four routes in the fake server and the route theory; the table count 45 -> 49.
- `WorkspaceRelayTableTests`: builds a real Workspace server, and fails when a mapped `/api/v1/` route is neither relayed nor named as not relayed,
  and when a row of the table is a route the server does not map.

Not built: nothing left.

Findings outside this task (reported, not changed):
- the Runner's outbound card (`Shared/web/runner`, same TRUSTZONES-14 commit) calls `/api/v1/outbound`, which `ServerProducts.RunnerRoutes` does not
  list, so it is most likely refused through a real console too.
- `ConsoleAuditTrail` skips a relayed POST whose last segment is `sample`, not `store-sample`; a Sample tab click is recorded as `relay.write`.

Open questions: none.
Defaults taken: the routes left unrelayed on purpose, named in the test with why: `GET /api/v1/info`, `GET /api/v1/projects/{project}`,
`POST /api/v1/state/move`, and `/api/v1/operations/*`.
