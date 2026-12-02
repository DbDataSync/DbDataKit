# AGENTTOOLS-10: work in progress

## Built so far

- Nothing yet: the design is read (the module's tools, `GroupStoreApi`, the operations library, `MapServerOperations`, the Workspace's pattern).

## Plan

- `GatewayOperations` (DbDataGateway.Server/Serving): the module's tools as operations, noun first (`semantic-model list|describe|query`,
  `view list|validate`, `entity-model list|describe`, `entity-row list|write`, `dashboard draft`, `report draft`, `layout add`, `view pin`).
- The module keeps its protocol, approvals and tool names; each of its tools runs its operation through the Gateway's pipeline.
- The management API maps the operations with `MapServerOperations`, recorded with `ServerOperationAudit`.
- `GroupStoreApi` gets role-free paths for what the operations call; the routes keep their role checks.

## Open questions

## Defaults taken
