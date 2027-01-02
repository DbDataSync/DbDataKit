# BACKUPRESTORE: one backup set, one restore drill

## Goal

Every server snapshots its own state into one location the console sets; the keys are backed up encrypted to the suite's recovery key; Monitoring shows each
snapshot's age; one documented drill restores all four services, and CI runs it. Workspace projects push to their git remote (DbDataWorkspace/README.md, "A project that follows a git remote").

## What exists today

- One backup set (`docs/backup-and-recovery.md`, "The backup set"): the console's `backup.yml`, copied to every server; each server snapshots its state
  and a copy of its volume into its own subfolder (under the host service `/etc/dbdatakit/backups/<service>`, mounted at `/backup`); the Restore
  page's State tab edits it and Monitoring shows each snapshot's age. The host's upgrade does not use it yet.
- `state backup` and `state restore` (every product), `secret key-backup` and `key-restore` (`secret-key/1`).
- `docs/backup-and-recovery.md` lists the commands; no console page, no `health` line for a stale backup, no end-to-end drill.
- `GitRemotePusher` and its `health` line `GitRemoteProbe` (`DbDataKit.Config.Git`) are built; no product has the `git.remote` setting or shows the line
  yet. `GitCredential.ResolveAsync` reads a remote's login from a secret reference limited to the kinds a service takes, and `DbDataKit.Testing.Git`'s
  `AuthenticatedGitServer` is a test remote that asks for a login.
- No group key change exists: a stolen machine keeps a group key that still opens the group's state, and the group's secrets until they move to
  OpenBao (OPENBAO-3).

## What a service keeps, and how each kind is backed up

Everything a service, the host service or the signer keeps is one of five kinds, each backed up one way. Anything that is none of the five is
rebuildable, a cache or a log, and is not backed up. A file that is the only copy of something and fits none of the five is a fault to fix.
Parts of this are planned: the recovery key pair, the signed key backup and the console's copy of machine files do not
exist yet. How each file is backed up today, a sixth kind (a copy of the volume) included, is the list in docs/backup-and-recovery.md, "Every
file and folder and its backup"; this table is where that list is going.

