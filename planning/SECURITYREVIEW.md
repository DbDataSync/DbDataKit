# SECURITYREVIEW: a fresh review of the suite's security and backup design

## Goal

A reviewer that took no part in the design checks the suite's security and backup design and the code paths that keep it safe, and reports what
is wrong or missing. It runs on the Fable model, in a session of its own, once the first design of the suite's recovery key and key backup is
written (BACKUPRESTORE-2).

## What exists today

The design it reviews is in `docs/suite-trust.md`, `docs/host-service.md`, `docs/backup-and-recovery.md`, `docs/vaults.md` and the subjects
BACKUPRESTORE, OPENBAO and TRUST. Items already found that the review must cover, beyond the design as a whole:

- OpenBao's listener is set with `disable_unauthed_generate_root_endpoints=false`, so a half-done set-up can be resumed from the recovery key.
  Anyone who reaches port 8200 can start or block a generate-root attempt.
- The OpenBao policy `dbdatakit-nodes`, given at certificate sign-in, is `path "*"` with every capability, sudo included. Any machine holding
  a node certificate of a zone is root on that zone's cluster.
- The host service signs in to OpenBao as a node every 10 minutes to read the cluster's health, then revokes the token. The links it finds reach
  the console, where only administrators see them.
- A proposal on PR #768, not yet merged: hosts on other machines send their links with the 10-minute fetch of the trust policy, which changes the trust protocol.
- The Raft snapshots are files only root can read, opened by the seal key: a snapshot and the seal key together give every secret of the zone.
- The signer signs any trust policy file that is valid. A compromised console could have a policy it wrote signed.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| SECURITYREVIEW-1 | A fresh session on the Fable model reviews the security and backup design and the security-critical code paths: the signer and its rules, joins and renewals, the trust policy, the host's keys and their protection, OpenBao's set-up, seal and policies, the vault references, the backups and the recovery key. It covers every item listed above. Its findings become task rows and proposals in the subjects that own each part. | BACKUPRESTORE-2 | M | Checked by hand: the owner has read the findings, and each one is a task row, a proposal or a note of why it needs no change. |

## Needs from other subjects

- BACKUPRESTORE: the written design of the suite's recovery key and key backup (BACKUPRESTORE-2).

## Proposed decisions

None.
