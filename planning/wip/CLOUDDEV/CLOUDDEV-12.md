# CLOUDDEV-12: approvals from the session's chat (work in progress)

## Built so far

- `scripts/dev-instance.sh approvals | approve <id> | deny <id>`, through new modes of `scripts/dev-mcp.py` (`--approvals`, `--approve <id>`,
  `--deny <id>`), which reuse its loopback-only, certificate-pinned requests. Every request goes without credentials: the console in development mode
  takes it as the development administrator. The MCP client's token is never sent (the console refuses it on these routes too).

## Not built yet

- the test (fake console with an inbox), the live run against the instance, docs/cloud-dev.md.

## Defaults taken

- `approvals` also lists, and `approve`/`deny` also answer, the steps of the Gateway's `mcp` module (the end user's tools of
  `dbdatakit-dev-gateway`), read through the console's relay the way the console's Approvals page reads them. Example: the session calls
  `dashboard_draft` on `dbdatakit-dev-gateway`; `approvals` lists its id as `dashboard_draft on the gateway's mcp module (<server>)`, and
  `approve <id>` runs it. The task row names only the console's route; without this, the Gateway end user's writes cannot be approved from a cloud
  session either.
