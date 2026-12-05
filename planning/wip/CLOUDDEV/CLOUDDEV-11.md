# CLOUDDEV-11 (work in progress)

Built so far:
- scripts/dev-gateway-mcp.py: the stdio MCP server dbdatakit-dev-gateway (.mcp.json), the Gateway's mcp module as the end user; --end-user-token;
  --write-tools. It reuses scripts/dev-mcp.py's helpers (loaded as a module), and dev-mcp.py's Forwarder gained target()/NAME/INSTRUCTIONS/WHAT.
- scripts/dev-instance.sh start makes .dev/gateway-end-user-token while the Gateway runs.
- scripts/check_dev_mcp_tools.py checks scripts/dev-gateway-mcp-tools.json too.
- Tests: scripts/tests/test_dev_gateway_mcp.py, two more in test_dev_instance.py.

Not done yet:
- scripts/dev-gateway-mcp-tools.json is a placeholder made from the list before CLOUDDEV-10; make it again from a live module (--write-tools).
- docs/cloud-dev.md, planning/CLOUDDEV.md.

Defaults taken:
- The end user is a service account (development-end-user, viewer and author), made with the Gateway's `identity` commands, not a person.
