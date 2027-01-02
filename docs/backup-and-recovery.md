# Backup and recovery

What to back up, with which command, and how to get a lost install back. Where each setting and key lives, and what losing each one costs, is in
[configuration.md](configuration.md).

The console's **Restore** page, under Servers, shows these parts for every server it manages: each key and certificate with when it expires or was
last rotated, each piece of configuration with its files on each machine, and each server's state database with its last backup. Its Overview names
what needs a look first, such as a key ring no backup covers or a state backup that failed
([configuration.md](configuration.md#the-consoles-restore-screens)).

| Part of the suite | How it is protected | Command or setting |
| --- | --- | --- |
| **The host's master key**, on a machine the host service runs | An export sealed under a passphrase, made by hand. **Never in git**, and the passphrase is kept apart from the file | `dbdatakit key export <file>`, `dbdatakit key import <file>` |
| **The ODBC proxy's secret store**, on its Windows machine | Its key is bound to the machine by Windows DPAPI, so a copy does not open on another machine. A new proxy gets its sources and their logins again when the console publishes them | [odbc-proxy.md](odbc-proxy.md) |
| **The state databases**: users and passkeys, join tokens, audit, approvals, run history, published packages and definitions, bindings | The database's own backups **and** `state backup` of each service | `state backup --to <folder>`, `state restore --from <folder>`; each service writes a snapshot on a schedule into its part of [the backup set](#the-backup-set) |
| **The host's own files** in `/etc/dbdatakit`: `host.yaml` (the services, their images, the network, the state section) and `host-keys/` (the master key's ring; the OpenBao node's `vault-seal.json`, `vault-node.json`, `vault-reconciler.json` and `vault-recovery.json`, wrapped under the master key; the machine key; and `suite/`, the host's suite certificate and its key) | `host.yaml` only by a copy you make. The master key by its export, which holds the master key only. The OpenBao node's files, the machine key and `suite/` only by a copy of the folder; the OpenBao node's files and the suite key open only with the master key, and a host that loses its machine key or `suite/` joins again | `dbdatakit key export <file>`, and a copy of `host.yaml` and of `host-keys/` |
| **The signer's keys and records**. With the host running the signer in its own container `dbdatakit-signer`: the host folder `/etc/dbdatakit/signer`, mounted at `/data` in that container (`secrets/` with the root, issuing and policy keys, and `records/signer-records.json`). With the signer in the console's process: the console's secret store and `signer/signer-records.json` in the console's volume | The keys only by a copy of the whole folder, taken while the signer is stopped, which opens only with the same host master key; the sealed root export replaces a stolen issuing or policy key but cannot bring back a lost one. The records by the host's sealed daily copies in `signer.backup_directory`, or by a copy of the folder or of the console's volume. Losing the keys makes the signer start with a new root, and every server and machine joins again ([suite-trust.md](suite-trust.md#the-signer)) | `dbdatakit signer export-root <file>`, `signer: {backup_directory: <folder>}`, `dbdatakit signer restore <file>` |
| **The secrets in OpenBao** on a machine whose zone runs an OpenBao node | The node's Raft files, in the container volume `dbdatakit-vault` of the container `dbdatakit-vault`, encrypted under the zone's seal key in `host-keys/vault-seal.json`. With `vault.backup_directory` set, the host keeps a snapshot each day ([vaults.md](vaults.md#snapshots-of-the-cluster)) | otherwise copy the volume while the node is stopped |
| **The console's configuration repository** (connections, bindings, agents, skills, the servers' configuration folders under `servers/`) | Git history in the console's volume. No product pushes it to a remote | push it yourself, or copy the volume |
| **The Gateway's `config/`**, the Runner's and the Workspace's configuration files | A local copy of each server's configuration folder in the console's configuration repository, written by the server and not kept in git there. A new server gets its folder again from the console | none of its own: the console's repository holds it |
| **The console's `instances.yaml`** and **`state-connections.json`** | Only a copy of the console's volume | copy the volume while the console is stopped |
| **The Workspace's projects** | Each project's git history | push each project to a remote of your own |
| **The data in your own databases** | Your database backups | not the suite's |

## The state backup

`state backup --to <folder>` writes a snapshot of the service's state to `<folder>/state-<UTC time>` **while the service keeps running**. It is the
snapshot `state export` writes (format `state-snapshot/1`: a manifest with every module's version and each file's size, row count and SHA-256), so
there is one format to know. On PostgreSQL it reads in one transaction, so it is consistent as of its start while writers go on. On SQL Server it
reads committed rows table by table: a row written while it runs can be in one table and not yet in another, so take it at a quiet time or use the
database's own backup there. It is written to a `.partial` folder and renamed only after it was re-hashed against its own manifest: **a folder named
`state-<time>` is a backup that verified**. The secrets in it are as stored, encrypted. The keys that decrypt them are not in it: they are in the
service's key ring and the host's master key.

`state restore --from <folder>` restores into the **empty** database the service's settings name, with the service stopped:

- Given a folder of backups, it takes the newest. Given one backup, it takes that one.
- The backup is checked against its manifest **before the target is touched**: one changed byte stops the restore and leaves the database as it was.
- A database that already holds a module is refused, naming it: a restore never merges into live data. A backup made by a newer program than this
  one is refused.
- A failed import empties the target again, so it can be retried. Afterwards the modules are migrated to this program's versions.

`state verify --snapshot <backup> --db` then compares the restored database with the backup, table by table.

Every service (the console, the Workspace, the Gateway, the Runner) takes the same snapshot of its own state in its own process, on a schedule,
into its part of the backup set (below). Each run is recorded in the service's run history as `state-backup`.

`state backup --to <folder>`, run by hand, does not hold the volume; a snapshot of the backup set does.

## The backup set

The backup set is one place for every server's snapshots. Each server (the console, each Gateway, Runner and Workspace) writes into its own
subfolder of it, named for the service: `console`, `gateway`, `runner`, `workspace`. Each snapshot holds two parts:

- the server's state, as `state backup` writes it (above);
- a copy of the part of the server's volume a restore needs: `volume/`, with `volume.json` (format `volume-copy/1`) listing each file's path, size
  and SHA-256.

A snapshot is renamed from `state-<time>.partial` to `state-<time>` only after both parts were checked against their manifests, so a folder named
`state-<time>` holds a state and a volume copy that verified. On a Runner under the host service:

```
/etc/dbdatakit/backups/runner/state-20270102T030000Z/
  manifest.json              the state snapshot's manifest, with its data files beside it
  volume.json                the volume copy's manifest
  volume/runner.yaml
  volume/connections/sales.yaml
  volume/secrets/secrets.yaml
```

**What the volume copy holds.** The volume's entries that [the list below](#every-file-and-folder-and-its-backup) backs up as Configuration,
Secrets, Content or Copy of the volume. It never holds a key: the key ring (`secrets/keys/`) and the signer's records are left out, so a snapshot
alone does not open the secret store it holds. The secret store is copied as stored, encrypted; its keys are backed up as keys (above). A Workspace
leaves out each project that follows a git remote (`projects/<id>/` and its `workspaces/<id>/`), since the remote holds it; `volume.json` names
what was left out. A repository's objects are copied after its references, so every reference copied names an object the copy holds.

No snapshot holds a password in clear. A configuration file (YAML) that holds a secret's value written out, such as `password: hunter2` or a
connection string with `Password=hunter2` under `connection` or `connection_string`, is left out of the copy, and `volume.json` names it with
`(it holds a secret's value)`. Replace the value with a secret reference (`secret:`, `env:`, `file:` or `dpapi:`) and the next snapshot copies the
file. The console's copy holds `servers/` and the repository's history `.git/`, which include each Gateway's `server.yaml`; the console never takes
a file with a secret's value into its repository ([DbDataKit/README.md](../DbDataKit/README.md#the-servers-configuration)), so what those hold
is a reference. Example: Ana writes the Gateway's state password into its `server.yaml` as
`connection: "Host=db;Username=gateway;Password=hunter2"`; the console's Servers card holds that Gateway back naming `server.yaml` and
`connection: Password`, and the file reaches neither the repository nor any snapshot until the password is `secret:state-db`.

The copy follows no link: a link in the volume is skipped, and each file is opened and then checked to be the file at its path, so a link put in a
file's place while the copy runs fails the snapshot, naming the file.

**The machine's files stay out of the set.** `host.yaml` and the settings files in the host's folders (for example
`/etc/dbdatakit/runner/server.yaml`) are not in the snapshots, because a settings file can hold a password in clear and a snapshot must not; copy them
with the host's folder. The console's `instances.yaml` and `state-connections.json` are in its volume copy, with references to their passwords. Where
each per-machine value lives, and so how these files are backed up, follows CONFIG's open design "Bootstrap and per-machine values". The host's keys
never go beside the set: the set holds each service's encrypted store, and the master key beside it would open every one
([docs/host-service.md](host-service.md#planned-changes)).

**Where a server writes.** The first of these that names a folder:

1. Under the host service: the folder the host mounts at `/backup` in the service's container, `/etc/dbdatakit/backups/<service>` on the machine
   (the variable `DBDATAKIT_BACKUP` tells the service). The host makes it for the service's account, closed to other accounts. A server under the
   host therefore writes a snapshot every day and keeps seven, until the set says otherwise, so a fresh install has a restore point from its first
   day with nothing set. The snapshots are on the same machine: on a console with a large Workspace (projects with no git remote) that is seven
   copies of those projects on its disk. Put `/etc/dbdatakit/backups` on another disk, or copy it off the machine (below).
2. The set's folder, for a server run as a program: `<directory>/<service>`. A folder inside the server's own volume is refused, since the
   snapshots would be lost with the volume they bring back: the server writes none, and its report and the Monitoring page say why.
3. The server's own `state.housekeeping.backup_directory`, for a server with no console.

How often and how many are kept come from the set, or else from the server's own `backup_every_hours` and `backup_keep`.

**The set's file.** `backup.yml` (format `backup-set/1`) at the root of the console's configuration repository:

```yaml
schema: backup-set/1
directory: /srv/dbdatakit-backups   # for servers run as programs; each writes into its own subfolder
every_hours: 24
keep: 7
```

`every_hours` is from 1 to 720 (30 days) and `keep` from 1 to 100; a file with another value is refused, naming the key.

An administrator sets it on the Restore page's State tab, or with the operations `backup-set show` and `backup-set set`. The console copies the file
into each Gateway's, Runner's and Workspace's configuration folder (`servers/<instance id>/backup.yml`), which reaches each server with the rest of its
folder; a server that joins later gets it at the next pass. A file that does not read is refused when it is saved, named on the card when it was
changed by hand, and not copied: each server keeps the set it last received.

**Seeing it.** Each server's recovery report gives the folder, the interval, the count and its last snapshot; the Restore page's State tab shows
them, and the Monitoring page shows how old each server's newest snapshot is, with a warning when it is more than twice its interval old or no folder
is set, and a failure when the last one failed, with why.

**Free space.** A server writes no snapshot when the disk of its backup folder would keep less than 1 GiB free beside room for one more snapshot as
large as its newest. The run fails before anything is written, and the Monitoring page's row says how much is free and how much is needed, for
example `The last snapshot failed: No snapshot was written: the disk of the backup folder has 800 MiB free, and a snapshot needs 1.4 GiB`. Free
space there, lower `keep`, or move the folder to another disk; the next run tries again at its interval.

**Restoring a server from it.** With the service stopped, `state restore --from <its subfolder>` takes the newest snapshot's state. The volume copy
goes back by copying `volume/` over the service's volume. The restore in the suite's code trusts nothing in `volume.json`: it checks each file
against it first, and refuses the whole copy, writing nothing, when `volume.json` names another service than the one restored, a path that is
rooted or has `..`, or a path a copy of that service's volume never holds (the key ring, say), or when a link is on the way of a file in the
snapshot or in the volume.

**Copy it off the machine.** Each machine's part of the set is in `/etc/dbdatakit/backups`: keep it on another disk, or copy it to another place.

## The keys

A secret store is useless without the key that encrypted it, and a key bound to a machine (DPAPI, the host's master key, a TPM) cannot be read on
another. So the key is backed up on its own.

On a machine the host service runs, every service's key ring is wrapped with a key the host derives from its master key. The export holds the
master key only: the key rings stay in the services' volumes, and a copy of each volume, taken while the service is stopped, is their backup. Such
a copy opens only on a host that holds the same master key or its import. Export the master key once:

```
$ sudo dbdatakit key export /root/dbdatakit-master.yaml        # asks for a passphrase of at least 12 characters, twice
$ sudo dbdatakit key import /root/dbdatakit-master.yaml        # on the new machine, before its services start
```

Export it again after each `dbdatakit key rotate`: the rotation deletes the old master key, and an export made before it no longer opens the
services' key rings ([host-service.md](host-service.md#rotating-the-master-key)).

The host in a VM on Hyper-V seals its master key to the VM's virtual TPM, and the TPM's state opens only with a key protector of the Windows
machine that made the VM ([vm-keeper.md](vm-keeper.md#the-master-key-on-hyper-v)). A copy of the VM's folder on another machine starts, but its
services cannot open their key rings. Before you move the VM, export the master key inside it, copy the file out (over SSH as the user `core`,
with a key given at `vm create --ignition`, [vm-keeper.md](vm-keeper.md)), and import it in the VM on the new machine before its services start:

```
dbdatakit vm run --folder <dir> -- key export /var/lib/dbdatakit/master-export.yaml < passphrase.txt
ssh core@<the VM's address> sudo cat /var/lib/dbdatakit/master-export.yaml > master-export.yaml    # vm status prints the address
```

A program that keeps its own key ring outside the host, such as a service run from a build folder for development, backs it up with the shared
secret verbs, run as the account that owns the program's folder:

```
secret key-backup D:\vault\dbdatakit-secret-key.yaml          # asks for a passphrase of at least 12 characters, twice
secret key-restore D:\vault\dbdatakit-secret-key.yaml         # on the new machine: asks for the passphrase
```

- Both files are the format `secret-key/1` (`docs/formats.json`): each key sealed with AES-256-GCM under a key derived from the passphrase
  (PBKDF2-SHA256, 600,000 rounds). They say nothing about the machine.
- **Restoring stores each key under the new machine's own protection**: a key that DPAPI bound to the old machine or account is re-keyed to this
  one. A key the ring has is kept, never replaced. The backup's active key becomes the active one only in a ring that has none (`--activate` makes
  it so in one that has).
- A wrong passphrase, a changed file or a key moved to another id is refused before anything is stored.
- **Without a backup** a key file that cannot be read on this machine says so and names the command. The secrets it protected cannot be read, and
  the way on is to set them again ([configuration.md](configuration.md#keys-key-rings-and-certificates) says what each one costs).
- Keep the file and the passphrase in different places, and out of git. The secrets themselves can also be exported (`secret export`, under a
  passphrase) to move a service.

## Git remotes

The library `GitRemotePusher` (`DbDataKit.Config.Git`) pushes a configuration repository after each commit: the commit is made first and never
waits for, or fails because of, the remote. A push that fails is recorded with the remote's words, the token taken out, and tried again every 30
seconds. The credential is a secret reference read for each push and given to git only through its credential callback. While a push fails, the
`git-remote` line of a service's `health` (`GitRemoteProbe`) is degraded with the remote's words; the commits stand. No product reads a
`git.remote` setting for its configuration repository yet, so set the remote on the repository yourself (`git remote add origin ...`) and push
from a schedule of your own.

A Workspace project can follow a git remote: its drafts are pushed there and merged through pull requests, so the remote holds the project's
history ([DbDataWorkspace/README.md](../DbDataWorkspace/README.md#a-project-that-follows-a-git-remote)).

## Every file and folder and its backup

Each file and folder a service, the signer or the host writes is in the list below, with the way it is backed up. The kinds are the ones of the
Restore page:

- **Keys**: each one its own way, which its row names. The host's master key by `dbdatakit key export`, which holds the master key only, and
  the suite's root by `dbdatakit signer export-root`, both by hand. The signer's records by the host's sealed daily copies. A service's key ring
  without the host by `secret key-backup`. Every other key only by a copy of its folder or volume: a service's key ring under the host, the
  signer's issuing and policy keys, the machine key, the host's suite certificate and the OpenBao node's files. A copy of a key ring that the
  master key wraps opens only on a host that holds that master key or its import.
- **Secrets**: a copy of the volume, taken while the service is stopped. The values are encrypted, and the keys that open them are backed up as keys.
- **Configuration**: the console's configuration repository, in git in the console's volume. The files a service reads before it reaches the
  console (`settings.yaml`, `server.yaml`, `host.yaml`) are copied by hand.
- **Content**: each repository's own git history. A Workspace project that follows a git remote is in that remote; push any other to a remote
  of your own.
- **Copy of the volume**: only a copy of the service's volume, taken while the service is stopped. No product makes it, and these files are not
  in any git repository.
- **State**: `state backup` of each service, and the database's own backups.
- **Not backed up**: the file is made again, fetched again or given again, or it is a cache, a lock or a log. The last column says which.

The places:

- **data folder**: `/data` in the service's container, the host folder `/etc/dbdatakit/<service>` on the machine (`/etc/dbdatakit/signer` for the
  signer's container).
- **volume**: `/volume` in the service's container, the container volume `dbdatakit-<service>` on the machine. `vault` is the volume
  `dbdatakit-vault` of the OpenBao node's container, and `state` the volume `dbdatakit-state` of the state container the host starts.
- **host folder**: `/etc/dbdatakit`, which the host's container mounts.
- **logs folder**: the machine's shared logs folder, `/var/log/dbdatakit` on Linux and `C:\ProgramData\DbDataKit\logs` on Windows. Services run
  from folders of their own under one folder keep it as `logs` beside them ([install.md](install.md#logs-and-the-startup-failure-file)).

A service run as a program, without the host, keeps its data folder and its volume in one folder.

A test fails when a service writes a path the list does not name: the servers suite starts the console, a Gateway, a Runner and a Workspace,
joins them, copies their configuration, publishes a package and runs a task, then walks their folders and the logs folder; the host image's check does the same for `/etc/dbdatakit`. A new file
is added to the list in `Shared/src/DbDataKit.Recovery/RecoveryFiles.cs`, and the table here is changed with it: another test holds them the same.
The host image's check runs on a machine with no .NET, so it reads this table with a Python copy of the matching rule
(`DbDataHost/tests/host-files-listed.py`). Both copies pass the same cases, `Shared/tests/DbDataKit.Recovery.Tests/matching-cases.json`, in
the Recovery suite and in the script tests, so they cannot drift apart.

| Who | Where | Path | Backed up as | What it holds | Why it is not backed up |
| --- | --- | --- | --- | --- | --- |
| console | data folder | `join-request.yaml` | Not backed up | The join request, until the service joins. | It works once: a service that has not joined is given a new one. |
| console | data folder | `logs/` | Not backed up | The startup logs. | Logs are kept for their retention period. |
| console | volume | `secrets/secrets.yaml` | Secrets | The service's secret store: the password of its state login and of its certificate, and every secret stored on it. |  |
| console | volume | `secrets/keys/` | Keys | The key ring of the secret store, kept by a copy of the volume with the store. Under the host it is wrapped with a key derived from the host's master key, so the copy opens only with that key or its export; without the host, `secret key-backup` exports it. |  |
| console | volume | `secrets/keys.lock` | Not backed up | The lock held while the key ring makes its first key. | A lock. |
| console | volume | `trust/` | Not backed up | The service's suite certificate, the suite's root and the policy it holds. | A service that loses it joins again. |
| console | volume | `logs.db*` | Not backed up | The service's log and the detail of each failure. | Logs are kept for their retention period. |
| console | volume | `state.db*` | State | The service's state, when its settings name no state database. |  |
| gateway | data folder | `join-request.yaml` | Not backed up | The join request, until the service joins. | It works once: a service that has not joined is given a new one. |
| gateway | data folder | `logs/` | Not backed up | The startup logs. | Logs are kept for their retention period. |
| gateway | volume | `secrets/secrets.yaml` | Secrets | The service's secret store: the password of its state login and of its certificate, and every secret stored on it. |  |
| gateway | volume | `secrets/keys/` | Keys | The key ring of the secret store, kept by a copy of the volume with the store. Under the host it is wrapped with a key derived from the host's master key, so the copy opens only with that key or its export; without the host, `secret key-backup` exports it. |  |
| gateway | volume | `secrets/keys.lock` | Not backed up | The lock held while the key ring makes its first key. | A lock. |
| gateway | volume | `trust/` | Not backed up | The service's suite certificate, the suite's root, the policy it holds and its links (`links.json`). | A service that loses it joins again. |
| gateway | volume | `logs.db*` | Not backed up | The service's log and the detail of each failure. | Logs are kept for their retention period. |
| gateway | volume | `state.db*` | State | The service's state, when its settings name no state database. |  |
| runner | data folder | `join-request.yaml` | Not backed up | The join request, until the service joins. | It works once: a service that has not joined is given a new one. |
| runner | data folder | `logs/` | Not backed up | The startup logs. | Logs are kept for their retention period. |
| runner | volume | `secrets/secrets.yaml` | Secrets | The service's secret store: the password of its state login and of its certificate, and every secret stored on it. |  |
| runner | volume | `secrets/keys/` | Keys | The key ring of the secret store, kept by a copy of the volume with the store. Under the host it is wrapped with a key derived from the host's master key, so the copy opens only with that key or its export; without the host, `secret key-backup` exports it. |  |
| runner | volume | `secrets/keys.lock` | Not backed up | The lock held while the key ring makes its first key. | A lock. |
| runner | volume | `trust/` | Not backed up | The service's suite certificate, the suite's root, the policy it holds and its links (`links.json`). | A service that loses it joins again. |
| runner | volume | `logs.db*` | Not backed up | The service's log and the detail of each failure. | Logs are kept for their retention period. |
| runner | volume | `state.db*` | State | The service's state, when its settings name no state database. |  |
| workspace | data folder | `join-request.yaml` | Not backed up | The join request, until the service joins. | It works once: a service that has not joined is given a new one. |
| workspace | data folder | `logs/` | Not backed up | The startup logs. | Logs are kept for their retention period. |
| workspace | volume | `secrets/secrets.yaml` | Secrets | The service's secret store: the password of its state login and of its certificate, and every secret stored on it. |  |
| workspace | volume | `secrets/keys/` | Keys | The key ring of the secret store, kept by a copy of the volume with the store. Under the host it is wrapped with a key derived from the host's master key, so the copy opens only with that key or its export; without the host, `secret key-backup` exports it. |  |
| workspace | volume | `secrets/keys.lock` | Not backed up | The lock held while the key ring makes its first key. | A lock. |
| workspace | volume | `trust/` | Not backed up | The service's suite certificate, the suite's root, the policy it holds and its links (`links.json`). | A service that loses it joins again. |
| workspace | volume | `logs.db*` | Not backed up | The service's log and the detail of each failure. | Logs are kept for their retention period. |
| workspace | volume | `state.db*` | State | The service's state, when its settings name no state database. |  |
| console | data folder | `settings.yaml` | Configuration | The console's settings: its listen address, its state section, its sign-in and delivery settings. |  |
| console | data folder | `FIRST-RUN.txt` | Not backed up | The setup link of a new install. | It works once; `sudo dbdatakit console setup link` makes another. |
| console | volume | `tls.pfx` | Not backed up | The console's certificate, with its password in the secret store. | The console makes a new one and the servers' links follow the suite's policy. |
| console | volume | `tls.cer` | Not backed up | The public half of the console's certificate. | It is written again with the certificate. |
| console | volume | `.git/` | Configuration | The history of the console's configuration repository. |  |
| console | volume | `.gitignore` | Configuration | The list of what the configuration repository keeps out of git. |  |
| console | volume | `.gitattributes` | Configuration | The repository's rule that no file is text to git. |  |
| console | volume | `connections/` | Configuration | A file or folder of the console's configuration repository. |  |
| console | volume | `agents/` | Configuration | A file or folder of the console's configuration repository. |  |
| console | volume | `skills/` | Configuration | A file or folder of the console's configuration repository. |  |
| console | volume | `agent-policy.yml` | Configuration | A file or folder of the console's configuration repository. |  |
| console | volume | `bindings.yml` | Configuration | A file or folder of the console's configuration repository. |  |
| console | volume | `alerts.yml` | Configuration | A file or folder of the console's configuration repository. |  |
| console | volume | `lifecycles/` | Configuration | A file or folder of the console's configuration repository. |  |
| console | volume | `logs.yml` | Configuration | A file or folder of the console's configuration repository. |  |
| console | volume | `outbound.yml` | Configuration | A file or folder of the console's configuration repository. |  |
| console | volume | `trust-policy.yaml` | Configuration | A file or folder of the console's configuration repository. |  |
| console | volume | `backup.yml` | Configuration | A file or folder of the console's configuration repository. |  |
| console | volume | `servers/` | Configuration | Each Gateway's, Runner's and Workspace's configuration folder, named for the server. |  |
| console | volume | `instances.yaml` | Copy of the volume | The servers the console manages: each one's address, kind, group and the ceiling of its roles. The configuration repository keeps it out of git. |  |
| console | volume | `state-connections.json` | Copy of the volume | The state connections the console can move its state to, with references to their passwords. The configuration repository keeps it out of git. |  |
| console | volume | `dataprotection/` | Not backed up | The framework's key ring, which protects the refresh tokens of people signed in through an identity home. | Those people sign in again. |
| console | volume | `recovery/` | Not backed up | The last report of each server the console manages. | Each server reports again when the Restore page is opened. |
| console | volume | `knowledge/` | Copy of the volume | The knowledge project about the install's objects, a folder of files with no git history. |  |
| console | volume | `install-knowledge/` | Copy of the volume | The install's guardrails, a knowledge project of the administrators, a folder of files with no git history. |  |
| console | volume | `knowledge-subjects.json` | Copy of the volume | What exists for the knowledge to be about, as an administrator said it and as the servers' lineage shows it. |  |
| console | volume | `knowledge-index.on` | Not backed up | The mark that the knowledge index was asked for. | The index is made again when it is asked for again. |
| console | volume | `connection-health.json` | Not backed up | The last check of each connection. | The next check writes it again. |
| console | volume | `links.json` | Not backed up | The console's links and each server's last fetch of the policy. | The next call over each link records it again. |
| console | volume | `signer/signer-records.json` | Keys | The records of a signer that runs in the console's process: the join tokens, the certificates it issued and revoked, and the policy's number. Only a copy of the console's volume, taken while the console is stopped, keeps them. A signer in its own container keeps them in `signer/` in the settings folder of the host service (`dbdatakit`). |  |
| console | volume | `signer/signer-records.lock` | Not backed up | The lock held while the signer changes its records. | A lock. |
| gateway | data folder | `config/` | Configuration | The Gateway's settings (`server.yaml`) and its data sources: a local copy of its configuration folder `servers/<instance id>/` in the console's configuration repository, with `.config-copy.json`, the console's commit the files are. |  |
| gateway | data folder | `group/` | Not backed up | The data sources the Gateway's group publishes. | Each instance writes them again from the group's state. |
| gateway | data folder | `identity/` | Not backed up | The first-run file of the Gateway's identity home. | It works once. |
| gateway | volume | `dbdatagateway-selfsigned.*` | Not backed up | The Gateway's own certificate, with its password in the secret store. | The Gateway makes a new one. |
| gateway | volume | `dbdatagateway-public-selfsigned.*` | Not backed up | The certificate of the Gateway's host names, when no other is given. | The Gateway makes a new one. |
| gateway | volume | `development-token` | Not backed up | The token of a Gateway run for development. | Development only. |
| gateway | volume | `export-component/` | Not backed up | The views export component the Gateway installed. | It is installed again from the release. |
| gateway | volume | `run/` | Not backed up | The socket of the Gateway's local admin channel. | A socket. |
| runner | data folder | `server.yaml` | Configuration | The Runner's settings: its listen address, its group, its state section and its sandbox. |  |
| runner | volume | `connections/` | Configuration | The Runner's connection files: a local copy of `servers/<instance id>/connections/` of the console's configuration repository. |  |
| runner | volume | `runner.yaml` | Configuration | The group's settings: a local copy of `servers/<instance id>/runner.yaml` of the console's configuration repository. |  |
| runner | volume | `bindings.yaml` | Configuration | The bindings of the group's package slots: a local copy of `servers/<instance id>/bindings.yaml` of the console's configuration repository. |  |
| runner | volume | `lifecycles/default.yaml` | Configuration | The install's lifecycle (its channels): a local copy of `servers/<instance id>/lifecycles/default.yaml` of the console's configuration repository. |  |
| runner | volume | `backup.yml` | Configuration | The suite's backup set: a local copy of `servers/<instance id>/backup.yml` of the console's configuration repository. |  |
| runner | volume | `.config-copy.json` | Configuration | The console's commit the Runner's copy is. |  |
| runner | volume | `tls.pfx` | Not backed up | The Runner's certificate, with its password in the secret store. | The Runner makes a new one. |
| runner | volume | `tls.cer` | Not backed up | The public half of the Runner's certificate. | It is written again with the certificate. |
| runner | volume | `cache/` | Not backed up | The package versions the Runner runs. | They are fetched again from the state. |
| runner | volume | `build-cache/` | Not backed up | The packages the Runner's integration commands fetched. | A cache. |
| runner | volume | `scratch/` | Not backed up | One folder for each run, while it lasts. | A run's scratch files. |
| runner | volume | `run/` | Not backed up | The sockets its tasks and its local admin channel use. | Sockets. |
| workspace | data folder | `server.yaml` | Configuration | The Workspace's settings: its listen address, its state section and how an app is built. |  |
| workspace | volume | `workspace.yaml` | Configuration | The Workspace's outbound list: a local copy of `servers/<instance id>/workspace.yaml` of the console's configuration repository. |  |
| workspace | volume | `backup.yml` | Configuration | The suite's backup set: a local copy of `servers/<instance id>/backup.yml` of the console's configuration repository. |  |
| workspace | volume | `.config-copy.json` | Configuration | The console's commit the Workspace's copy is. |  |
| workspace | volume | `tls.pfx` | Not backed up | The Workspace's certificate, with its password in the secret store. | The Workspace makes a new one. |
| workspace | volume | `tls.cer` | Not backed up | The public half of the Workspace's certificate. | It is written again with the certificate. |
| workspace | volume | `projects/` | Content | Each project, a git repository. |  |
| workspace | volume | `workspaces/` | Content | Each draft, a worktree of a workspace. What is committed there is in the workspace's repository; changes saved and not committed are in no backup. |  |
| workspace | volume | `builds/` | Not backed up | The output of builds. | A build makes it again. |
| workspace | volume | `integration-cache/` | Not backed up | The packages of integrations the Workspace fetched. | A cache. |
| signer | data folder | `secrets/secrets.yaml` | Keys | The signer's secret store: the suite's issuing key and policy key, and the root until it is exported. Only a copy of the whole folder, taken while the signer's container is stopped, keeps the keys; the sealed root export replaces a stolen issuing or policy key but cannot bring back a lost one. |  |
| signer | data folder | `secrets/keys/` | Keys | The key ring of the signer's store, wrapped with a key derived from the host's master key. Only a copy of the whole folder keeps it, and the copy opens only with that master key or its export. |  |
| signer | data folder | `secrets/keys.lock` | Not backed up | The lock held while the key ring makes its first key. | A lock. |
| signer | data folder | `records/signer-records.json` | Keys | The signer's records: the join tokens, the certificates it issued and revoked, and the policy's number. The host keeps a sealed copy each day where `signer.backup_directory` says, which `dbdatakit signer restore` puts back; a copy of the whole folder keeps them too. |  |
| signer | data folder | `records/signer-records.lock` | Not backed up | The lock held while the signer changes its records. | A lock. |
| host | host folder | `host.yaml` | Configuration | The host's settings: the services and their images, the platform, the network, the master key's protection and the state section. |  |
| host | host folder | `host-keys/` | Keys | The host's master key, a key ring only root reads, sealed to the TPM when `host.yaml` says `master_key: tpm`. `dbdatakit key export` is its backup. |  |
| host | host folder | `host-keys/machine/` | Keys | The machine key, the key the host signs its requests to a console on another machine with: a key ring of its own, which `dbdatakit key export` does not hold. Only a copy of the folder keeps it, and a copy of a key sealed to the TPM opens only on the same machine; a host that loses it joins again: forget the machine first (`sudo dbdatakit host forget <machine>` on the console's machine), which revokes its certificate, and run a new join command. |  |
| host | host folder | `host-keys/rotation.json` | Keys | The record of a rotation of the master key that has not finished. Only a copy of the folder keeps it. |  |
| host | host folder | `host-keys/vault-seal.json` | Keys | The seal key of the zone of this machine's OpenBao node, wrapped under the master key. Only a copy of the folder keeps it, and the copy opens only with the master key or its export. |  |
| host | host folder | `host-keys/vault-node.json` | Keys | The OpenBao node's certificate and key, wrapped under the master key. Only a copy of the folder keeps them, and the copy opens only with the master key or its export. |  |
| host | host folder | `host-keys/vault-reconciler.json` | Keys | The certificate and key with which the host writes its zone's OpenBao rules, wrapped under the master key. A host that loses it asks the signer for a new one. |  |
| host | host folder | `host-keys/vault-recovery.json` | Keys | The cluster's recovery key, on the zone's first node, wrapped under the master key. Only a copy of the folder keeps it, and the copy opens only with the master key or its export. |  |
| host | host folder | `host-keys/suite/` | Keys | The host's suite certificate and its key (`key.json`, wrapped under the master key), the suite's root, the policy, the host's links (`links.json`) and the parts of the policy imported from a file (`imported/`). Only a copy of the folder keeps them, and the key opens only with the master key; a host that loses them joins again and imports its parts again: forget the machine first (`sudo dbdatakit host forget <machine>` on the console's machine), which revokes its certificate; the host of the console's machine then joins by itself, and another machine runs a new join command. |  |
| host | host folder | `suite-root.sealed` | Not backed up | The suite's root, sealed under a passphrase, as `dbdatakit signer export-root` writes it to `suite-root.sealed` in the settings folder of the host service (`dbdatakit`). | It is the root's own backup: move it off the machine, and keep it apart from its passphrase. |
| host | host folder | `egress-lists.json` | Not backed up | Each service's outbound list as the console last gave it. | The console gives every list again after it starts. |
| host | host folder | `vault-audit.json` | Not backed up | The audit log's settings as the console last gave them, and how far the host's rotation and copy have come. | The host asks the console for the settings again; the copy starts again at the beginning of the log's current file, so the syslog server gets that file's lines a second time. |
| host | host folder | `rollback/` | Not backed up | An upgrade's way back: the old images, `host.yaml` and the services' host folders. | It lasts until the upgrade is finished. |
| host | host folder | `backups/` | Not backed up | The machine's part of the suite's backup set: a folder for each service, mounted at `/backup` in its container, with its snapshots (its state and the copy of its volume). | It is the backup: keep it on another disk or copy it off the machine. |
| host | host folder | `host-container/` | Not backed up | The host's record of its own container: its name, image and options. | The install writes it again. |
| host | host folder | `relay/` | Not backed up | The program that serves each container's endpoint. | The host writes it again from its image. |
| host | host folder | `releases/` | Not backed up | The releases the host fetched for an upgrade. | They are fetched again. |
| host | host folder | `host.lock` | Not backed up | The lock an upgrade holds. | A lock. |
| host | host folder | `*.lock` | Not backed up | The lock of a service, held while a command changes it. | A lock. |
| logs | logs folder | `dbdatakit-console/` | Not backed up | The service's startup logs and, on Linux, the file its last failed start left. | Logs are kept for their retention period. |
| logs | logs folder | `startup-failure-dbdatakit-console.txt` | Not backed up | On Windows, the file the service's last failed start left. | The next start that fails writes it again. |
| logs | logs folder | `dbdatakit-gateway/` | Not backed up | The service's startup logs and, on Linux, the file its last failed start left. | Logs are kept for their retention period. |
| logs | logs folder | `startup-failure-dbdatakit-gateway.txt` | Not backed up | On Windows, the file the service's last failed start left. | The next start that fails writes it again. |
| logs | logs folder | `dbdatakit-runner/` | Not backed up | The service's startup logs and, on Linux, the file its last failed start left. | Logs are kept for their retention period. |
| logs | logs folder | `startup-failure-dbdatakit-runner.txt` | Not backed up | On Windows, the file the service's last failed start left. | The next start that fails writes it again. |
| logs | logs folder | `dbdatakit-workspace/` | Not backed up | The service's startup logs and, on Linux, the file its last failed start left. | Logs are kept for their retention period. |
| logs | logs folder | `startup-failure-dbdatakit-workspace.txt` | Not backed up | On Windows, the file the service's last failed start left. | The next start that fails writes it again. |
| vault | volume | (all of it) | Secrets | The OpenBao node's Raft files (the container volume `dbdatakit-vault`): the zone's secrets, encrypted under the zone's seal key. The host snapshots them each day into `vault.backup_directory` when it is set. |  |
| state | volume | (all of it) | State | The database of the state container the host starts (the container volume `dbdatakit-state`). |  |

## The recovery drill

Practise this once on a spare machine; the steps are the order that works.

1. **Install** the same release of the suite on the new machine (`docs/releases.md`, `docs/host-service.md`). The install checks who signed the
   release; a snapshot of a branch other than `main` needs `--trust-release-commit <commit>`, the commit `dbdatakit status` named on the old machine
   ([host-service.md](host-service.md#signed-releases)).
2. **Restore the keys** before any service starts: `dbdatakit key import <file>` on a host machine, or `secret key-restore <file>` for each service
   installed without the host.
3. **Restore the host folders and volumes** you copied: `host.yaml` and the services' settings files; from your copy of `host-keys/`, only
   `machine/`, `suite/` and the `vault-*.json` files (the master key came back in step 2; a copy of `suite/` that holds `key.pem` is from an older
   release: leave it out and join again, as below); the console's volume with `instances.yaml` and its
   configuration repository; each other service's volume, with its key ring and secret store (for a service installed without the host, leave its key ring folder
   `secrets/keys/` out of the copy, because step 2's `secret key-restore` wrote it); and the signer's folder `/etc/dbdatakit/signer`
   with its keys. A machine key sealed to the old machine's TPM does not open on a new one. If this machine joined a console on another machine,
   leave `machine/` out. A host that joins again, because you left out `machine/` or `suite/`, needs its machine forgotten first (`sudo dbdatakit
   host forget <machine>` on the console's machine), which revokes its certificate; the host of the console's machine then joins by itself, and
   another machine runs a new join command. A signer folder with its keys and without its records takes the newest sealed copy: `dbdatakit signer restore <file>`. If the
   signer then refuses renewals because a server proved it holds a newer policy than its records, check what was made since that copy and run
   `dbdatakit signer confirm-restore` ([suite-trust.md](suite-trust.md#a-restored-console)).
4. **Restore the state**: point the settings at an empty state database, then `state restore --from <folder>` for each service. `state show`
   lists the modules at this program's versions.
5. **Start** the services, **sign in**, open the Health page and read the data you backed up. Run `state verify --snapshot <folder> --db` if you
   want proof.
6. **Join again** each server whose certificate or volume was not restored: make a new command on the Add a server screen and run it on that server.

A drill that fails at a step is a finding: fix it before you need it.
