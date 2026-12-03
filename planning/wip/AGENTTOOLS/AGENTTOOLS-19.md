# AGENTTOOLS-19: the mcp module's tools under the operations' names

Built so far:

- `McpTools` (DbDataGateway.Server/Serving/GatewayMcp.cs) names each tool `Operation.ToolName`; the old names are gone (no aliases).
- Tests renamed; new tests: `McpModuleTests.A_tool_is_called_by_its_operations_name_and_an_earlier_name_is_no_tool`,
  `GatewayCommandSurfaceTests.The_mcp_module_offers_each_operation_under_the_name_the_golden_lists_for_it`.
- Docs: DbDataGateway/README.md, docs/serving-layer.md, docs/agent-tools.md, Shared/src/DbDataKit.Operations/README.md, release notes.

Not yet: scripts/dev-mcp-tools.json regenerated from a dev instance; docs/cloud-dev.md and dev-mcp test fixtures name `gateway_list_semantic_models`.
