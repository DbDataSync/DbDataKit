# AGENTTOOLS-17: the first version of permissions (work in progress)

## Built so far

- nothing yet; plan below.

## Plan

- Operations: `Need`/`OperationNeed` (role, kind, input property from a lambda, server), `Operation.Needs` (default one server need from the
  effect class), `OperationGrant` on the caller (roles on one object, or on another server), one function `OperationRoles.Held` and the
  comparison in the pipeline (admin includes every other role), refusal naming each failed need, audit target = first object, others in details,
  catalog refusing a need whose property the schema lacks, relayed descriptions carrying `needs`.
- Workspace: needs on project for every operation that acts in one; the Files screen's routes (workspaces list/create/abandon, files
  list/read/write/delete, commit, check) call the operations; the console's relay passes those routes to the server without judging them.
- Console: the role check of a relayed operation reads the project from the input (grants from the person's project roles).
- Gateway: `entity-row write` needs author through `Needs`; an admin holds it.

## Defaults taken

(none yet)

## Open questions

(none yet)
