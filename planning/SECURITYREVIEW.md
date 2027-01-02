# SECURITYREVIEW: a fresh review of the suite's security and backup design
<!-- reviewed: 2026-12-24 -->

## Goal

A reviewer that took no part in the design checks the suite's security and backup design and the code paths that keep it safe, and reports what
is wrong or missing. It runs on the Fable model, in two sessions of their own (owner, 2026-12-28): the first covers trust,
the signer and OpenBao now, so the work that waits on it (TRUST-1, then OPENBAO's secret writes) can start; the second covers backups and
recovery once the owner has approved the design section "The suite's recovery key" in `planning/BACKUPRESTORE.md`.

## What exists today

The design it reviews is in `docs/suite-trust.md`, `docs/host-service.md`, `docs/backup-and-recovery.md`, `docs/vaults.md` and the subjects
BACKUPRESTORE, OPENBAO and TRUST. Items already found that the review must cover, beyond the design as a whole:

- SECURITYREVIEW-1's findings 6, 7 and 14 are built (PR #851): the issued list matches a certificate by its SHA-256 fingerprint
  (`docs/suite-trust.md`, "Revocation"); the signer takes a held policy number only with the peer's proof and at most an hour above its time ("A
  restored console"); every peer proof names its call and name, and the signer keeps its nonces across a restart ("Renewal").
- OpenBao's listener is set with `disable_unauthed_generate_root_endpoints=false`, so a half-done set-up can be resumed from the recovery key,
  and so the first node's host can re-pin the cluster's roles after a restore.
  A program holding a suite certificate that reaches port 8200 can start or block a generate-root attempt; the listener refuses any other caller at the TLS handshake.
- The OpenBao policies given at certificate sign-in (`docs/vaults.md`, "What a node may do when it signs in"): `dbdatakit-nodes` grants a node's
  certificate only the cluster's health, its snapshot and the end of its sign-in; `dbdatakit-reconciler` grants the cluster's ACL policies,
  certificate roles and the removal of Raft peers, which is as strong as the root token, to a certificate of the kind `reconciler`, which the signer issues to the host of each
  machine that holds a node of the zone.
- The reconciler's certificate kind (the owner's answer A to OPENBAO's proposal on which certificate writes a cluster's rules,
  `docs/vaults.md`, "What a node may do when it signs in"): its key stays in the host's key folder; the owner's answer holds only if this review
  passes it.
- The zone's rules (`docs/vaults.md`, "The zone's rules"): the host writes an ACL policy and a certificate role for each group a `read_secrets`
  rule names, from the zone's signed part, and removes the `dbdatakit-read-` ones the policy no longer names. Its check of a secret's path before
  the path goes into a policy's text, and a role's `allowed_uri_sans` glob (`spiffe://suite.example.com/runner/eu/*`), decide who reads what.
- Revocation at OpenBao: the reconciler writes the policy's revocation list to `auth/cert/crls/dbdatakit` at each pass, signed with a
  throwaway key because OpenBao reads only the serials (`docs/vaults.md`). A revoked reconciler cannot write the list itself; another machine's
  reconciler does, and in a zone of one node a revoked reconciler signs in until its certificate ends. The list is checked only at sign-in, so a
  token already issued lasts up to its hour.
- An older policy part: the host refuses a zone's part numbered lower than the policy it holds, so a taken-over or restored console cannot
  hand back an older part and restore a read or remove a revocation.
- What a holder of a reconciler's certificate and key can plant before it is revoked (roles and policies outside the `dbdatakit-read-` prefix,
  changes to `dbdatakit-nodes` or `dbdatakit-reconciler`) stays after the revocation: the reconciler removes only stale `dbdatakit-read-*` entries.
- SECURITYREVIEW-1's findings 12, 13 and 16 are built (PR #867): the zone's reconciler removes a node the policy no longer places from the Raft
  cluster (`docs/vaults.md`, "A node that leaves the zone"); the read rules stand only until the staleness ceiling of the part they were written
  from, recorded in the cluster's policy `dbdatakit-rules-until` ("The zone's rules"); a service drops its kept copy of a secret its policy no
  longer grants ("When the vault does not answer"); a host refuses the console's upgrade to an older release (`docs/host-service.md`, "Upgrade from
  the console").
- SECURITYREVIEW-1's finding 8 is built (PR #870): every OpenBao node records its requests in an audit device declared in its configuration, which the
  API cannot turn off, with rotation, retention, a warning before the volume fills (on Monitoring only for the console's machine), a search from the
  console's machine and an optional syslog copy (`docs/vaults.md`, "The audit log").
- Whoever controls the console sets `vault-audit.yaml`. Every node's host then sends its audit lines (paths, certificate names, operations, caller
  addresses; no values) to any `tcp://` or `tls://` address with any CA the console names, from the machine's own network and so also to its loopback
  ports. It can also stop the off-machine copy and cut what is kept to 7 days (`docs/vaults.md`, "The settings"; `HostVaultAudit.CopyAsync`).
