# TRUSTZONES-14: the Runner's outbound list through the console's relay (fix)

Built so far:

- Confirmed: `ServerProducts.RunnerRoutes` has no row for `GET /api/v1/outbound`, `POST /api/v1/outbound/check` or `PUT /api/v1/outbound`, so
  `ServerProducts.Relayable("dbdatarunner", "GET", "api/v1/outbound")` is false and the console answers 403 to the Outbound list card of the
  Runner's Packages page, whoever signed in.

Not built yet:

- the three rows (viewer, admin, admin: the roles `OutboundApi` checks);
- `RunnerRelayTableTests`: a real `RunnerServer` built, not started, its `/api/v1/` routes against `RunnerRoutes` both ways;
- any further gap that test finds.

Open questions: none yet. Defaults: none yet.
