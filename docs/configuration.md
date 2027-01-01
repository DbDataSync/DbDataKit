# Configuration, keys and joins

Where each DbDataKit service (an application service, the host service, the ODBC proxy) keeps its settings, who writes them and what backs them up. Then every key, key ring and certificate: what it protects,
how it is kept, how it is made, whether it expires, and what losing it costs. Read it before you plan a backup, move a machine or rebuild one.

Four kinds of place hold what a DbDataKit service keeps:

- **The data folder** holds what a person reads or edits: the settings file, the join request until the join, `FIRST-RUN.txt` and the startup logs.
  Under the host service it is the host folder `/etc/dbdatakit/<service>/`, mounted at `/data` in the service's container.
- **The volume** holds what the service writes for itself: its secret store and key ring, its certificate, its caches. Under the host service it is
  the container volume `dbdatakit-<service>`, mounted at `/volume`. A service with no `DBDATAKIT_VOLUME_<SERVICE>` set keeps its volume in its data
  folder, so a service installed on its own keeps everything in one folder ([install.md](install.md#the-data-folder-and-the-volume)).
- **The state database**: each service's schemas in a SQL Server or PostgreSQL database, with a login of its own
  ([state-logins.md](state-logins.md)). The instances of a Gateway group or a Runner group share one.
- **The host's own files** on a machine the host service runs: `/etc/dbdatakit/host.yaml`, the master key in `/etc/dbdatakit/host-keys/`, and the
  way back of an upgrade in `/etc/dbdatakit/rollback/`.

Three things back up parts of this, and nothing else does:

- `state backup --to <folder>`, or the `housekeeping:` part of a service's `state:` section, writes a snapshot of that service's state database
  ([backup-and-recovery.md](backup-and-recovery.md#the-state-backup)). It holds no file of the data folder or the volume.
- `dbdatakit key export <file>` writes the host's master key under a passphrase, when an administrator runs it.
- `secret key-backup <file>` writes a service's key ring under a passphrase, when an administrator runs it on a service installed without the host.

The console's configuration repository is a git repository on the console's machine. Each change is a commit, so the history is there, but the
console does not push it to a remote: copy the volume, or push the repository yourself. The repository also holds each Gateway's and Runner's
configuration under `servers/<instance id>/`, so a backup of the console's volume holds theirs. Each of those servers keeps a local copy of its configuration folder
and runs from it while the console is down ([DbDataKit/README.md](../DbDataKit/README.md#the-servers-configuration)).

## What a state database keeps

A setting a person chooses is configuration. It is kept in the console's configuration repository, with its history, and reaches the DbDataKit service that uses
it from there: a connection, an outbound list, a binding and its confirmation, a Runner group's limits. A state database keeps only:

- what a server derives from the configuration or from published content, such as its copies of connections and what each channel serves;
- what the environment says, such as the live instances and what each machine can enforce;
- what is ephemeral, such as sessions, locks, the outbox and a task's checkpoint;
- secrets and keys, encrypted;
- content and history with no store of their own, such as saved queries, runs and the audit.

Every table of every state module is listed in `scripts/state_tables.txt` with what it holds, and `scripts/check_state_tables.py` fails when a
module creates a table that is not listed, or when a table is listed as configuration. No table holds configuration: the alert rules are the
console's `alerts.yml`, the lowest evaluation score an agent may have in a channel is `evaluation.minimums` of `agent-policy.yml`, and the labels an
administrator gives the Runners of a machine are the `labels` section of the group's `runner.yaml`, which each Runner copies onto its live instance
(`runner.instance_label`, a derived copy). The setup checklist's skipped items (`setup.item`) are a screen's reading state, like how far a person has
read the notification feed: losing them only shows the skipped items on the Home banner again.

## What each DbDataKit service keeps

### The console

| What | Where | Who writes it | Backed up by |
| --- | --- | --- | --- |
| `settings.yaml`: `listen:`, the `state:` section, `setup:` (the trusted suite peers it joins at its start, the setup link's lifetime), `session:`, `delivery:`, `quality:`, `upgrade:` (the release feed), `telemetry:`, `startup:` and `identity:` ("The console's settings file" below) | data folder | the console writes `listen:` at its first start and `identity:` when it chooses or an administrator changes the identity home; an administrator writes the rest; `state init` and `state move` write `state:` | nothing |
| The configuration repository: connections (`connections/`), the install's agent policy (`agent-policy.yml`), the bindings of its delivery channels and models with the confirmations of production's connection in another release channel (`bindings.yml`), the alert rules (`alerts.yml`), the install's lifecycle: its channels, each channel's kind and what it may read (`lifecycles/default.yaml`, copied into each Gateway's and Runner's folder; [publishing.md](publishing.md#the-lifecycle)), the console's `logs:` section (`logs.yml`), agents and skills (`agents/`, `skills/`), and each Gateway's, Runner's and ODBC proxy's configuration folder (`servers/<instance id>/`) | volume, a git repository | the console, as the person who saved the change; a file changed by hand stays uncommitted until an administrator commits it | git history on the machine, no remote |
| `instances.yaml`: each server it manages, with its address, its kind and group, the ceiling of its roles and, for an ODBC proxy, its Flight listener | volume | the console, at each join | nothing |
| The secret store (`secrets/`) and its key ring (`secrets/keys/`): the key of its own suite certificate, the key of each Gateway and Runner group, the secret of its client at the identity home, the password of its state login and of its certificate | volume | the console; `sudo dbdatakit console secret set` for the state password | nothing |
| `tls.pfx`, `tls.cer` | volume | the console, at its first start and when it renews its certificate | nothing |
| `trust-policy.yaml` in the configuration repository: what each trusted suite peer may do on another ([suite-trust.md](suite-trust.md#the-policy)) | the configuration repository | an administrator | the repository's own history |
| `trust/`: the suite's root, the issuing and policy keys' certificates, and the console's own suite certificate | volume | the console | nothing; the root is kept by `dbdatakit signer export-root` |
| `links.json`: the console's links and each server's last fetch of the policy ([suite-trust.md](suite-trust.md#link-health)) | volume | the console, at each call over a link | nothing; the next call over each link records it again |
| `dataprotection/`: the framework's key ring that protects the refresh tokens of people signed in through an identity home | volume | the console, at its first start | nothing |
| The knowledge projects | volume | the console | nothing |
| `logs.db`: the console's log and the detail of each failure, kept for the days of the `logs:` section of `logs.yml` in the configuration repository ([error-handling.md](error-handling.md#the-log-a-service-keeps)) | volume | the console | nothing |
| The state database: its break-glass administrators, passkeys, sessions, invitations, join tokens, each group's first instance, its identity home (the Gateway, the issuer and its client) and the people who signed in through it with their sessions, audit, approvals, notifications, subscriptions, releases | its schemas | the console | `state backup` |

### The console's settings file

`settings.yaml` in the console's data folder has these sections, each read at the start:

| Section | What it sets |
| --- | --- |
| `listen` | the address the console listens on |
| `state` | the state database, its retention and its snapshots |
| `setup` | the trusted suite peers the console joins at its start, and how long a setup link lasts |
| `session` | how long a sign-in lasts |
| `delivery` | the retry policy, the lease and the limits of the delivery channels |
| `quality` | where the alerts of failed checks go (paused: nothing is sent) |
| `upgrade` | the release feed |
| `telemetry` | where the console sends its traces and metrics |
| `startup` | whether the start skips the folder permissions check |
| `identity` | `home`: the Gateway group whose identity home people sign in through ([How a console signs people in](../Shared/src/DbDataKit.Identity/README.md#how-a-console-signs-people-in)) |

A section that is not in this list stops the console's start at the folder step. The message names the file, the line and the section, and the
section it is closest to when there is one:

```
/etc/dbdatakit/console/settings.yaml, line 4: 'sesion' is not a section of the console's settings. Did you mean 'session'? The sections are listen, state, setup, session, delivery, quality, upgrade, telemetry, startup, identity.
```

Remove the section or correct its name, then start the console again. A `runner:` section from a console that once ran packages itself is refused
the same way: the retention and snapshots of the console's own state are `state.housekeeping`. A `logs:` section stops the start with a message
that names `logs.yml`, where the console's log level and the days it keeps are set ([error-handling.md](error-handling.md#the-log-a-service-keeps)).

### The Gateway

| What | Where | Who writes it | Backed up by |
| --- | --- | --- | --- |
| `config/`: `server.yaml` (listeners, modules, authentication, the `state:` section, the `logs:` section) and the data sources and other files the Gateway reads; `.config-copy.json`, the console's commit the files are | data folder, a local copy of `servers/<instance id>/` of the console's repository | the console, which sends the configuration folder after each change; an administrator through the management API or by hand, and `state init`, each change recorded for the console to take | the console's repository |
| `group/connections/`: the data sources the group publishes, written from the state by each instance | data folder | each instance | made again from the state |
| The secret store (`secrets/`): the group's key, the password of its certificates, the secrets the console or a publishing client stored | volume | the Gateway; `PUT /api/v1/secrets/<name>` through the console; `secret set` on the machine | nothing |
| `dbdatagateway-selfsigned.pfx`, `.cer`, and `dbdatagateway-public-selfsigned.pfx` for the names of its host-name list | volume | the Gateway | nothing |
| `logs.db`: the Gateway's log and the detail of each failure, kept for the days of the `logs:` section of `config/server.yaml` ([error-handling.md](error-handling.md#the-log-a-service-keeps)) | volume | the Gateway | nothing |
| The state database: its instance id, published data sources, semantic models, apps and views, sessions, the identity home (people, clients, signing keys), clients' secrets and the mask key, encrypted with the group's key, saved queries, audit | its schemas | the Gateway | `state backup` |

### The Runner

| What | Where | Who writes it | Backed up by |
| --- | --- | --- | --- |
| `server.yaml`: `listen:`, `group:` (its group, read before the state), the `state:` section, `sandbox:`, `connections:` (limits of hosted connections), `outbound_refresh_seconds` | data folder | an administrator; the host writes `group:` from `host.yaml` before each start; the Runner writes `listen:` and, under the host, `state:` at its first start | nothing |
| `connections/`: connection files of the Runner's own, which win over a copy the console sent; `.config-copy.json`, the console's commit the files are | volume, a local copy of `servers/<instance id>/connections/` of the console's repository | the console, which sends the configuration folder after each change; an administrator by hand, each change taken by the console | the console's repository |
| `runner.yaml`: the group's settings (its channels, the Gateways it tells when a task wrote data (`gateways`), its outbound list, `require_signatures`, `require_trial_run`, the tasks' `limits`, the `labels` of its machines, the `logs:` section) | volume, a local copy of `servers/<instance id>/runner.yaml` of the console's repository | the console, which sends the configuration folder after each change; the Runner, for a change made on it, each change taken by the console | the console's repository |
| `bindings.yaml`: the bindings of the group's package slots in each channel, the confirmation of each slot that uses production's connection in another channel, and the versions allowed to run without the sandbox in each channel (`definition-bindings/1`) | volume, a local copy of `servers/<instance id>/bindings.yaml` of the console's repository | the console, which sends the configuration folder after each change; the Runner, for a bind or an allowance made on it, each change taken by the console | the console's repository |
| The Runner's variables | the service's environment (the image's, under the host) | the administrator who installs it | nothing |
| The secret store (`secrets/`): the group's key, the password of its state login and of its certificate | volume | the Runner; the host for the state password | nothing |
| `tls.pfx`, `tls.cer`, `cache/` (package versions), `scratch/` (one folder per run), `run/` (the socket its tasks use) | volume | the Runner | nothing; the cache is fetched again from the state |
| `logs.db`: the Runner's log and the detail of each failure, kept for the days of the `logs:` section of `runner.yaml` ([error-handling.md](error-handling.md#the-log-a-service-keeps)) | volume | the Runner | nothing |
| The state database: packages and their versions, what each channel serves, the console's copies of connections (`connection_copy`), the logins sent to the group (encrypted with the group's key), the owner of each package, runs, progress, audit | its schemas | the Runner, mostly through the console | `state backup` |

### The Workspace

| What | Where | Who writes it | Backed up by |
| --- | --- | --- | --- |
| `server.yaml`: `listen:`, the `state:` section, `build_time_limit_seconds`, `apps:` (how an app is built) | data folder | an administrator; the Workspace writes `listen:` and, under the host, `state:` | nothing |
| `workspace.yaml`: its outbound list (`outbound`) and the `logs:` section | volume, a local copy of `servers/<instance id>/workspace.yaml` of the console's repository | the console, which sends the configuration folder after each change | the console's repository |
| The secret store (`secrets/`): the password of its state login and of its certificate | volume | the Workspace; the host for the state password | nothing |
| `tls.pfx`, `tls.cer` | volume | the Workspace | nothing |
| `projects/`, `workspaces/`, `builds/`: each project is a git repository, each workspace a worktree of one | volume | the Workspace, as the people who author | the project's own git history; push it to a remote of your own |
| `logs.db`: the Workspace's log and the detail of each failure, kept for the days of the `logs:` section of `workspace.yaml` ([error-handling.md](error-handling.md#the-log-a-service-keeps)) | volume | the Workspace | nothing |
| The state database: projects, workspaces and what happened to each, the outbound list, audit | its schemas | the Workspace | `state backup` |

### The host service

| What | Where | Who writes it | Backed up by |
| --- | --- | --- | --- |
| `host.yaml`: the services and their images, the platform, network mode, master-key protection, published ports, the `state:` section, the commits whose releases the machine trusts from any branch (`trusted_release_commits`, [host-service.md](host-service.md#signed-releases)) | `/etc/dbdatakit/` | `install.sh` writes it; `dbdatakit upgrade` writes new images into it; the administrator writes the rest | nothing; an upgrade keeps a copy until it is finished |
| `vault-audit.json`: the audit log's settings the console last gave the host, the day of the last rotation and how far the syslog copy got ([vaults.md](vaults.md#the-audit-log)) | `/etc/dbdatakit/` | the host service, on a machine with a vault node | nothing; the host asks the console again and copies the current log again |
| `egress-lists.json`: each service's outbound list as the console last gave it, which the egress sidecar applies ([host-service.md](host-service.md#what-each-service-may-reach)) | `/etc/dbdatakit/` | the host service, from the console's call `outbound` | nothing; the console gives every list again after it starts |
| The master key | `/etc/dbdatakit/host-keys/` | the host, at its first start | `dbdatakit key export`, by hand |
| The machine key (`machine/`), the host's suite certificate and its key (`suite/`), its links (`suite/links.json`), the parts of the policy imported for a machine that cannot reach the console (`suite/imported/`), and the OpenBao node's `vault-seal.json`, `vault-node.json`, `vault-reconciler.json` and `vault-recovery.json` | `/etc/dbdatakit/host-keys/` | the host | nothing but a copy of the folder: `dbdatakit key export` holds the master key only ([backup-and-recovery.md](backup-and-recovery.md#every-file-and-folder-and-its-backup)) |
| Each service's host folder (its data folder) | `/etc/dbdatakit/<service>/` | the service and the administrator; the host writes the join request | an upgrade keeps a copy in `/etc/dbdatakit/rollback/folders/` until it is finished |
| Each service's volume | the container volume `dbdatakit-<service>` | the service | nothing |
| The state container's database | the container volume `dbdatakit-state` | PostgreSQL; the host makes the database and each login | each service's `state backup`; an upgrade keeps a copy until it is finished |

The host keeps no copy of a state login's password: the service's own store holds it.

### The sandbox launcher

`/etc/dbdatakit-sandbox/sandbox.yaml` holds every setting of the launcher, written by its install and by the administrator
([sandbox.md](sandbox.md#the-settings-file)). Its root folder, `/var/lib/dbdatakit-sandbox`, holds the runs and the files shared with them while
they last. The launcher keeps no key, no state database and nothing that needs a backup beyond its settings file.

### The ODBC proxy

The proxy keeps no state database. Its data folder holds `server.yaml` (its instance id and its two addresses), `logs.db` (its log and the
detail of each failure, [error-handling.md](error-handling.md#the-log-a-service-keeps)), `sources\` and `proxy.yaml` (its sources and its
`logs:` section, a copy of `servers/<instance id>/` of the console's repository), `trust\` (the suite's root, its suite
certificate and the policy), `tls.pfx` and `tls.cer`, and `secrets\`, whose key is kept under DPAPI for the machine
([odbc-proxy.md](odbc-proxy.md#its-folder)). Nothing backs it up; a lost proxy is installed and joined again.

### A service run as a process

A service run as a process from its program, outside the host service, as `scripts/dev-instance.sh` and the tests run it, finds its state database
in two variables of the process, `DBDATAKIT_STATE_<SERVICE>_ENGINE` and `DBDATAKIT_STATE_<SERVICE>_CONNECTION`, or in the `state:` section of its
settings file ([install.md](install.md#the-state-database-of-a-service-run-as-a-process)). The connection names the password as
`secret:dbdatakit:server:state:host`, which `<program> secret set` stores in the service's own store. Its data folder and volume are one folder,
the one `--repo` or `DBDATAKIT_DATA_<SERVICE>` names.

### What a DbDataKit service reads before it reaches its state or the console

These are on the machine only, and a rebuilt machine needs them again before anything starts:

- `host.yaml` and the master key, on a machine the host service runs. A machine that ran a snapshot of a feature branch needs its
  `trusted_release_commits` again, or the host refuses that release.
- The state variables or the `state:` section of the service's settings file, and the state login's password in the service's own store.
- `sandbox.yaml`, and the ODBC proxy's `server.yaml`.
- The join request, until the service has joined.
- The listen addresses, ports and folders in each settings file.

## Where each DbDataKit service keeps its audit

Every service keeps its management audit in its own state database, in the `audit` module: the console, the Gateway, the Runner and the
Workspace. `state backup` covers it with the rest of the state. An entry says who acted, through which console, the command, its target and
how it ended. It never holds a value: no secret, no file's content.

The audit records:

- A change made on a server's screens or through its management API, and each operation an agent calls through the console, as the person the
  console's token names. The entry's verb is `management.<command>`: an agent's `file write` on the Workspace is `management.file_write`.
- A change made with a command on the machine, such as `sudo dbdatakit workspace outbound set`, as the operating system's user, through `command`.
- A connection the server's own outbound list refused, as the system, through `server`.
- The state endpoints' maintenance mode, with the verb `state.maintenance`.

When the state cannot be reached, the service keeps the management entries it makes in memory, up to 10,000, and writes them in order before the
next entry once the state answers. Its log says when an entry is kept and when one is dropped. An entry kept in memory is lost if the service stops
before the state answers again. A switch of the maintenance mode is different: when its entry cannot be written, the switch is undone and the call
answers 500.

A `management-audit.log` file left in the volume of a Runner, Workspace or Gateway by an earlier version is not read. The service ignores it, and
you can delete it.

## Running a service from a checkout

A service started from a checkout, the development instance and a test run each on folders an install did not make.

### Skipping the folder permissions check


`--skip-folder-permissions-check` (on `server run`, and on the ODBC proxy's `service install`, which records it in the registered service's
settings), and the setting `startup.skip_folder_permissions_check: true`, let the folder step accept a folder whose owner or
access list is not the strict one. Use it to run a service from a checkout, for the development instance (`scripts/dev-instance.sh`) and in tests,
whose folders are temporary folders an install did not make. A service the host service runs in a container never needs it: the host makes and
checks each service's host folder itself, with no switch to skip it ([host-service.md](host-service.md#the-host-folders)). The switch is accepted
everywhere, under a service manager too, and it is always visible: a warning at every start, a line in the ODBC proxy's `service check`, and the server named under "Posture choices" on the
console's Bindings page, which reads the `loosened` list of the server's `/version` answer.

The setting goes in the server's own settings file: `settings.yaml` in the console's folder, `config/server.yaml` in the Gateway's, `server.yaml` in
the Runner's and the Workspace's.

```yaml
startup:
  skip_folder_permissions_check: true
```

Where a skipped check shows:

- At every start: a warning on standard error that names the switch and what the check would have found. A Windows service also writes it to the
  Application event log, as a warning.
- The ODBC proxy's `service check`: the line `startup.folder-permissions` names the service and the switch (the registered command line, or the
  setting and its file).
- The console's Bindings page, under "Posture choices": a line names every server that skips the check, the console included. Each server reports it in
  the `loosened` list of its `/version` answer.

Without the switch, a folder that fails the check stops the start at the folder step. The failure file names the folder, its owner, the account, what is
wrong, and the flag and the setting.

Example: a developer starts a Runner on a folder every account can write to.

```
$ dbdatakit-runner server run --repo ~/work/runner-a
The start failed at the folder step: The data folder of the Runner (`dbdatakit-runner`) on `db-01` is owned by ada, and the service runs as ada.
Every account on the machine can write to it (mode 0777). The install sets the folder up: the host service (dbdatakit) for the suite's services,
`service install` for the ODBC proxy. To start on the folder as it is (a test's folder, a checkout), give `server run`
--skip-folder-permissions-check or set startup.skip_folder_permissions_check: true in `server.yaml` in the data folder of the Runner
(`dbdatakit-runner`) on `db-01`. The full reason is in `dbdatakit-runner/startup-failure-dbdatakit-runner.txt` in the logs folder of the Runner
(`dbdatakit-runner`) on `db-01`.

$ dbdatakit-runner server run --repo ~/work/runner-a --skip-folder-permissions-check
Warning: dbdatakit-runner skips the folder permissions check (--skip-folder-permissions-check): the data folder of the Runner (`dbdatakit-runner`)
on `db-01` is used whatever its owner and access list. The check would refuse it: Every account on the machine can write to it (mode 0777).
Serving on https://127.0.0.1:7840 ...
```

## Keys, key rings and certificates

### The host's master key

- **Protects:** every service's key ring in its volume, on a machine the host service runs. Each service's key is HKDF-SHA256 of the master key and
  the service's name, so one service's key tells nothing of another's.
- **Kept:** a file only root can read in `host-keys/` in the settings folder of the host service (`dbdatakit`) (mode 0700). With `master_key: tpm` the file is sealed to the
  machine's TPM by `systemd-creds`, so a copy of the disk does not open it elsewhere.
- **Made:** by the host at its first start.
- **Rotates:** `sudo dbdatakit key rotate` makes a new master key and writes every service's key ring again under the keys derived from it
  ([host-service.md](host-service.md#rotating-the-master-key)). The old key is deleted when every service is done. A rotation that stops halfway
  leaves every ring readable, and running the command again finishes it. `dbdatakit status` shows the date of the last
  rotation. Export the key again after a rotation: an export made before it holds the old key.
- **Lost:** no service's key ring opens, so every secret in every volume of the machine is lost with it: the state passwords, the certificates'
  passwords, the copies of the group keys and every secret stored on the service. The way back is `dbdatakit key import <file>` from an export.
  Without an export, each service's secrets are made or set again: `dbdatakit state reset <service>` for the state password, a new certificate and a
  new join for each service, and every stored secret entered again.

Export it after the install and keep the file and its passphrase apart:

```
$ sudo dbdatakit key export /root/dbdatakit-master.yaml
```

### A service's key ring

- **Protects:** the service's secret store, `secrets/secrets.yaml` in its volume, where every value is encrypted with AES-256-GCM.
- **Kept:** in `secrets/keys/` of the volume, protected one of four ways:
  - In a container the host started: wrapped with the key the host derives for that service, so it opens only in that service's container on a host
    that holds the same master key.
  - On Windows: under DPAPI for the machine, in a folder only the service's account, SYSTEM and Administrators can reach.
  - On Linux or macOS without the host: a file only the service's account can read (mode 0600 in a 0700 folder).
  - From outside: `secrets.keyFile` in the settings, or `DBDATAKIT_SECRETS_KEY_FILE`, naming a key the platform provides.
- **Made:** by the service at its first start.
- **Rotates:** `secret rotate-key` makes a new key and encrypts every value again under it.
- **Lost:** every secret in the store is lost. Back it up with `secret key-backup <file>`, which seals the keys under a passphrase, and restore it
  with `secret key-restore <file>`. Under the host, a copy of the volume, taken while the service is stopped, is the backup; it opens only on a
  host that holds the same master key or its import. What each lost secret costs is below: the state password is set again, the certificate is
  made again and the service joins again, which also gives it back its group's key.

### The console's management key

- **Protects:** who the console is to the servers it manages. The console signs each call's token with it, and each server checks the token against
  the public half, which the token carries signed by the suite's policy key for one hour.
- **Kept:** in the console's memory only. The signer signs its public half for an hour ([suite-trust.md](suite-trust.md#the-consoles-management-key)).
- **Made:** by the console at its start, and again every 40 minutes.
- **Rotates:** every 40 minutes, with no step by anyone.
- **Expires:** one hour after the signer signed it.
- **Lost:** with the console's process, and made again at its next start. A console that cannot reach the signer keeps its last key until its hour
  ends, and then its calls to the servers stop until it can.

### The suite's publisher key

- **Protects:** the versions the console deploys. The policy the signer signs names its public half, and every Runner and Gateway group checks the
  signature of each version against the keys the policy names.
- **Kept:** in the signer's secret store, `dbdatakit:server:trust:publisher`, beside the suite's issuing and policy keys.
- **Made:** at the signer's first start.
- **Rotates:** `dbdatakit signer replace-keys` makes a new one with the issuing and policy keys. The policy names the old one as replaced: the
  versions it signed stay, and no new version signed with it is taken.
- **Lost:** with the signer's secret store, and with it the suite's issuing and policy keys ([The suite's authority](#the-suites-authority-and-each-trusted-suite-peers-suite-certificate)).
  A signer that holds its other keys and lost only this one makes a new one at its next start.

### The console's client secret at the identity home

- **Protects:** the console's sign-in through the identity home. The console sends it to the home when it trades a person's sign-in or refresh token.
- **Kept:** in the console's secret store, `dbdatakit:server:identity-home:client-secret`. It is never in an environment variable or a settings file.
- **Made:** by the console, when it registers itself at its identity home ([How a console signs people in](../Shared/src/DbDataKit.Identity/README.md#how-a-console-signs-people-in)).
- **Lost:** at its next start the console registers itself at the same home again, as a new client with a new secret. Until then nobody signs in through the home, and the sessions through the old client end. The break-glass administrators sign in as before.

### The group keys

- **Protects:** what a group keeps encrypted in its shared state.
  - A Gateway group, `dbdatakit:gateway:state:session-key`: its clients' sessions and secrets, its identity home's signing keys and the mask key.
  - A Runner group, `dbdatakit:runner:state:group-key`: the logins sent to the group.
- **Kept:** a copy in each instance's secret store, and a copy in the console's store under `dbdatakit:server:group-key:<instance id>`. The state
  holds a check value, so an instance given another key is refused at its start, naming the secret.
- **Made:** by the console at the first join of an instance of the group, and handed to each instance in the join's answer. A Gateway that ran
  alone first made its own key and sends it with its join; the console keeps that one when it holds no copy for the group.
- **Checked at every join:** a joining instance sends the key it holds, if any, and the group's check value from its state. The console refuses
  the join before the join token is spent, keeps nothing and leaves its copy as it is, when:
  - its copy does not open the group's check value. The refusal names the group and says the console's copy does not open the group's state;
  - the instance holds another key than the console's copy. The refusal names the group and the instance;
  - the group has a key that neither the console nor the instance holds.

  The instance checks the key it is handed against the check value too, and keeps nothing and refuses the join on a mismatch. A join from the
  Servers page to an instance that is already joined (the Join button) is refused the same way. A join never replaces the console's copy.
- **Taken from an instance:** the one way to replace the console's copy is `sudo dbdatakit console group-key take <server> [--from <instance address>]`
  on the console's machine, the Take the group's key button on the Servers page, or the agent tool `group_key_take`. The instance
  at the server's registered address, or the one at `--from`, whose suite certificate must name the group, sends the key it holds, but only when
  the key opens the group's state; the console keeps it in place of its copy. Each take is written to the console's audit as
  `server.group.key.take`, with the group, the instance and whether the copy changed, never the key. The instance's call that sends the key
  (`POST /api/v1/group/key/send`, administrator) is made by the console itself and never relayed, so the key never reaches a browser.

  Example: Ana restores an older console volume, and its copy of the key of the Runner group `night` is wrong. She runs the join command of a new
  Runner instance, and its start fails: "The console's copy of group night's key does not open the group's state ... Nothing was changed." On the
  console's machine she runs `sudo dbdatakit console group-key take night`; the registered instance sends its key, and the console keeps it. She makes
  a new join command and runs it, and the new instance joins with the group's key.
- **Expires:** never. It is not rotated.
- **Lost:**
  - On one instance: the instance joins again, and the console hands it the key.
  - In the console only: the instances keep working. Take the key from an instance that holds it (`group-key take`, above). A join is refused
    until then, and no new key is made.
  - Everywhere: what the group encrypted cannot be read. A Gateway group loses its sessions, its clients' secrets, its identity home's signing
    keys and the mask key, so every hashed mask changes. A Runner group loses the logins sent to it. `group-key reset --yes`, run on a machine
    of the group, removes those values and the group's check value; the next join gives the group a new key, and the logins and secrets are sent
    again. The reset is refused on an instance that holds the key, and each reset is written to the group's audit as `group.key.reset`.

`group-key show` says whether this instance holds the key and whether the group has one:

```
$ sudo dbdatakit runner group-key show
The group has a key, and this instance does not hold it (dbdatakit:runner:state:group-key): join it from the console, which hands the key over.
$ sudo dbdatakit runner group-key reset --yes
Removed 3 values the group kept under its lost key, and the group's check value. Join an instance from the console now: ...
```

The Gateway has the same commands, `sudo dbdatakit gateway group-key show` and `sudo dbdatakit gateway group-key reset --yes`.

### The Gateway's mask key

- **Protects:** nothing secret. It is the key of the keyed hash that masks a column with `mask: hash`, so every instance gives the same mask.
- **Kept:** in the group's state, encrypted with the group's key.
- **Made:** at its first use.
- **Rotates:** the Gateway's **Access rules** screen, or `POST /api/v1/access/mask-key/rotate`, by an administrator. Every hashed mask then changes.
- **Lost:** with the group's key. A new one is made, and every hashed mask changes.

### Each service's own certificate

- **Protects:** the listeners people reach, such as the console's web address and the Gateway's public listener and Flight SQL, when an
  administrator bound no certificate to them, and a service's management listener before it has joined a console. Once a service has joined, its
  management listener and its calls to other trusted suite peers use its suite certificate instead; no list of certificates is kept on either
  side ([suite-trust.md](suite-trust.md#every-call-between-trusted-suite-peers)).
- **Kept:** a self-signed PFX in the volume (`tls.pfx` for the console, the Runner and the Workspace; `dbdatagateway-selfsigned.pfx` for the
  Gateway), encrypted with a random password kept in the service's own store under `dbdatakit:server:tls:pfx-password`. A Gateway's certificate for
  the names of its host-name list is `dbdatagateway-public-selfsigned.pfx`, with its password under `dbdatakit:server:tls:public-pfx-password`.
- **Made:** by the service at its first start.
- **Expires:** after 365 days.
- **Renewed:** by the service itself, whether or not it has joined a console, at its start and every five minutes while it runs, when fewer than 30
  days remain or the machine's names changed. The new certificate is served from the next connection, with no restart. `cert renew` on the Gateway
  renews it at once ([install.md](install.md#renewing-the-services-certificates)).
- **Lost:** the service makes a new certificate at its next start. No trusted suite peer checks this certificate, so every link stays up; a
  person's browser or BI tool that was told to trust the old certificate asks again.
- A certificate an administrator gives (`File` or `Store` mode on the Gateway, or a certificate bound to a name of the Gateway's host-name list) is
  the administrator's to renew.

### The suite's authority and each trusted suite peer's suite certificate

- **Protects:** the certificates trusted suite peers present to each other and the policy the console publishes
  ([suite-trust.md](suite-trust.md)).
- **Kept:** the signer keeps the suite's root, issuing key and policy key in its secret store, with the publisher key: in `signer/` in
  the settings folder of the host service (`dbdatakit`) when the host service runs it, otherwise in the console's store. The console keeps their certificates in its `trust/` folder. Each
  trusted suite peer keeps the suite's root, the issuing key's certificate, its own certificate and the policy it holds in `trust/` of its volume, and its
  certificate's key in its own store under `dbdatakit:server:trust:key`. A host service keeps its key in `host-keys/suite/key.json`
  in the settings folder of the host service (`dbdatakit`), wrapped under its master key.
- **Made:** the authority at the signer's first start; a trusted suite peer's key and certificate when it joins.
- **Expires:** the root after ten years; a trusted suite peer's certificate after 30 days.
- **Renewed:** a trusted suite peer renews its certificate when two thirds of its life have passed, or at once when its key list no longer names the issuing key it
  was issued under ([suite-trust.md](suite-trust.md#the-key-list)).
- **Exported:** `dbdatakit signer export-root <file>` on the console's machine seals the root with a passphrase and takes it out of the signer
  (`dbdatakit-console trust export-root <file>` with the signer in the console's process). Keep the file and its passphrase apart, off the
  console's machine.
- **Stolen issuing or policy key:** `dbdatakit signer replace-keys <sealed file>` (or `dbdatakit-console trust replace-keys`) makes new ones from
  the root.
- **Lost:** a lost root means every trusted suite peer joins again. A lost issuing or policy key means a new root too, and every trusted suite
  peer joins again: `dbdatakit signer replace-keys` replaces a stolen one, not a lost one ([suite-trust.md](suite-trust.md#the-signer)). A peer that
  lost its key or certificate joins again.

### The framework's key ring of the console

- **Protects:** the refresh tokens of people who signed in through an identity home.
- **Kept:** `dataprotection/` in the console's volume.
- **Made:** at the console's first start.
- **Lost:** each person signed in through the home signs in again.

### The identity home's signing keys

- **Protects:** the tokens the home issues. A console or an app that trusts the home checks them against the home's published keys.
- **Kept:** in the Gateway group's state, encrypted with the group's key.
- **Made:** at the home's first use.
- **Lost:** with the group's key: the Gateway's home does not start, naming the group's key.

### Passkeys

A passkey is bound to the host name people open the console at: `--public-url`, or the address it listens on. A console that people open at
another name does not accept the passkeys made for the old one, so each person registers a new passkey through an invitation. When nobody can sign
in, `sudo dbdatakit console user invite --role admin --email <address>` run on the console's machine prints an invitation.

### The state login's password

- **Protects:** the service's login to its state database.
- **Kept:** in the service's own store, `dbdatakit:server:state:host`. The secrets screens and the secrets API leave it out.
- **Made:** by the host when it starts a state container or is given an administrator's login; otherwise by the database's administrator.
- **Lost:** `dbdatakit state reset <service>` makes a new one under the host. Without the host, set a new password on the login and store it with
  `<program> secret set dbdatakit:server:state:host`, which asks for it.

### The state login's Kerberos account

- **Protects:** the service's login to its state database when the login signs in to the domain as a Kerberos account (`Kerberos Account=<name>` in
  the state connection, in place of a password).
- **Kept:** in the service's own store, `dbdatakit:server:kerberos:<name>:keytab` and `dbdatakit:server:kerberos:<name>:account`.
- **Made:** by `<program> secret kerberos <name> --account <sAMAccountName> --domain <dns name>`, which asks for the account's password
  (`docs/kerberos.md`, "The state login").
- **Lost:** run the same command again with the account's password.

## What a join records

A server joins the console with a single-use token from `sudo dbdatakit console setup invite` or the Add a server screen
([install.md](install.md#joining-the-console)). After the join:

- The console's `instances.yaml` holds the server's id, address, kind, group and ceiling. Its state holds the group's first instance.
- The server's `trust/` folder holds the suite's root, its suite certificate (which carries its ceiling), the console's address and its links (`links.json`); the policy it
  fetches next names the suite's publisher keys, and each token the console sends carries its management key, signed by the suite's policy key
  ([suite-trust.md](suite-trust.md#the-consoles-management-key)). A token's own value is kept nowhere.

Losing `instances.yaml` makes the console forget every server: each joins again with a new command. A server joined again keeps its id and its
state.

## The console's restore screens

The console's **Restore** page, under Servers, shows an administrator what restoring each server depends on. It lists the console itself, every
server it manages, and on a machine the host service runs, the machine. Each server reports what it depends on through `GET /api/v1/recovery`, which
the console reads through the relay as the signed-in administrator. A service under the host adds the host's report of the machine, which it asks
for with the host API's call `config` ([host-service.md](host-service.md#the-host-api)). The page reads; it changes nothing.

The page has one tab per area:

- **Overview**: each server with its product, its version, when it last reported and what needs a look first. A key ring that no backup covers, a
  certificate within 30 days of its end, a state backup that is missing, failed or more than twice its interval old, a host that did not answer,
  and a copy of the central configuration that is behind or held back are each named there.
- **Bootstrap**: what each server reads before it reaches its state. It shows the data folder, the volume, the settings file, the listen addresses,
  the state section with its password masked and whether the host started it. Under the host it also shows the host's report: the machine's
  settings file, folders, master key, network and state database, and the service's image, host folder, volume and ports.
- **Configuration**: one line per kind of configuration, with the servers that keep it. A kind marked **central** is kept in the console's
  configuration repository, and each server holds a copy. Open a kind to see the files on each server, each named where it is on the machine
  (`/etc/dbdatakit/runner/runner.yaml`, `volume dbdatakit-runner: bindings.yaml`) and, for a central kind, the commit the server's copy holds.
  A copy that is behind is marked with the newest commit of the server's configuration folder, and a copy the console holds back names why, as the History
  page's Servers card does ([DbDataKit/README.md](../DbDataKit/README.md#the-servers-configuration)). The console's own repository shows its
  newest commit. Click a server's name for all of its own configuration on one page.
- **Keys and certificates**: each kind of key with what it protects, what is lost with it, how it rotates, when it expires and where it is kept.
  These are the texts of the sections above, word for word. Under each kind, every server that holds one, with how it is protected, when it was
  last rotated and when it expires. The host's master key is listed once for each machine.
- **State**: each server's state engine, its connection with the password masked, where the setting came from, the backup folder, the interval and
  how many backups are kept, and the last backup with its outcome. **Open** goes to the server's STATE panel.
- **Files**: every file and folder a service, the signer and the host keep, grouped by who keeps it, each with where it is (the data folder, the
  volume or the host's folder), what it holds and how it is backed up: keys, secrets, configuration, content, state, or not backed up with the
  reason. It is the list of [backup-and-recovery.md](backup-and-recovery.md#every-file-and-folder-and-its-backup), word for word, and the same
  for every install: it does not read the servers.

A server that does not answer is shown with the last report it gave and the day of that report, marked **last report**. The console keeps each
server's last report in `recovery/<instance id>.json` of its volume, so it shows them after a restart too. A server of an older release, and the
ODBC proxy, answer that they do not report; the page names them so.

What each server reports:

- **The console**: the key of its own suite certificate, and the signer's keys when the signer runs in its process, its copy of each group's key, the framework's key ring in `dataprotection/`, its configuration
  repository and `instances.yaml`.
- **The Gateway**: its certificates, the group's key, the mask key, the identity home's signing keys, its `config/` folder (its copy of its configuration folder in
  the central repository, with the commit it holds) and the settings kept in its state.
- **The Runner**: its certificate, the group's key, its `connections/` folder (its copy of its configuration folder in the central repository, with the commit it
  holds) and the settings kept in its state.
- **The Workspace**: its certificate, its projects and workspaces as git repositories, and the settings kept in its state.

Every service also reports its key ring, its state login's password by reference, its settings file and, when the state is named by variables,
`DBDATAKIT_STATE_<SERVICE>_*`. The report names files, folders, secrets and dates. It never holds a key, a password or a secret's value.
