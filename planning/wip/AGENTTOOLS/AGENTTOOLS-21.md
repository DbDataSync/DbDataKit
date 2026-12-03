# AGENTTOOLS-21 (work in progress)

Built: the migration that added `connection_name` no longer deletes clients or tokens; `AgentStore.Check` refuses a token whose client has no
connection (both `VerifyToken` and `VerifyClientToken`), so `McpClientCredentials` never reaches the removal at call for such a client. State test
and console test added; docs/agent-tools.md and the release note changed.

Not done yet: test runs; resolving this file.

Open: editing migration 6 in place changes its checksum, so a state database already at agents version 6 (any install that ran a build from
`main` since AGENTTOOLS-19) is refused at start ("a migration that shipped was edited"). Example: Bob's dev console upgraded last week starts
with the new build and stops with that message.
