# AGENTTOOLS-7, servers area (draft pass, 2026-12-03)

Branch: `backup/draft-console` (one branch for AGENTTOOLS-11, -23 and -7 servers, on the owner's word). The identity area is on
`backup/agenttools-7-identity`; this area follows its pattern.

## Built

- `DbDataKit/src/DbDataKit.Server/ServerAreaOperations.cs`: `server list`, `server pending-list`, `server confirm`, `server reject`,
  `server pair`, `server link`, `server join`, `server forget`, `join-token list`, `join-token create`, `join-token cancel`; each needs `admin`
  on the console (`Need.OnServer`); `join-token create` and `join-token list` are marked `StoresRoles` (the role ceiling); confirm, pair, join,
  forget and join-token create ask every time.
- `InstancesController` and `JoinTokensController` call them through the pipeline as the signed-in person (`[Authorize(Policies.Viewer)]`, the
  decision point refuses a non-administrator); `ConsoleOperations.All` lists them after users and invitations; the golden
  `golden/mcp-tools.txt` regenerated (11 tools added).
- `ConsoleAuditTrail`: every route under `/api/instances` is an operation route; the trail's `server.pair|confirm|reject|forget` rules and their
  regexes are gone. `ConsoleAuditTrailTests` changed: those rows expect no trail entry; the forget test reads the operation's entries; the pair
  test expects the address as the target.
- `Shared/src/DbDataKit.Operations/OperationSurface.cs` taken unchanged from `backup/agenttools-7-identity` (a role-storing operation may call
  `ServerRoles.Names` and `TryParse`); it merges cleanly with that branch.

## Run (only these classes, nothing else)

`ConsoleCommandSurfaceTests`, `ConsoleOperationsTests`, `ConsoleAnnouncementTests`, `ConsoleAuditTrailTests`, `ConsoleInstancesTests`,
`ConsoleLinkTests`, `JoinTokensApiTests`, `ConsoleRunnerTests`, `ConsoleWorkspaceTests`: all pass. Not run: `DbDataKit.Server.Servers.Tests`
(`ConsoleJoinsRunnerGroupTests`), the console's web tests, the Playwright stories of the servers screens.

## Left

- The row's tests for this area: a person's click on the servers screen recorded as one entry by the operation and none by the trail (the forget
  test shows it in part), a `reads-definitions` call not recorded for a person and recorded for an agent; `OperationSurface.RoleStoring` lists
  `join-token list` and `join-token create`.
- `scripts/dev-mcp-tools.json` (the development forwarder's list) is not regenerated: `scripts/check_dev_mcp_tools.py` and two tests of `scripts/tests/test_dev_mcp.py` fail until it is made again from a running development instance (`scripts/dev-instance.sh start`, then `python3 -I scripts/dev-mcp.py --write-tools`). The other 621 repository tests pass.
- Docs written in this pass: `docs/agent-tools.md`, "The console's servers", and release notes; `DbDataKit/README.md`, "The audit trail", not yet.
- `ConsoleJoins` still writes `server.invite` and `server.invite.cancel` beside the operation's entry: two entries for one click.

## Defaults taken

- `server pair`'s target is the address given (`url`), since the server's id is known only after pairing. Example: Ana pairs
  `https://runner.example:7840`; the audit entry's target is that address, not `runner-1`. Option: record the id from the result.
- A refusal's entry has no target, as for the users' operations.
- The relay's 502 on `server link` and `server join` becomes 400 (an operation's failure has no status of its own).
- `join-token create` asks every time when an agent calls it; so do confirm, pair, join and forget (they hand out or end the console's key).
- `server forget` and `server reject` are `Deletes`.
