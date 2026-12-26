# TRUST-1, part B (work in progress)

Built so far (not yet tested):
- Each peer gets only its group's part of the policy (`PolicyParts`, `published-policy/1` field `for`); the signer signs the parts with the whole; the console sends each server its part and refuses nothing new; a peer refuses another group's part.
- `groups: <kind/group>: stale_days:` in `trust-policy.yaml`; a group's part carries its own ceiling.
- `dbdatakit signer export-policy <part> <file>` on the console's machine; `dbdatakit policy import <file>` on the peer's machine; the host API call `policy`; a service's keeper takes the imported part when it is newer.
- The host's link book in a file; `dbdatakit status` prints the links.
- The console's link book in its volume; a peer's fetch and renewal record the console's `policy` link to that server, with the deadline of its part.

Choices (to move into docs):
- Export through the signer's machine, import through the host: no new route on the console.
- The hosts' part: zone names and vaults only.

Left: tests, docs, formats.json, release notes, planning.
