# SECURITYREVIEW: a fresh review of the suite's security and backup design
<!-- reviewed: 2026-12-24 -->

## Goal

A reviewer that took no part in the design checks the suite's security and backup design and the code paths that keep it safe, and reports what
is wrong or missing. It runs on the Fable model, in a session of its own, once the owner has approved the design section "The suite's recovery
key" in `planning/BACKUPRESTORE.md`.

## What exists today

The design it reviews is in `docs/suite-trust.md`, `docs/host-service.md`, `docs/backup-and-recovery.md`, `docs/vaults.md` and the subjects
BACKUPRESTORE, OPENBAO and TRUST. Items already found that the review must cover, beyond the design as a whole:

- OpenBao's listener is set with `disable_unauthed_generate_root_endpoints=false`, so a half-done set-up can be resumed from the recovery key.
  Anyone who reaches port 8200 can start or block a generate-root attempt.
- The OpenBao policies given at certificate sign-in (`docs/vaults.md`, "What a node may do when it signs in"): `dbdatakit-nodes` grants a node's
  certificate only the cluster's health, its snapshot and the end of its sign-in; `dbdatakit-reconciler` grants the cluster's ACL policies and
  certificate roles, which is as strong as the root token, to a certificate of the kind `reconciler`, which the signer issues to the host of each
  machine that holds a node of the zone.
- The reconciler's certificate kind (the owner's answer A to OPENBAO's proposal on which certificate writes a cluster's rules,
  `docs/vaults.md`, "What a node may do when it signs in"): its key stays in the host's key folder; the owner's answer holds only if this review
  passes it.
- The zone's rules (`docs/vaults.md`, "The zone's rules"): the host writes an ACL policy and a certificate role for each group a `read_secrets`
  rule names, from the zone's signed part, and removes the `dbdatakit-read-` ones the policy no longer names. Its check of a secret's path before
  the path goes into a policy's text, and a role's `allowed_uri_sans` glob (`dbdatakit:runner:eu:*`), decide who reads what.
- Revocation at OpenBao: the certificate roles were first written without the policy's revocation list, so a revoked certificate signed in
  until it ended (30 days at most); a fix that writes the list is in progress (OPENBAO-3). The review checks that a revoked service and a revoked
  reconciler are both refused, and what happens when the reconciler itself is the one revoked.
- An older policy part: the reconciler first took a signed part with a lower number than the host's own policy, so a taken-over console could
  hand back an older part and restore a read the policy had removed; a fix that refuses it is in progress (OPENBAO-3).
- The reconciler's own OpenBao grants (`sys/policies/acl/*`, `auth/cert/certs/*`) carry no `dbdatakit-read-` prefix: that it never changes
  `dbdatakit-nodes` or `dbdatakit-reconciler` holds only in the host's code.
- The host service signs in to OpenBao as a node every 10 minutes to read the cluster's health, then revokes the token (`HostVaultWatch`). The
  host of the console's machine gives the links it finds to the console, where only administrators see their messages (`docs/vaults.md`, "The
  cluster's health in Monitoring").
- Hosts on other machines are to send their links with the 10-minute fetch of the trust policy, which changes the trust protocol (TRUST-1, built
  after this review).
- The Raft snapshots are files only root can read, opened by the seal key: a snapshot and the seal key together give every secret of the zone
  (`docs/vaults.md`, "Snapshots of the cluster").
- The signer signs any trust policy file that is valid. A compromised console could have a policy it wrote signed, and the signer only reports that the policy was widened (`SuiteSigner.cs`).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| SECURITYREVIEW-1 | A fresh session on the Fable model reviews the security and backup design and the security-critical code paths: the signer and its rules, joins and renewals, the trust policy, the host's keys and their protection, OpenBao's set-up, seal and policies, the vault references, the backups and the recovery key. It covers every item listed above. Its findings become task rows and proposals in the subject that owns the code or design each finding is about. | none (runs once the owner has approved the design section "The suite's recovery key" in `planning/BACKUPRESTORE.md`) | M | Checked by hand: the owner has read the findings, and each one is a task row, a proposal or a note of why it needs no change. |

## Needs from other subjects

- BACKUPRESTORE: the owner's approval of its design section "The suite's recovery key".

## Proposed decisions

None.
