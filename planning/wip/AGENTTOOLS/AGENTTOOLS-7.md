# AGENTTOOLS-7: the console's operations, area by area (drafting worker's handover)

Branch `backup/draft-agenttools-2`. Finished on this branch, with tests, golden, docs and the subject's "What exists today": the releases and the
connections of outside systems (AGENTTOOLS-P118 and AGENTTOOLS-P119 are their defaults). The row says what is left.

## Left, by area

- **Delivery** (`DeliveryController`, `ConsoleDelivery`): not drafted. Its routes check `IsAdmin` inside: everyone's messages and subscriptions
  for an administrator, a person's own otherwise, subscribing someone else. As operations each is two (`subscription list` for one's own,
  `subscription list-all` needing `admin`; `subscription create` and `subscription create-for`), with the owner compared to the person in the handler
  (`OperationFailures.Forbidden` compares the person, never a role). Answers carry `{error, code}` that the screen and `DeliveryApiTests`-style
  tests read: the controller has to keep the codes (a failure reason per code, or the controller mapping the message).
- **The deploys** (`DeploysController`, `POST /api/deploys`), which AGENTTOOLS-8 places in this area: not drafted.
- **The console's approval of an agent's `task run` of a task that declares `ddl`** (the row's last part): not drafted.
- **The copy of a connection between servers** (`ConnectionsController`, `POST /api/connections/copy`): it spans two servers (the open "Across
  servers" part of "The first version of permissions").
- **The state connections** (`StateConnectionsController`, the state wizard): not drafted.
