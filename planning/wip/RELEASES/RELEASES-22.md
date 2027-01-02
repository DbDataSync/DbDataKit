# RELEASES-22 (in progress)

Built: the model loader reads `replication:`; the package records `rendered/replications.json`; the Workspace resolves references through `workspace.yaml`; the preflight compares the bindings (SlotBinding protocol call).

Not yet: docs, schema, the web editor, the tests.

Choices:
- The reference makes the model `kind: mapped`; its name, columns and grain come from the mapping. Example: `replication: erp-sync/erp/orders` with `connections: [warehouse]` declares `dbo.orders` with the mapping's columns.
- A fan-out mapping whose targets name different tables is an error.
- A run learns the connection name another package's slot is bound to in its own channel (SlotBinding), never an address or login.
