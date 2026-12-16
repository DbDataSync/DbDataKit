# CONFIG-5 work in progress

## Built so far

- nothing yet

## Plan

- `dbdatakit key rotate`: new master key added to the host's key ring, a journal `rotation.json` in the host-keys folder (from, to, the services
  rewrapped). Each service is rewrapped in a container of its own image (as `state reset` does) with `<program> secret rewrap-keys`, its endpoint giving
  the new key and the old one as `other`. A service not yet rewrapped is given the old key, with the new one as `other`; a rewrapped one the new key, with
  the old as `other`. When every service is rewrapped: the new key becomes active, the old is deleted, the date is kept, the journal ends.
- The last rotation's date: in the host API's `health` answer to the console's container, and in `dbdatakit status`.
- Group keys: a Runner join sends the group key it holds (as the Gateway does); the console takes the key a joining instance offers when it differs from its
  own; the Servers page's join refuses to make a key for a group that has one. `group-key reset` on the Runner and the Gateway for when every copy is lost.

## Choices

## Open questions
