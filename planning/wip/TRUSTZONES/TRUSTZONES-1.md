# TRUSTZONES-1: work in progress

## Built so far

- `ConsoleLinks` writes both sides of a link (the Runner group's `gateways` in `runner.yaml`, the Gateway group's new `gateway/link.yaml`,
  format `gateway-link/1`) and a policy rule for each direction (runner -> gateway `data, lineage`; gateway -> runner `runs`).
- `ConsoleGroupLinks`: link, unlink, read, default link at a group's first join, links removed when a server is forgotten.
- Operations `server link` (moves a Gateway group), `server unlink`, `server link-list`; routes `POST /api/instances/unlink`, `GET /api/instances/links`.
- Monitoring rows for a group with no partner and a link that is not whole; the Servers page lists links with Unlink.
- `ConsoleRelay.ReadAsConsoleAsync`: the console's own viewer token for a Runner's runs and quality; the quality alert watcher uses it.

## Not built yet

- Tests (console unit tests, servers suite), docs, formats.json, ui-editors row, golden MCP list, release notes.

## Choices

- One Runner group per Gateway group; a Runner group may serve several Gateway groups. Example: Gateway group `edge` joins, Runner groups `eu`
  (joined first) and `us` exist: `edge` is linked with `eu`. A significant choice: proposal.
- Default link only at a group's first join, only within a shared zone when the policy names zones.
