# OPENBAO-2, step 2: the host learns its node from the policy's zones

Built so far:
- host.yaml's `vault:` keeps only `image`; the zone, node name, address, peers and voter come from the trust policy the host holds (HostVaultPlace).
- The host of the console's machine joins its own console (ConsoleMachineJoin) for a host suite certificate and the policy; the keeper runs there too.
- `setup invite host` and the join take a machine with no service.

Not built yet: docs (host-service.md, vaults.md, formats.json note), console tests for a token with no service.

Choices:
- The console's machine joins under its full host name; a zone naming the console's machine names that name. Example: `dbdatakit host list`
  shows `console-1.example.com`, and a zone's `nodes` naming `console-1.example.com` puts that node there.
- The host fetches the policy at each keeper pass (10 minutes), so a node added to a zone starts within 10 minutes.
