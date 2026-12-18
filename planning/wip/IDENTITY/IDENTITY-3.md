# IDENTITY-3 (work in progress)

## Built so far
- Home: `access-token create` operation (admin, any person or service account), `POST /api/v1/identity/tokens`, `POST /api/v1/identity/tokens/verify`
  (any caller with a role on the Gateway; answers who a `ddk_` token signs in as), `AccessTokenVerification`.
- Console: `HomeAccessTokens` (verify with a 60 s cache, create, revoke, list service accounts, all as the console through the relay);
  MCP client tokens are made at the home for the client's owner and recorded in `mcp_client_token` (agents module migration 7, which drops `agent_token`);
  `McpClientCredentials` verifies through the home; `ddka_` tokens are answered with a clean-break message; an administrator may register a client for a
  service account of the home and issue its tokens; development Gateway gives the development administrator every role in the console's app.

## Not yet
- tests (State AgentStoreTests, console McpClientsTests, identity tests, goldens), web screen, dev scripts tests, docs, release notes, proposal.

## Choices
- Console /mcp accepts only home tokens the console issued for a registered client (example: Ada makes a PAT at the home and sends it to the
  console's /mcp: refused with a message saying to issue a token for an MCP client). Why: a client names its external model connection, which the
  agent data rules depend on. Proposal.
- The console asks the home as itself (Admin) to make a token for the signed-in person. Trust change: proposal.
