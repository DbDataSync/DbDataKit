# BACKUPRESTORE: one backup set, one restore drill

## Goal

Every server snapshots its own state into one location the console sets; the keys are backed up once, under one passphrase; Monitoring shows each
snapshot's age; one documented drill restores all four services, and CI runs it. Workspace projects push to their git remote (AUTHORING-38).

## What exists today

- `StateHousekeeping` in every server snapshots its own state when `state.housekeeping.backup_directory` is set; each server's folder is set by hand.
- `state backup` and `state restore` (every product), `secret key-backup` and `key-restore` (`secret-key/1`).
- `docs/backup-and-recovery.md` lists the commands; no console page, no `health` line for a stale backup, no end-to-end drill.
- `GitRemotePusher` (`DbDataKit.Config.Git`) is built; no product has the `git.remote` setting or its health line.
- No group key change exists: a stolen machine keeps a group key that still opens the group's state, and the group's secrets until they move to
  OpenBao (OPENBAO-3).

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| BACKUPRESTORE-1 | One backup set: the console sets one location (a host folder under the host service, `docs/install.md`) and passes it to every joined server; each snapshots its state and the contents of its volume that a restore needs (the Workspace's git workspaces, the Runner's packages) into its own subfolder; Monitoring shows each snapshot's age. The host's `dbdatakit upgrade` then takes each service's `state backup` into this set as its way back when `host.yaml` names no state database (where it refuses today), and `upgrade rollback` restores it. Every upgrade's way back also holds each service's volume from this set, and a rollback puts the volumes back with the state and the host folders, so an old image never finds files a newer one rewrote. Which machine files the set also holds (`host.yaml`, `instances.yaml`, the settings files in the host's folders) follows CONFIG's open design "Bootstrap and per-machine values" | none | M | servers suite: after one interval the four subfolders hold a snapshot with the state and the volume's contents, and Monitoring lists their ages |
| BACKUPRESTORE-2 | One key backup under one passphrase holds the set a restore needs: the signer's keys and records (its approvers, the revocations, the policy's number; TRUST), the sealed root export and each cluster's seal and recovery export (`dbdatakit key export`; TRUST, OPENBAO), the host service's master key (from which each service's key is derived; `docs/host-service.md`, "Moving the master key to another machine"), the group-state keys, and each zone's OpenBao Raft snapshots, so a restore on a new machine opens every service's store, the groups' state and every zone's secrets | BACKUPRESTORE-1 | S | a restore of the set on a new machine opens each service's store and the groups' state, the signer issues and signs again, and a zone's cluster restored from its Raft snapshot serves its secrets |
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
