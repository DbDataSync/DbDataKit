# BACKUPRESTORE: one backup set, one restore drill

## Goal

Every server snapshots its own state into one location the console sets; the keys are backed up encrypted to the suite's recovery key; Monitoring shows each
snapshot's age; one documented drill restores all four services, and CI runs it. Workspace projects push to their git remote (AUTHORING-38).

## What exists today

- `StateHousekeeping` in every server snapshots its own state when `state.housekeeping.backup_directory` is set; each server's folder is set by hand.
- `state backup` and `state restore` (every product), `secret key-backup` and `key-restore` (`secret-key/1`).
- `docs/backup-and-recovery.md` lists the commands; no console page, no `health` line for a stale backup, no end-to-end drill.
- `GitRemotePusher` (`DbDataKit.Config.Git`) is built; no product has the `git.remote` setting or its health line.
- No group key change exists: a stolen machine keeps a group key that still opens the group's state, and the group's secrets until they move to
  OpenBao (OPENBAO-3).

## What a service keeps, and how each kind is backed up

Everything a service, the host service or the signer keeps is one of five kinds, each backed up one way. Anything that is none of the five is
rebuildable, a cache or a log, and is not backed up. A file that is the only copy of something and fits none of the five is a fault to fix.

| Kind | Backed up how | What it holds |
| --- | --- | --- |
| Keys | encrypted to the suite's recovery key and signed by the machine that made the backup | each host's master key, machine key and suite key; the OpenBao seal key, node certificate and recovery key; the signer's root, issuing and policy keys |
| Secrets | as they are already encrypted | OpenBao's Raft snapshots; each service's secret store file (today only its key is covered, not the file) |
| Configuration (git) | the console's configuration repository, pushed to its remote | what the repository holds today; each machine's `host.yaml`, which the console keeps a copy of; the Runner's hand-made `connections/` and `vaults/` files, pulled back into the repository as the Gateway's local edits are; the console's `instances.yaml` and `state-connections.json` |
| Content (git) | each repository pushed to its remote | Workspace projects; the console's knowledge projects |
| State (database) | `state backup` | each service's state: the Gateway's apps, semantic models, views and dashboards, its mask key, audit records, the Runner's published packages and run logs |

Not backed up: TLS certificates (issued again), caches and build output, downloaded releases, the Gateway's copy of its configuration (sent
again by the console), recovery reports, the console's sign-in cookie keys (losing them signs everyone out), and logs (kept for their retention
period).

### The suite's recovery key

The suite makes one recovery key pair at install. The public half is in the signed trust policy, so a host or the signer can encrypt its keys
into an ordinary backup with no person present, and a key put in its place is refused. The private half goes to the administrator once and is
kept on no machine of the suite. A recovery needs that one key; everything else is ordinary restores. Each backup is signed by the suite
certificate of the machine that made it, and a restore refuses a backup that does not chain to the suite's root or comes from a machine the
suite does not have. One key is the default; splitting it into shares, any two of three opening it, is an option for a stronger setup.

An administrator checks their recovery key without restoring anything: proof that they hold it, the age of the newest backup, and the machines
whose keys it holds. A full practice recovery into a spare install is a separate, rarer exercise.

### Open questions

- The signer's records (join tokens, issued and revoked certificates) are neither keys, git nor state; the proposal is to back them up with the
  signer's keys as one item, since one is useless without the other.
- Saved but uncommitted Workspace changes are in no backup. A feature could commit saved work to a draft branch, with a setting per project or
  branch that decides whether that is done or the work stays only saved.
