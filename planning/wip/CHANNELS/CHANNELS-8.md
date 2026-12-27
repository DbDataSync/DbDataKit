# CHANNELS-8: what is left under a channel that is not on the list (work in progress)

## Built so far

Nothing yet.

## Plan

- Shared: `GET definitions` of the shared publish API (both the Gateway and the Runner): every channel the group's state holds something under, with the
  versions served or staged there and the bindings; storage keys (`~app-instances`) left out.
- Console: operations `channel-orphan list|move|remove`; list asks every Gateway and Runner (`GET definitions`, the Gateway's `GET app-instances`),
  reads the console's `bindings.yml` and each Runner group's `runner.yaml` copy, and names a server that does not answer.
- Channels page: the list, with Move (to a channel of the list) and Remove on each item.

## Choices made

- A version moves by the promotion the console already runs (same server, from the old channel to the new one), then retires the old channel; its bindings
  are not moved with it. Example: Ana moves `crm-sync` from `uat` to `test`; if `test` does not bind its slots, the Runner refuses naming the slot,
  and she moves the binding first.

## Open questions

None yet.
