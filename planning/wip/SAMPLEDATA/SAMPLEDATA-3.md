# SAMPLEDATA-3 (fix): the Sample tab's route through the console's relay

Built so far:
- confirmed: `POST api/v1/projects/{p}/workspaces/{id}/store-sample` (mapped by `WorkspaceManagement`) is not in `ServerProducts.WorkspaceRoutes`,
  so the console refuses it (403) whoever signed in; the browser story fakes the relay and did not see it.

Not built yet:
- the route in the table, a relay test, a test comparing the table with the routes a real Workspace server maps.

Open questions: none yet.
Defaults taken: none yet.
