# RELEASES-15 (work in progress)

Built so far: `ContractGuard`, `ContractConsumer`, `ContractVerdict` deleted; `CompatibilityCheck.Check(ColumnChange...)`, transitive reads through a
broken model (`Via`), `CompatibilityCheck.Hold` (confirmations by node id, `<name>@<channel>`, name, `server:<name>`); Build's apply
(`BuildCompatibility`), the console's apply_plan and contract checks (`ConsoleDeployRuns.CheckReadersAsync`, readers from the Runner's own
lineage and the Gateways), the Gateway's channel property, the Runs tab and the contract panel.

Left: ViewDefinitions store-model fix, docs (publishing.md, lineage.md, DESIGN.md, OPEN-ITEMS.md, diagnostics.md), planning texts,
builds and tests.
