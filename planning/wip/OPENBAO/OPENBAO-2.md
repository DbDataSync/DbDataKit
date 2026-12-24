# OPENBAO-2 (work in progress)

The row is built in steps, each merged on its own: this branch is step 1.

## Step 1 (backup/openbao-2): a zone names its vault

Built so far:

- `trust-policy.yaml`: each zone's `vault:` (`provider` openbao, hashicorp-vault or azure-key-vault; for openbao `nodes`, each a `machine` and
  `voter`), one, three or five voters, a machine holds one node; a zone with no `vault:` has one OpenBao node on the console's machine, and a
  policy with no zones has one zone, `main`. The vault travels in the published policy.
- The signer counts a zone's provider and each vault node as widening.
- `VaultKinds` in DbDataKit.Secrets.Abstractions, which `ConnectionKinds` now uses.

Not built yet: the console's `zone list` operation and the Zones section of the Trust policy page; the Runner's outbound list given to the host
with the zone's nodes on port 8200; docs.

## Later steps (stay in the row)

- node certificates of kind vault at the host's request; the seal key from the signer; later hosts from a host in the cluster;
- cluster init (sys/init), the sealed export of the seal and recovery keys, the root token revoked;
- Raft health and the last snapshot's age as links; CI jobs.

## Choices

- Zones' vaults are part of `trust-policy.yaml`, not a file of their own: the signer already decides on the policy, and a node or a provider is a
  widening change it must see. Example: an administrator adds `- machine: runner-4.example.com` under the zone work; the signer reports "the
  machine runner-4.example.com hold a vault node of the zone work" as widened, and Monitoring raises the policy-widened alert.
- A node's name is its machine's name, so its certificate is `dbdatakit:vault:<zone>:<machine>`.
