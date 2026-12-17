# IDENTITY-2 work in progress

## Built so far

- The account and invitation hold no role: `UserRole`, `UserStore`, `SessionStore`/`InviteStore` classes, `AccountLinker`, `WindowsSignIn`,
  `LocalAccounts` are gone; identity module migration 9 drops `role` from `account` and `invite` (`compatibleWithPrevious: 0`).
- Roles on a principal are server-role names (`RoleClaims`), given by the host's `IHostRoles`: the console answers with the home's assignments
  in its app (`FederatedUsers.RolesIn`) and `admin` for its own (break-glass) accounts. The home's own sessions hold none; a new policy
  `Policies.SignedIn` lets a person manage their own access tokens at the home.
- `DbDataKit:Auth:Windows:*` and `DbDataKit:Auth:Network:*` are refused at start, naming the key.
- Console relay: a person from the home holds what the home assigns on that server (lowered by the ceiling); an own account holds admin within the ceiling.
- The Gateway's home writes no first-run invitation; `identity invite` takes `--server/--app --roles`; `person invite` is marked as storing roles.
- CLI `user invite` has no `--role`; `user list` shows no role.
- Tests rewritten: `TestPeople` (TestConsole.cs) makes an admin as an own account and a viewer as a home person (viewer of the console and of every joined server).
- State, Web, Identity suites pass on SQLite, SQL Server, PostgreSQL.

## Not built yet

- Console suite last run had 112 failures before the TestPeople/server-role fix; rerun needed (the run was cut off when the session shut down).
- Servers.Tests, Gateway tests not run.
- MCP golden (`DbDataKit/tests/DbDataKit.Server.Tests/golden/mcp-tools.txt`) for the changed user verbs.
- Web: `Shared/web/shell/src/components/useIsAdmin.ts`, `SignIn.tsx` (role is now `admin`/`viewer`), `Shared/web/admin/src/pages/UsersPage.tsx` (no role on invite or user), test mocks.
- Docs: Identity README "How a console signs people in", Web README, DbDataKit README; release notes entry; subject file (remove IDENTITY-2 row, rewrite IDENTITY-4 to what is left).
- Tests proving roles on a Runner and an app come from home assignments and group mappings alone.

## Choices made

- Pulled forward from IDENTITY-4: deleted the older stores, `AccountLinker`, the console's Windows sign-in and `/api/auth/windows`.
- Network trust removed as a role source (example: `DbDataKit:Auth:Network:Viewer: Remote` now stops the console at start with a message naming it).
- A console viewer from the home holds nothing on a server unless the home assigns it there (example: Vic, viewer of the console app, is refused on runner-eu until `role-assignment set --server runner-eu --roles viewer`).
- The "Unexpected ... exit 0" report is not real: every product's usage errors exit 2 (checked by running each binary). The Gateway's `server run` passes unknown flags to its host configuration and does not report them.
