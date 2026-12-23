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
| **The state databases**: users and passkeys, join tokens, audit, approvals, run history, published packages and definitions, bindings | The database's own backups **and** `state backup` of each service | `state backup --to <folder>`, `state restore --from <folder>`; each service does it on a schedule when `state.housekeeping.backup_directory` is set |
| **The console's configuration repository** (connections, bindings, agents, skills) and **the Gateway's** (`config/`) | Git history on the machine. No product pushes it to a remote | push it yourself, or copy the volume |
| **The console's `instances.yaml`**, the **services' certificates**, **`dataprotection/`** | Only a copy of the volume | copy the volume while the service is stopped |
| **The signer's records** (`signer/signer-records.json` in the console's volume: the join tokens, the certificates it issued and revoked, the policy's number) | Only a copy of the volume; without one, every server and machine joins again ([suite-trust.md](suite-trust.md#the-signer)) | copy the volume while the console is stopped |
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

Every service (the console, the Workspace, the Gateway, the Runner) takes the same snapshot of its own state in its own process when the
`housekeeping:` part of its `state:` section names a folder (`backup_directory`, `backup_every_hours`, `backup_keep`;
`Shared/src/DbDataKit.State.Engines/README.md`, "Housekeeping"). Each run is recorded in the service's run history as `state-backup`. Each service
writes its own snapshots: there is no one backup set for the whole suite.

**Planned.** One backup set for every service, in one place the console sets.

The state backup does not hold the volume.

## The keys

A secret store is useless without the key that encrypted it, and a key bound to a machine (DPAPI, the host's master key, a TPM) cannot be read on
another. So the key is backed up on its own.

On a machine the host service runs, every service's key ring is wrapped with a key the host derives from its master key. Export the master key once:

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
seconds. The credential is a secret reference read for each push and given to git only through its credential callback. No product reads a
`git.remote` setting yet, so set the remote on the repository yourself (`git remote add origin ...`) and push from a schedule of your own.

## The recovery drill

Practise this once on a spare machine; the steps are the order that works.

1. **Install** the same release of the suite on the new machine (`docs/releases.md`, `docs/host-service.md`). The install checks who signed the
   release; a snapshot of a branch other than `main` needs `--trust-release-commit <commit>`, the commit `dbdatakit status` named on the old machine
   ([host-service.md](host-service.md#signed-releases)).
2. **Restore the keys** before any service starts: `dbdatakit key import <file>` on a host machine, or `secret key-restore <file>` for each service
   installed without the host.
3. **Restore the host folders and volumes** you copied: the settings files, the console's volume with `instances.yaml` and its configuration
   repository.
4. **Restore the state**: point the settings at an empty state database, then `state restore --from <folder>` for each service. `state show`
   lists the modules at this program's versions.
5. **Start** the services, **sign in**, open the Health page and read the data you backed up. Run `state verify --snapshot <folder> --db` if you
   want proof.
6. **Join again** each server whose certificate or volume was not restored: make a new command on the Add a server screen and run it on that server.

A drill that fails at a step is a finding: fix it before you need it.