- The Gateway's views export install (`views-export install`, which an agent can now start and a person approves each time) checks the archive only against the `SHA256SUMS` file from the same release address, never against the release trust in `dist/release-trust.json`, and it takes any release the caller names, an older one included (`DbDataGateway/src/DbDataGateway.Server/Export/ExportInstaller.cs`).
- The console's Roll back still returns a machine to the release before its last upgrade, which may have a known flaw.
- `dbdatakit-reconciler` also grants `sys/storage/raft/remove-peer`: a holder of a reconciler's certificate can remove voters.
- `dbdatakit-rules-until` is written by any reconciler, and a host never overwrites a record with a higher policy number
  (`HostVaultReconciler.KeepUntilAsync`), so a holder of a reconciler's certificate can record a far end time under a high number, and the
  staleness check stays off after that certificate is revoked.
- The reconciler's own OpenBao grants (`sys/policies/acl/*`, `auth/cert/certs/*`) carry no `dbdatakit-read-` prefix: that it never changes
  `dbdatakit-nodes` or `dbdatakit-reconciler` holds only in the host's code.
- The host service signs in to OpenBao as a node every 10 minutes to read the cluster's health, then revokes the token (`HostVaultWatch`). The
  host of the console's machine gives the links it finds to the console, where only administrators see their messages (`docs/vaults.md`, "The
  cluster's health in Monitoring").
- Hosts on other machines are to send their links with the 10-minute fetch of the trust policy, which changes the trust protocol (TRUST-1, built
  after this review).
- Sandboxed runs under gVisor start with `label=disable`, because runsc refuses an SELinux label and Fedora CoreOS in the keeper's VM enforces
  SELinux: there SELinux no longer confines them, and gVisor's own kernel with its seccomp filter is the barrier (`docs/sandbox.md`, "SELinux and
  gVisor"; `SandboxLauncherSettings.SecurityOptions`).
- (Second review.) The Raft snapshots are files only root can read, opened by the seal key: a snapshot and the seal key together give every secret of the zone
  (`docs/vaults.md`, "Snapshots of the cluster").
- The signer signs any trust policy file that is valid. A compromised console could have a policy it wrote signed, and the signer only reports that the policy was widened (`SuiteSigner.cs`).
- SECURITYREVIEW-1's run of 2027-01-02 found three faults that became task rows in TRUST (owner, 2027-01-02). The signer's server join issued a
  `host` certificate for a machine's token; it now issues only a Gateway's, a Runner's, a Workspace's or a proxy's (`docs/suite-trust.md`,
  "Joining"). The default zone's node ran on whichever host the console said was on its machine; the policy now names the machine of every vault
  node, the default zone's included, and the signer takes the machine from the policy alone (`docs/vaults.md`, "A zone's vault"). `read_secrets` and
  `read_source` rules took any caller kind, the console
  included; they now name only a server (`docs/suite-trust.md`, "The policy"). Its other findings are not placed yet.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| SECURITYREVIEW-1 | A fresh session on the Fable model reviews the trust, signer and OpenBao design and their security-critical code paths: the signer and its rules, joins and renewals, the trust policy and its parts, the host's keys and their protection, OpenBao's set-up, seal, policies and the zone's rules, and the vault references. It covers every item listed above except those marked for the second review, and the design TRUST-1 and OPENBAO-3 still have to build (the passkey approval over a change's digest, the signer's check of a secret write). Its findings become task rows and proposals in the subject that owns the code or design each finding is about. | none | M | Checked by hand: the owner has read the findings, and each one is a task row, a proposal or a note of why it needs no change. |
| SECURITYREVIEW-2 | A second fresh session on the Fable model reviews the backup and recovery design and its code: the backup set, the key backups, the suite's recovery key, restores and the restore drill, the Raft snapshots and the seal key, and how a stolen machine is handled; it also checks that SECURITYREVIEW-1's findings were dealt with. Its findings become task rows and proposals as the first review's do. Why not now: it runs once the owner has approved the design section "The suite's recovery key" in `planning/BACKUPRESTORE.md`. | SECURITYREVIEW-1 | M | Checked by hand: the owner has read the findings, and each one is a task row, a proposal or a note of why it needs no change. |

## Needs from other subjects

- BACKUPRESTORE: the owner's approval of its design section "The suite's recovery key" (for SECURITYREVIEW-2).

## Proposed decisions

None.
