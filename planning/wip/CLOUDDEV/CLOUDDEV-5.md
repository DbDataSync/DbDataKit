# CLOUDDEV-5: the development MCP forwarder

Built: scripts/dev-mcp.py (stdio MCP server), scripts/dev-mcp-tools.json (made from a running instance), scripts/check_dev_mcp_tools.py, .mcp.json,
dev-instance.sh start makes .dev/console-token and .dev/run/console.sha256, tests.

Defaults to become proposals: the console's token is an MCP client's, not .dev/token; the list is made from a running instance (goldens hold no
schemas) and pinned to the goldens by checksum; server tools named `<op>_on_<service>`; the Gateway module's tools prefixed `gateway_`.