- The console's `instances.yaml` is kept out of its configuration repository today; why, before it moves into it.
- Where the administrator keeps the private half of the recovery key, and how a console page can check it without the key being exposed to the
  page.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| BACKUPRESTORE-1 | One backup set: the console sets one location (a host folder under the host service, `docs/install.md`) and passes it to every joined server; each snapshots its state and the contents of its volume that a restore needs (the Workspace's git workspaces, the Runner's packages) into its own subfolder; Monitoring shows each snapshot's age. The host's `dbdatakit upgrade` then takes each service's `state backup` into this set as its way back when `host.yaml` names no state database (where it refuses today), and `upgrade rollback` restores it. Every upgrade's way back also holds each service's volume from this set, and a rollback puts the volumes back with the state and the host folders, so an old image never finds files a newer one rewrote. Which machine files the set also holds (`host.yaml`, `instances.yaml`, the settings files in the host's folders) follows CONFIG's open design "Bootstrap and per-machine values" | none | M | servers suite: after one interval the four subfolders hold a snapshot with the state and the volume's contents, and Monitoring lists their ages |
| BACKUPRESTORE-2 | The suite's recovery key pair ("The suite's recovery key" above), and the key backup encrypted to it, which holds the set a restore needs: the signer's keys and records (its approvers, the revocations, the policy's number; TRUST), the sealed root export and each cluster's seal and recovery export (`dbdatakit key export`; TRUST, OPENBAO), the host service's master key (from which each service's key is derived; `docs/host-service.md`, "Moving the master key to another machine"), the group-state keys, and each zone's OpenBao Raft snapshots, so a restore on a new machine opens every service's store, the groups' state and every zone's secrets | BACKUPRESTORE-1 | S | a restore of the set on a new machine opens each service's store and the groups' state, the signer issues and signs again, and a zone's cluster restored from its Raft snapshot serves its secrets |
| BACKUPRESTORE-3 | The recovery page on the console, the `health` lines (no backup in N days), and the CI drill that restores all four services from one set onto the images of a given digest; the drill shares its test with the upgrade's rollback (`HostUpgradeDockerTests`); what the recovery page lists of each machine's own files (`host.yaml`, `instances.yaml`, the settings files in the host's folders) follows CONFIG's open design "Bootstrap and per-machine values" | BACKUPRESTORE-1 | M | the drill in the servers suite: four service containers restored from one set serve their published definitions and runs; Playwright of the recovery page |
| BACKUPRESTORE-4 | The console's central configuration repository, which holds every Gateway's and Runner's configuration and every change to it (`DbDataKit/README.md`, "The servers' configuration"), pushed to its `git.remote`, with its `health` line (a Workspace project's remote is AUTHORING-38's) |  | M | a commit in the central configuration repository is pushed to a test remote; a failing push shows on the health line and the commit stands |
| BACKUPRESTORE-5 | A group-state key change after a stolen machine: the console makes a new group-state key, hands it to every live instance and re-encrypts the group's state; the stolen instance is forgotten, which revokes its certificate and ends its vault sign-ins (TRUST); the secrets it could read are rotated in the vault; the old key is kept only to restore old backups | none | M | after the change the old key opens nothing and every instance serves with the new one |
| BACKUPRESTORE-6 | The console's setup checklist gets its git-remote step: today it lists the git remote as "not available"; the step opens the screen where the central configuration repository's `git.remote` is set and is finished when its last push succeeded (never by a click), skippable like the other steps | BACKUPRESTORE-4 | S | vitest of the checklist: the step is open with no remote, finished once the central repository's health line shows a successful push; Playwright: the step opens the remote's screen |

## Needs from other subjects

- The host's upgrade (`HostUpgrade`; docs/host-service.md, "The way back") keeps its way back as a copy of the state database on PostgreSQL or a snapshot on SQL Server; where neither applies it can keep it with this set.

- OPENBAO-3: the groups' secrets leave group state for the vault, so a group-state key protects only the group's state.

## Shared areas touched

- `DbDataKit.State.Engines` (housekeeping), `DbDataKit.Secrets.*`, `DbDataKit.Config.Git`, the console's Monitoring.
- `docs/backup-and-recovery.md`, `docs/ui-editors.md`.
