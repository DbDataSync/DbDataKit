# OPENBAO-2 (work in progress)

The row is built in steps, each merged on its own. Step 1 is this branch (backup/openbao-2).

## Step 1: a zone names its vault (built)

- `trust-policy.yaml`: each zone's `vault:` (provider, OpenBao nodes by machine), validated; travels in the published policy.
- The signer counts a zone's provider and each vault node as widening.
- The console's operation `zone list` (route `GET api/trust/zones`, tool `zone_list`), the Zones section of the Trust policy screen.
- The Runner's outbound list given to the host names its zones' nodes on port 8200 (`host.internal` for a node on the console's machine).
- Docs: vaults.md "A zone's vault", suite-trust.md, agent-tools.md, host-service.md, formats.json, ui-editors.md, release notes.
- OPENBAO-P1 written in the subject (the vault in the policy, not a file of its own).

Left for this step: the test run of the changed console test, checks, the PR.

## Later steps (stay in the row)

The host learning its node from the policy; node certificates from the signer; the seal key; sys/init and the exports; Raft health links.
