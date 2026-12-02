# AGENTTOOLS-7: the owner's decisions on users and invitations (the role-storing mark, ordered targets, ask every time, the audit switch)

## Built so far

- `Operation.TargetInput` is an ordered list; the first property a call gives is the target; the catalog refuses a name that is not a text or number property, or one named twice. A server's listing gives `target_input` as a list and `asks_every_time`.
- `Operation.AsksEveryTime`: an agent's call asks every time. `user update` has it; `invite create` has the trait `outward` and the targets `email`, `for_user_id`.
- `Operation.StoresRoles` and `OperationSurface.RoleStoring`; the audit skips the type `ServerRole` for a marked operation only.
- The pipeline records every agent's call and a person's call unless the operation only reads definitions.
- `ConsoleOperationAudit` records a person's click; `ConsoleAuditTrail` leaves out the routes that call an operation.

## Not yet

- console suite run; docs; row rewrite.

## Defaults

- The Users and invitation routes are open to any signed-in person (`Policies.Viewer`) and the operation's decision point refuses a non-administrator, so a viewer's refused click is recorded by the operation. Example: Vic (viewer) sends `PUT /api/users/u2`; he gets 403 with the sentence naming the role `admin`, and the audit has `user.update` refused by Vic. Before, the fallback policy refused it and the trail recorded it.