| Kind | Backed up how | What it holds |
| --- | --- | --- |
| Keys | planned: encrypted to the suite's recovery key and signed by the machine that made the backup (today: `dbdatakit key export` for the master key, `signer export-root` for the root) | each host's master key, machine key and suite certificate key; the OpenBao seal key, node certificate and recovery key (the reconciler's key is issued again, not restored); the signer's issuing and policy keys and its sealed root export; each service's key ring (`secrets/keys/`) |
| Secrets | as they are already encrypted | each service's secret store (`secrets/`), which also holds the console's signing, publisher and group keys and the services' certificate passwords; OpenBao's Raft snapshots |
| Configuration (git) | the console's configuration repository, pushed to its remote | what the repository holds today, including the hand edits it takes back from the Gateway's and the Runner's copies; the Gateway's, the Runner's and the Workspace's local copies of their folders `servers/<instance id>/`, which the repository holds, so a server that loses its copy is sent it again (a hand edit to a copy that the console has not taken back yet is in no backup); the Gateway's and the Runner's `vaults/`; the files a service needs before it can reach the console (`host.yaml`, each service's settings file, the console's `instances.yaml` and `state-connections.json`), as CONFIG's open design "Bootstrap and per-machine values" decides |
| Content (git) | each repository pushed to its remote | Workspace projects; the console's knowledge projects, whose authoring moves to the Workspace (KNOWLEDGE) |
| State (database) | `state backup` | each service's state: the Gateway's apps, semantic models, views and dashboards, its mask key, audit records, the Runner's published packages and run logs |

Not backed up:

- A service's TLS certificate and its `trust/` folder: a service that loses them joins again.
- The console's `dataprotection/` keys, which protect the refresh tokens of people signed in through the identity home: those people sign in
  again.
- Caches and build output, downloaded releases, recovery reports (made again at the next report), and logs (kept for their retention period).

### The suite's recovery key (planned)

The suite will make one recovery key pair at install. The public half will be in the signed trust policy, so a host or the signer can encrypt
its keys into a backup with no person present, and the hosts and the signer will refuse a public key the policy does not carry. The private half
goes to the administrator once and is kept on no machine of the suite. A recovery then needs that one key, with the state backups, the git
remotes and OpenBao's snapshots restored as they are today. Each key backup will be signed by the suite certificate of the machine that made it,
and a restore will refuse a backup whose signature does not chain to the suite's root. One key is the default; splitting it into shares, any two
of three opening it, is an option for a stronger setup.

An administrator will check their recovery key without restoring anything: proof that they hold it, the age of the newest backup, and the
machines whose keys it holds. A full practice recovery into a spare install is a separate, rarer exercise.

### Open questions

- The signer's records (join tokens, issued and revoked certificates): the host already keeps daily copies sealed under its master key when
  `signer.backup_directory` is set (docs/host-service.md). Whether they join the signer's keys in the key backup, since one is useless without
  the other.
- Saved but uncommitted Workspace changes are in no backup. A feature could commit saved work to a draft branch, with a setting per project or
  branch that decides whether that is done or the work stays only saved.
- Why the console's `instances.yaml` is kept out of its configuration repository today, to be known before it moves.
- Where the administrator keeps the private half of the recovery key, and how a console page can check it without the key being exposed to the
  page.
- Whether a restore accepts the key backup of a machine that has since been revoked or forgotten, which is the case of a lost machine.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| BACKUPRESTORE-1 | The host's upgrade through the backup set (`docs/backup-and-recovery.md`, "The backup set"): `dbdatakit upgrade` takes a snapshot of each service into its part of the set, with the services stopped, as its way back when `host.yaml` names no state database (where it refuses today), and `upgrade rollback` restores it (the state with `state restore`, the volume from the snapshot's `volume/`). Every upgrade's way back also holds each service's volume copy from the set, and a rollback puts the volumes back with the state and the host folders, so an old image never finds files a newer one rewrote. The way back record (`host-rollback/1`) names the snapshot of each service. A service can change what it writes into `/backup`, so the restore trusts no snapshot the service could have changed: the host signs each finished snapshot's manifests (`manifest.json`, `volume.json`) with its suite certificate, and the restore refuses a snapshot whose signature does not verify; the host moves each finished snapshot into a root-owned folder the service cannot change | none | M | host suite: an upgrade on a machine with no `state` section keeps a snapshot of each service in `/etc/dbdatakit/backups/<service>`, and its rollback brings back a file the new image rewrote in the volume; a rollback refuses a snapshot whose `volume.json` was changed after the host signed it, and a service cannot change or remove a finished snapshot; servers suite: after one interval the four subfolders hold a snapshot with the state and `volume.json`, and each recovery report gives its time |
| BACKUPRESTORE-2 | The suite's recovery key pair ("The suite's recovery key" above), its public half in the signed policy, where the hosts' part carries it too (`docs/suite-trust.md`, "Each peer's part of the policy"), and the key backup encrypted to it, which holds the set a restore needs: the signer's keys and records (its approvers, the revocations, the policy's number; TRUST), the sealed root export and each cluster's seal and recovery export (`dbdatakit key export`; TRUST, OPENBAO), the host service's master key (from which each service's key is derived; `docs/host-service.md`, "Moving the master key to another machine"), the group-state keys, and each zone's OpenBao Raft snapshots, so a restore on a new machine opens every service's store, the groups' state and every zone's secrets | BACKUPRESTORE-1 | S | a restore of the set on a new machine opens each service's store and the groups' state, the signer issues and signs again, and a zone's cluster restored from its Raft snapshot serves its secrets |
| BACKUPRESTORE-3 | The recovery page on the console, the `health` lines (no backup in N days), and the CI drill that restores all four services from one set onto the images of a given digest; the drill shares its test with the upgrade's rollback (`HostUpgradeDockerTests`); what the recovery page lists of each machine's own files (`host.yaml`, `instances.yaml`, the settings files in the host's folders) follows CONFIG's open design "Bootstrap and per-machine values" | BACKUPRESTORE-1 | M | the drill in the servers suite: four service containers restored from one set serve their published definitions and runs; Playwright of the recovery page |
| BACKUPRESTORE-4 | The console's central configuration repository, which holds every Gateway's and Runner's configuration and every change to it (`DbDataKit/README.md`, "The servers' configuration"), pushed to its `git.remote`, with its `health` line (a Workspace project's remote is the Workspace's own: DbDataWorkspace/README.md, "A project that follows a git remote"; the shared pusher, health line and test git server are in `Shared/`). It waits for the recovery design: pushing needs the remote's login, and the console reads no secret (`NoVaultReads`), so the design settles who reads that login: the console reads this one `vault:` reference, a holder that reads secrets (the host service or its signer) pushes for the console, or only remotes with no login are allowed for now |  | M | a commit in the central configuration repository is pushed to a test remote; a failing push shows on the health line and the commit stands |
| BACKUPRESTORE-5 | A group-state key change after a stolen machine: the console makes a new group-state key, hands it to every live instance and re-encrypts the group's state; the stolen instance is forgotten, which revokes its certificate and ends its vault sign-ins (TRUST); the secrets it could read are rotated in the vault; the old key is kept only to restore old backups | OPENBAO-3 | M | after the change the old key opens nothing and every instance serves with the new one |
| BACKUPRESTORE-6 | The console's setup checklist gets its git-remote step: today it lists the git remote as "not available"; the step opens the screen where the central configuration repository's `git.remote` is set and is finished when its last push succeeded (never by a click), skippable like the other steps | BACKUPRESTORE-4 | S | vitest of the checklist: the step is open with no remote, finished once the central repository's health line shows a successful push; Playwright: the step opens the remote's screen |

## Needs from other subjects

- OPENBAO-3: the groups' secrets leave group state for the vault, so a group-state key protects only the group's state.

## Proposed decisions

### BACKUPRESTORE-P2: snapshots on by default under the host service, on the same machine (awaiting the owner)

A person installs the suite with the host service and sets nothing about backups. Today each server writes a snapshot of its state and a copy of
its volume every day into `/etc/dbdatakit/backups/<service>` and keeps seven. On a console with a large Workspace (projects with no git remote), that
is seven copies of those projects on the same disk.

- **A (built, recommended):** on by default, daily, seven kept, on the machine. A fresh install has a restore point from its first day; Monitoring
  warns when one is missing or old. The docs tell the administrator to keep the folder on another disk or copy it off the machine.
- **B:** off until the administrator sets the set on the Restore page. No disk is used unasked, but an install that never sets it has no restore
  point, and Monitoring shows a warning for every server from the first day.

### BACKUPRESTORE-P3: the machine's files stay out of the backup set (awaiting the owner)

A machine is lost. The administrator has each server's snapshots from the set, but `host.yaml` and the settings files in the host's folders (for
example `/etc/dbdatakit/runner/server.yaml`) are not in them; `instances.yaml` and `state-connections.json` are, in the console's volume copy.

- **A (built, recommended):** leave them out until CONFIG's open design "Bootstrap and per-machine values" says where per-machine values live. A
  settings file can hold a password in clear today, and a snapshot must not; the host's backup command (docs/host-service.md, "Planned changes")
  copies them beside the set.
- **B:** copy them into each snapshot as they are. One folder then restores a machine, but a password in clear in a settings file is copied into
  every snapshot and every copy of it.

## Shared areas touched

- `DbDataKit.State.Engines` (housekeeping), `DbDataKit.Secrets.*`, `DbDataKit.Config.Git`, the console's Monitoring.
- `docs/backup-and-recovery.md`, `docs/ui-editors.md`.
