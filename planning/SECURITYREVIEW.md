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
- The OpenBao policy `dbdatakit-nodes`, given at certificate sign-in, is `path "*"` with every capability, sudo included. Any machine holding
  a node certificate of a zone is root on that zone's cluster.
- On PR #768, not yet merged: the host service signs in to OpenBao as a node every 10 minutes to read the cluster's health, then revokes the token. The links it finds reach
  the console, where only administrators see them.
- A proposal on PR #768, not yet merged: hosts on other machines send their links with the 10-minute fetch of the trust policy, which changes the trust protocol.
- On PR #768, not yet merged: the Raft snapshots are files only root can read, opened by the seal key: a snapshot and the seal key together give every secret of the zone.
- The signer signs any trust policy file that is valid. A compromised console could have a policy it wrote signed, and the signer only reports that the policy was widened (`SuiteSigner.cs`).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |

## Needs from other subjects

- BACKUPRESTORE: the owner's approval of its design section "The suite's recovery key".

## Proposed decisions

None.
