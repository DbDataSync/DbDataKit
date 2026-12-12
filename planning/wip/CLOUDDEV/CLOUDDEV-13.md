# CLOUDDEV-13: the chat's approvals also answer the Gateway's mcp inbox

## Built so far

- Branch from origin/next with backup/agenttools-37 merged (the relay's signed `signed_in` claim).
- Checked: the script sends no credentials, so the console in development mode signs the request in as the development administrator with no
  token sign-in claim and no management-token header; `ConsoleRelay.AtScreen` holds and the relay's token says `signed_in`.

## Not yet

- `scripts/dev-mcp.py`: list and answer the Gateway's steps through `relay/<gateway id>/api/v1/mcp/approvals`.
- test, docs/cloud-dev.md, dev-instance.sh header, subject row.

## Open questions

## Defaults taken
