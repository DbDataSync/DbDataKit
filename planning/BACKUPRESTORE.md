# BACKUPRESTORE: one backup set, one restore drill

## Goal

Every server snapshots its own state into one location the console sets; the console backs up the keys once, under one passphrase; Monitoring shows each
snapshot's age; one documented drill restores all four services, and CI runs it. Workspace projects push to their git remote.

## What exists today

- `StateHousekeeping` in every server snapshots its own state when `state.housekeeping.backup_directory` is set; each server's folder is set by hand.
- `state backup` and `state restore` (every product), `secret key-backup` and `key-restore` (`secret-key/1`).
- `docs/backup-and-recovery.md` lists the commands; no console page, no `health` line for a stale backup, no end-to-end drill.
- `GitRemotePusher` (`DbDataKit.Config.Git`) is built; no product has the `git.remote` setting or its health line.
- No group key change exists: a stolen machine keeps a group key that still opens the group's secrets.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| BACKUPRESTORE-1 | One backup set: the console sets one location (a host folder under the host service, `docs/install.md`) and passes it to every paired server; each snapshots its state and the contents of its volume that a restore needs (the Workspace's git workspaces, the Runner's packages) into its own subfolder; Monitoring shows each snapshot's age. The host's `dbdatakit upgrade` then takes each service's `state backup` into this set as its way back when `host.yaml` names no state database (where it refuses today), and `upgrade rollback` restores it. Every upgrade's way back also holds each service's volume from this set, and a rollback puts the volumes back with the state and the host folders, so an old image never finds files a newer one rewrote. Which machine files the set also holds (`host.yaml`, `instances.yaml`, the settings files in the host's folders) follows CONFIG's open design "Bootstrap and per-machine values" | none | M | servers suite: after one interval the four subfolders hold a snapshot with the state and the volume's contents, and Monitoring lists their ages |
| BACKUPRESTORE-2 | The console backs up the keys once under one passphrase: the console's entries in its secret store (`dbdatakit:server:identity:signing-key`, `dbdatakit:server:identity:publisher-key`, and `dbdatakit:server:group-key:<id>` for each group key it holds), the standalone identity home's `dataprotection/` folder, and the host service's master key (from which each service's key is derived; `dbdatakit key export` and `key import` write and read it, `docs/host-service.md`, "Moving the master key to another machine"), so a restore on a new machine opens every service's store | BACKUPRESTORE-1 | S | a key backup restores on a new machine and console and opens the groups' secrets and each service's store |
| BACKUPRESTORE-3 | The recovery page on the console, the `health` lines (no backup in N days), and the CI drill that restores all four services from one set onto the images of a given digest; the drill shares its test with the upgrade's rollback (`HostUpgradeDockerTests`); what the recovery page lists of each machine's own files (`host.yaml`, `instances.yaml`, the settings files in the host's folders) follows CONFIG's open design "Bootstrap and per-machine values" | BACKUPRESTORE-1 | M | the drill in the servers suite: four service containers restored from one set serve their published definitions and runs; Playwright of the recovery page |
| BACKUPRESTORE-4 | `git.remote` on Workspace projects (one remote per project) with its `health` line; then the console's central configuration repository, which holds every Gateway's and Runner's configuration and every change to it (`DbDataKit/README.md`, "The servers' configuration") |  | M | a commit in a project is pushed to a test remote; a failing push shows on the health line and the commit stands |
| BACKUPRESTORE-5 | A group key change after a stolen machine: the console makes a new key, hands it to every live instance, re-encrypts the group's secrets and revokes the stolen instance's link and pairing; the old key is kept only to restore old backups; the screen reminds that values read before the change must be rotated at their source | none | M | after the change the old key opens nothing and every instance serves with the new one |
| BACKUPRESTORE-6 | The console's setup checklist gets its git-remote step: today it lists the git remote as "not available"; the step opens the screen where a Workspace project's `git.remote` is set and is finished when a project has a remote whose last push succeeded (never by a click), skippable like the other steps | BACKUPRESTORE-4 | S | vitest of the checklist: the step is open with no remote, finished once a project's health line shows a successful push; Playwright: the step opens the remote's screen |

## Needs from other subjects

- The host's upgrade (`HostUpgrade`; docs/host-service.md, "The way back") keeps its way back as a copy of the state database on PostgreSQL or a snapshot on SQL Server; where neither applies it can keep it with this set.

- The console holds every Gateway and Runner group's key, by the group's instance id (`ConsoleGroupKeyRing`, `dbdatakit:server:group-key:<instance id>` in its secret store), and hands it at the join (`ConsoleJoinGroups`).

## Shared areas touched

- `DbDataKit.State.Engines` (housekeeping), `DbDataKit.Secrets.*`, `DbDataKit.Config.Git`, the console's Monitoring.
- `docs/backup-and-recovery.md`, `docs/ui-editors.md`.
