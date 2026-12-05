# AGENTTOOLS-7: the console's operations, area by area (drafting worker's handover)

Branch `backup/draft-agenttools-2`. The users and invitations, the identity home's administration, the servers with their join tokens and the
knowledge checks were built before this branch.

## Built on this branch

- **Releases** (`DbDataKit/src/DbDataKit.Server/ReleaseOperations.cs`): `release list|show|create|approve|start|resume|abandon`. `ReleasesController`
  runs them as the signed-in person (no role check of its own; the class keeps `[Authorize(Policy = Policies.Viewer)]`, as `InstancesController`
  does, so a call without a session is 401). Reading needs `viewer`, every change `admin`. `approve`, `start` and `resume` ask every time.
  The trail leaves `/api/releases` to the operations (`ConsoleAuditTrail.OperationRoute`).
- **Connections of outside systems** (`ConnectionOperations.cs`): `connection list|template|check|write|remove|test|secret-set|webhook-split|revoke`.
  `OutsideConnectionsController` runs them; the controller still writes the agents' record rows (`connection-saved`, `connection-tested`, ...) after
  a step succeeds, so `OutsideConnectionsTests`, `OAuthConsentTests` and `ConsoleModelsTests` stay unchanged. The trail leaves the connection's
  writes to the operations (`OutsideConnectionOf`).

## Left, by area

- **Releases**: the tests the row asks for: a click on the Releases screen recorded as one entry by the operation and none by the trail; a person's
  `release list` not recorded while an agent's is; the golden (run `ConsoleCommandSurfaceTests` with `DBDATAKIT_UPDATE_GOLDEN=true`); docs
  (`docs/agent-tools.md`, a section "The console's releases"; `DbDataKit/README.md`, "The audit trail").
- **Connections**: the same tests and docs ("The console's connections"); the copy of a connection between servers (`ConnectionsController`,
  `POST /api/connections/copy`) is not an operation yet: it spans two servers (the open "Across servers" part of "The first version of permissions").
  The state connections (`StateConnectionsController`, the state wizard) are not drafted.
- **Delivery** (`DeliveryController`, `ConsoleDelivery`): nothing drafted. Its routes check `IsAdmin` inside (everyone's messages and subscriptions
  for an administrator, a person's own otherwise; subscribing someone else). As operations that is two operations each (`subscription list` for
  one's own, `subscription list-all` needing `admin`), with the owner compared to the person in the handler (`OperationFailures.Forbidden`
  compares the person, never a role). Answers carry `{error, code}` that the screen and tests read. Also the deploys (`DeploysController`,
  `POST /api/deploys`), which AGENTTOOLS-8 puts in this area, and the console's approval of an agent's `task run` of a task that declares `ddl`
  (the row's last part): not drafted.

## Defaults taken

1. **A release's approval keeps its per-target check inside the release store.** `ConsoleReleases.Permissions` checks the administrator role on
   every item's target server (`ServerRoles.Allows`), called from `release approve`'s handler through the store. A need cannot name a list of
   servers, and the console gives no operation a caller's roles on another server yet. Example: Ana, a console administrator without `admin` on
   `runner-prod`, approves `november`; the store refuses naming the item (409), as before. Check that `OperationSurface.Audit` passes for it (it
   reads calls a few deep; the check is an interface call through the store). Option: a need per item (`Need.On` over a list) once needs across
   servers exist. Recommendation: as built until then.
2. **`connection write` of a file with errors is a call that succeeded with `saved: false`**, so the screen keeps the diagnostics with their
   lines (422 as before), and the audit entry says `ok`. Example: Ana saves `crm.yml` with a typed key; the screen shows the error on its line;
   the install's audit holds `connection.write crm ok`. Option: a failure that carries the diagnostics (a field on `OperationFailedException`,
   a change to the Operations library). Recommendation: the failure with diagnostics, as its own task.
3. **The consent ceremony stays two routes** (`POST {name}/authorize` and `GET oauth/callback`, `[Authorize(Policies.Admin)]`): the browser is sent to
   the provider and back, which no agent can do. Example: an agent cannot give consent; it may revoke it (`connection revoke`).
4. **`connection secret-set` and `webhook-split` are operations an agent may call, asking every time.** The value passes through the agent's
   model when an agent calls them. Example: Bo tells his agent the new key; the step waits in his inbox; the value is in no answer, file or audit
   entry. Option: leave them to the screen only (an operation mark that an agent is not offered it). Recommendation: as built.
5. **`connection test` and `data-source test` read definitions only** (`Traits.ReadsDefinitions`): they sign in and read no row, so an agent data
   rule that refuses reading data leaves them alone, and a person's test is not recorded (the trail did not record it either).
