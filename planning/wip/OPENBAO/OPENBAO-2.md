# OPENBAO-2 (work in progress, branch backup/openbao-1)

Built:
- `LastReadVaultCache`: a member keeps the last value read of each secret in its own encrypted store (`dbdatakit:server:vault-cache:<hash>`), with an age limit per secret (24h default, 72h ceiling, null turns it off and deletes the copy at the next read), failing past the limit naming the connection, path and read time; `DropAsync` forgets one secret. Wired in the console, the Gateway and the Runner (`VaultChains.LastReadIn`).
- Checked OpenBao 2.7.4 (quay.io/openbao/openbao@sha256:6e7c059d654591ae0bc342e9d86d7f8e8c63ecc3353d1b7ea9087da302969908; binary 182 MB, image 275 MB unpacked, Alpine 3.25 base, MPL-2.0) on a three-node Raft cluster with the static seal: standbys answer reads locally, also with no majority; a sign-in (AppRole, and cert by the same path: it writes a token) is refused with HTTP 500 without a majority; every node, and a lone node, unseals from the static key file with no person. Written in docs/vaults.md, "How an OpenBao cluster answers when nodes stop".

Not built (the rest of the row and "The design", Hardening):
- the image in the release (HostRelease gains a vault image; the release workflow, attestation, `dist/images/native-parts` and licence for OpenBao);
- zones in the console's configuration (a file in the configuration repository, its format entry, editor row and screen);
- the host running a node (container spec like `HostStateServer`, the node's configuration: raft storage, TLS listener with the `vault` certificate kind, static seal key file, retry_join), Raft join, the seal key made by the first node's host and handed host-to-host wrapped for the receiving host's key, the two sealed exports read back, the root token revoked;
- Raft snapshots to an administrator's place and a CI restore; audit log shipping; Monitoring warning for `master_key: file`; `dbdatakit status`; outbound lists;
- link health through `DbDataKit.Monitoring` (each member's vault connection, each cached secret's deadline, Raft health, snapshot age) once TRUST-1 brings it;
- the CI jobs of the row's "Done when" (`host-image`, `vm`, three-node cluster, two zones, restart unseal).

Choices:
- Significant, OPENBAO-P2: the last-read limit is 24 hours by default with a ceiling of 72 hours; a rule of the policy (OPENBAO-3) sets it per secret. A member cut off for longer stops reading the secret. Example: a DMZ Gateway whose vault is unreachable over a weekend keeps serving for 24 hours, then fails naming the secret. Option: 7 days like the policy's staleness.
- The copy kept on disk is keyed by connection and path, and is used only with the same connection definition (a changed file may name another vault).
