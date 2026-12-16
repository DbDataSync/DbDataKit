# Install, startup and pairing

How the four services (console, Gateway, Runner, Workspace) are installed, start and join the console. This page is the design the install is being
built to; the work and what exists today are in [planning/INSTALLER.md](../planning/INSTALLER.md). Until a part is built, `dist/README.md` and
`docs/suite-single-server-install.md` describe the install as it is.

The rule behind every part: **a file is created and used by one account only**. On a Windows client an object an elevated administrator creates is owned
by that user, on Windows Server by the Administrators group; a service that then opens it as `NT SERVICE\<name>` fails (git refuses a repository "not
owned by current user", a key file carries an unexpected grant). If only the service ever creates its files, the owner and the grants are the same on a
client and on Server.

Every program of the suite needs the .NET 10 runtime installed on the machine; the four services need ASP.NET Core with it.

What an administrator sets up and checks so that each service's files stay its own is in [install-hardening.md](install-hardening.md).

## A service owns its data

The install only registers the service and creates its top folder with its access list. Everything inside (subfolders, keys, certificate, state, the
configuration repository, logs) is created at first start by the service's own account. An admin command that needs a service's data goes through the
service's local API (a named pipe or Unix socket); opening the files directly is a recovery mode, allowed only while the service is stopped.

On Windows, `service install` (which the MSI, `install.ps1 -InstallService` and the `dbdatakit-full` Scoop package run) creates the top folder, gives
it the Administrators group as owner and grants the service's account Modify on it, with inheritance from the parent cut. Without the explicit owner,
a Windows client would make the administrator who ran the install the owner, and Windows Server the Administrators group. The `logs` folder beside the
top folders is made by the first service that starts ("Logs and the startup-failure file").

Example: right after `dbdatakit-gateway service install`, `C:\ProgramData\DbDataKit\gateway` is empty and owned by `BUILTIN\Administrators`. At its first
start the Gateway writes `config\server.yaml` (only `schemaVersion: 2`), its keys, its certificate and its state there, each owned by
`NT SERVICE\DbDataGateway`.

On Linux, `install.sh --system` makes a system user for the service, named as its program (`dbdatakit-gateway`), in the group `dbdatakit`, and writes the
service's unit to `/etc/systemd/system/<program>.service`. The unit runs as that user. At each start systemd makes the service's data folder
(`StateDirectory=`, `/var/lib/dbdatakit/gateway`) and logs folder (`LogsDirectory=`, `/var/log/dbdatakit/dbdatakit-gateway`), owned by that user with mode
`0700`. The install itself makes nothing under `/var/lib/dbdatakit` or `/var/log/dbdatakit`. Running `install.sh --system` again changes no user,
group or unit that is already right.

```
$ sudo ./install.sh --system
Installing DbDataGateway 2026.11.21.1200 to /opt/dbdatakit-gateway
Made the system group dbdatakit.
Made the system user dbdatakit-gateway in the group dbdatakit.
Wrote the unit /etc/systemd/system/dbdatakit-gateway.service: the service runs as dbdatakit-gateway.
```

An administrator's command that needs a service's secret store opens the store's files itself, whether the service runs or not, so it runs as the
account that owns them: an elevated prompt on Windows, the service's user on Linux, or inside the service's container with `docker exec` under the
host service. Example: `sudo -u dbdatakit-gateway dbdatakit-gateway secret set dbdatakit:gateway:datasource:erp:password` stores the value in the
Gateway's store, and the Gateway reads it the next time it resolves the reference.

## The state database of a service installed on its own

A service installed by the MSI, `install.ps1 -InstallService`, Scoop's `dbdatakit-full`, `install.sh --system` or `dbdatakit-console setup
single-server` keeps its state on SQL Server or PostgreSQL. It stops at its first start until a database is named for it, with a message that names
the settings to set. `dbdatakit-full` and `setup single-server` start the services they register, so name the databases before you run them.

Make an empty database for each service on your database server, with a login that may create tables in it. Then, for each service:

1. Name the engine and the connection where the service reads them at every start. The connection names the login's password as
   `secret:dbdatakit:server:state:host`, never the password itself.
   - On Windows, in two machine variables: `DBDATAKIT_STATE_<SERVICE>_ENGINE` (`postgres` or `sqlserver`) and `DBDATAKIT_STATE_<SERVICE>_CONNECTION`,
     where `<SERVICE>` is `SERVER` for the console, `GATEWAY`, `RUNNER` or `WORKSPACE`.
   - On Linux with `install.sh --system`, in the same two variables in `/etc/<program>/state.env`, which the unit reads through a drop-in.
   - With the host service on Linux, the host's settings name one database for every service ([The services in containers on
     Linux](#the-services-in-containers-on-linux)).
2. Store the password once in the service's own secret store, with `<program> secret set dbdatakit:server:state:host`, run as the account that owns
   the service's folder: an elevated prompt on Windows, the service's user on Linux. The store's key ring is opened only by that account, so a
   password stored by another account is a password the service cannot read.

On Windows, for the Runner, in an elevated PowerShell:

```
[Environment]::SetEnvironmentVariable('DBDATAKIT_STATE_RUNNER_ENGINE', 'postgres', 'Machine')
[Environment]::SetEnvironmentVariable('DBDATAKIT_STATE_RUNNER_CONNECTION', 'Host=db.example.com;Database=dbdatakit_runner;Username=dbdatakit_runner;Password=secret:dbdatakit:server:state:host', 'Machine')
$env:DBDATAKIT_DATA = "$env:ProgramData\DbDataKit"
dbdatakit-runner secret set dbdatakit:server:state:host
```

`secret set` asks for the password and stores it in `%ProgramData%\DbDataKit\runner\secrets`, where the Runner's service reads it. Set
`DBDATAKIT_DATA` first in a terminal that does not have it yet: without it, the command writes to another folder than the service reads. Any copy of
the program of the same release writes the same store. Before `dbdatakit-full` installs the programs, run `secret set` from the release's zip
extracted to a folder of your own. Every user on the machine can read a machine variable, which is why the password stays in the store.

Do not name the Gateway's database with `dbdatakit-gateway state init` before the Gateway's first start on Windows. That command writes the
`state:` section into `config\server.yaml` as the administrator, and the Gateway then cannot make its configuration repository in a folder another
account owns ([The Gateway's configuration repository](#the-gateways-configuration-repository)).

On Linux, for the Runner, after `install.sh --system` and before the Runner's first start:

```
$ sudo install -d -m 0755 /etc/dbdatakit-runner /etc/systemd/system/dbdatakit-runner.service.d
$ sudo sh -c 'umask 077; cat > /etc/dbdatakit-runner/state.env' <<'ENV'
DBDATAKIT_STATE_RUNNER_ENGINE="postgres"
DBDATAKIT_STATE_RUNNER_CONNECTION="Host=db.example.com;Database=dbdatakit_runner;Username=dbdatakit_runner;Password=secret:dbdatakit:server:state:host"
ENV
$ printf '[Service]\nEnvironmentFile=/etc/dbdatakit-runner/state.env\n' | sudo tee /etc/systemd/system/dbdatakit-runner.service.d/state.conf
$ sudo systemctl daemon-reload
$ sudo install -d -o dbdatakit-runner -g dbdatakit -m 0700 /var/lib/dbdatakit/runner
$ sudo -u dbdatakit-runner env DBDATAKIT_DATA=/var/lib/dbdatakit /opt/dbdatakit-runner/dbdatakit-runner secret set dbdatakit:server:state:host
```

The folder `/var/lib/dbdatakit/runner` is the one systemd gives the unit at its start. Make it first, owned by the service's user, so that `secret
set` can make the store in it. `secret set` asks for the password, or reads it from standard input with `--stdin`.

A command run as root against a service's folder stops when it needs that service's store, and names the account to run it as:

```
$ sudo dbdatakit-console setup link
The secret key file '/var/lib/dbdatakit/server/secrets/keys/active' is owned by dbdatakit-console, and this command runs as root. The key folder
'/var/lib/dbdatakit/server/secrets/keys' is dbdatakit-console's, and a key ring is opened only by the account that owns it. Run the command as
dbdatakit-console, for example with: sudo -u dbdatakit-console <the command>.
```

`setup single-server` runs as root, because it registers and starts the services. It makes each server's join token in the console's state and names
the console's certificate in the join request. The state's password and the certificate's password are both in the console's store, so on Linux it
runs that step as the account that owns the console's folder: it runs the console's own
`setup invite <server> --format json` with `runuser -u dbdatakit-console`, and writes the join request it returns into the server's folder. Run the
setup with the console's `state.env` read first, so the console's command finds its database:

```
$ sudo sh -c 'set -a; . /etc/dbdatakit-console/state.env; set +a; exec /opt/dbdatakit-console/dbdatakit-console setup single-server'
```

## The data folder and the volume

A service keeps its files in two folders. The data folder holds what a person reads or edits. The volume holds the keys, the certificate and
everything else the service writes for itself.
[configuration.md](configuration.md) lists what each part keeps in each place, who writes it and what backs it up.

- **The data folder** (`--repo`, `DBDATAKIT_DATA_<SERVICE>`, or the service's folder under `DBDATAKIT_DATA`): the settings file (`settings.yaml` for
  the console, `config/` with `server.yaml` for the Gateway, `server.yaml` for the Runner and the Workspace), `join-request.yaml` until the join, the
  first-run file `FIRST-RUN.txt` (the Gateway's is in `identity/`), the startup logs (`logs/`) and the state backups a relative
  `state.housekeeping.backup_directory` names. The Gateway also writes the data sources its group publishes to `group/connections/` there, beside
  `config/`, where its configuration reads them.
- **The volume** (`DBDATAKIT_VOLUME_<SERVICE>`): the secret store and its key ring (`secrets/`), the certificate (its password is in the secret store), the
  sign-in keys (`dataprotection/`), the audit files, the console's list of servers (`instances.yaml`) and the configuration it keeps in git, the
  Workspace's projects and git workspaces, the Runner's package cache, its runs' scratch folders and the socket its tasks talk to, and the caches.

When `DBDATAKIT_VOLUME_<SERVICE>` is not set, the volume is the data folder itself, so a service run as a process keeps everything in one folder.
`scripts/dev-instance.sh`, the tests and an install with a service registered for Windows or systemd work this way. A command run beside the
service, such as `dbdatakit-console user invite`, reads the same variables as the service and finds the same files.

Each service's image sets both variables: the data folder is `/data` and the volume is `/volume`. Run the image with a folder of the host on
`/data`, so people can read and edit the settings with ordinary tools, and a volume of the service's own on `/volume`. A folder shared from the host
is slow for many small files, and on Windows a socket in it cannot be reached from Windows, so the keys, the state files and the sockets stay in the
volume.

```
$ docker run -d --name runner -v /etc/dbdatakit/runner:/data -v runner-volume:/volume \
    -e DBDATAKIT_STATE_RUNNER_ENGINE=postgres -e DBDATAKIT_STATE_RUNNER_CONNECTION=... dbdatakit-runner:dev
$ ls /etc/dbdatakit/runner
logs  server.yaml
$ docker exec runner ls /volume
cache  run  scratch  secrets  tls.cer  tls.pfx
```

No container mounts another service's volume. The Gateway's local admin channel is a socket in its volume (`/volume/run/local/channel.sock`), so
only the Gateway's user and root inside the Gateway's container reach it. `docker exec gateway dbdatakit-gateway access mask-key-status` asks the running Gateway through it.

### The server's own certificate

A service that is given no other certificate makes a self-signed one at its first start and keeps it in its volume:

- The console, the Workspace and the Runner keep it in `tls.pfx`, with the public certificate in `tls.cer` beside it.
- The Gateway keeps it in `dbdatagateway-selfsigned.pfx` and `.cer` in its data directory. The certificate it serves for the names of its
  host-name list is `dbdatagateway-public-selfsigned.pfx` ([serving-layer.md](serving-layer.md#host-names)).

The PFX is encrypted with a random password. The service keeps that password in its own secret store, under
`dbdatakit:server:tls:pfx-password` (the Gateway's public certificate under `dbdatakit:server:tls:public-pfx-password`). The password is never
written to a file of its own or to an environment variable, so a copy of the PFX is useless without the secret store and its key. The service
reads the password at each start and when it renews the certificate.

The password belongs to the service, so the secrets screens and the secrets API leave it out, as they leave out the password of the service's state
login ([host-service.md](host-service.md#the-state-database)). The secrets overview of a Runner or a Gateway does not list it, and the Runner's
`PUT` and `DELETE /api/v1/secrets/<name>` refuse a name under `dbdatakit:server:tls:` with 409, record the refusal in the audit and name
`cert renew`. The service's own `secret` command on its machine lists it:

```
$ docker exec runner dbdatakit-runner secret list dbdatakit:server:tls:
dbdatakit:server:tls:pfx-password  written 2026-12-15 09:12 UTC  key <key id>
```

Earlier versions kept the password in a file beside the PFX: `tls-pfx-password` for the console, the Workspace and the Runner, and `dbdatagateway-selfsigned.pfx.pwd` for the Gateway. A service that finds such a file at its start moves the password into its secret store,
deletes the file and logs the move. The certificate stays the same, so a console that pinned it does not need to pair again. A file that cannot
be read (a Gateway's file copied from another Windows machine) is deleted, and the service makes a new certificate.

Deleting the password from the secret store, or losing the store's key, makes the PFX unreadable. The service then makes a new certificate at its
next start, and the console, which never listed that certificate, can no longer call it: join the server again with a new command from the Add a server screen.

### Renewing the management certificates

Every service makes, keeps and serves its certificate with the same library, so each self-signed certificate lasts 365 days and is renewed 30
days before it ends. Who renews it depends on whether the service has joined a console:

- A service that has not joined a console renews its own certificate. It checks at its start and every five minutes while it runs, and makes a new
  one when fewer than 30 days remain or the machine's names changed. `cert renew` on the Gateway makes one at once.
- A server that has joined a console leaves the renewal to the console, so the console never loses its link to it.
- A certificate an administrator gives (`File` or `Store` mode on the Gateway) is the administrator's to renew.

Each side keeps a list of the certificates it accepts from the other, and accepts any certificate on the list. The console keeps each server's list
in `instances.yaml`; each server keeps the console's list in its state (`joined-console:<id>`). Each entry records the certificate's fingerprint,
when it was added, when the certificate ends and when it was last seen. Once a certificate has ended, its entry is removed, except the last entry
of a list.

```yaml
- id: runner-1
  name: runner-1
  url: https://runner-1.example.com:7810/
  certificates:
    - {fingerprint: 3f0c9a5e..., added: 2026-01-12T10:04:00Z, expires: 2027-01-12T10:04:00Z, seen: 2026-12-14T10:00:00Z}
    - {fingerprint: 9b21d7c0..., added: 2026-12-14T10:00:00Z, expires: 2027-12-14T10:00:00Z, seen: 2026-12-16T09:00:00Z}
  renewed: 2026-12-14T10:00:00Z
```

The console checks every server's certificate, and its own, two minutes after it starts and then every hour. When a certificate has fewer than 30
days left, the console renews it on a weekday between 09:00 and 16:00, the console machine's local time, so a renewal that goes wrong happens while
people are at work. With fewer than 7 days left, or when the certificate no longer covers the machine's names, it renews at any hour. A server's
renewal takes four calls over the link the old certificate secures:

1. The console asks the server to make its next certificate (`POST /api/v1/certificate/next`). The server keeps it beside the one it serves.
2. The console adds the new fingerprint to the server's list.
3. The console tells the server to serve the new certificate (`POST /api/v1/certificate/switch`).
4. The console opens a new connection that accepts only the new certificate. When the server answers, the renewal is done.

The old entry stays on the list until the old certificate ends, so a connection the console opened before the switch keeps working. When the switch
fails, the server keeps serving its old certificate and the console tries again at its next pass. A Gateway group shares one certificate: the
instance that makes the next one shares it with the group, and each instance serves it once the switch is made.

The console renews its own certificate the same way. It makes its next certificate, adds its fingerprint to the list of every server it manages
(`PUT /api/v1/certificate/console`), and serves it only once every server has it. A server that is unreachable holds the switch back until fewer than
7 days remain; after that the console switches, and the server that missed it must join again.

The Servers page shows, for each server, when its certificate ends, when it was last renewed and the fingerprints on its list. A server whose
certificate is inside the 30 days and is not yet renewed, for example because the console cannot reach it, has a warning on its row. The page also
shows when the console's own certificate ends.

Example: a Runner's certificate ends on 2027-01-12. On Monday 2026-12-14 at 10:00 the console renews it: `instances.yaml` then lists both
fingerprints, the Runner serves the new certificate, and the Servers page shows "renewed 2026-12-14". On 2027-01-12 the console removes the old entry.

A join command names the console's certificate thumbprint. A command made before the console renewed its certificate names the old thumbprint and
fails: make a new one on the Add a server screen.

## The services in containers on Linux

On Linux the host service, `dbdatakit`, runs the four services from their images on Docker or rootful Podman ([host-service.md](host-service.md)).
Its settings file, `/etc/dbdatakit/host.yaml`, names the services the machine runs and the image of each, pinned by its digest. For each service the
host mounts:

- the host folder `/etc/dbdatakit/<service>/` at `/data`, owned by the service's image account with mode 0700. The host makes it when it is missing,
  and does not start the service when another account owns it or other accounts can reach it;
- the volume `dbdatakit-<service>` at `/volume`, which no other container mounts.

```
$ cat /etc/dbdatakit/host.yaml
schema: host/1
services:
  console:
    image: ghcr.io/<owner>/dbdatakit-console@sha256:<digest>
  runner:
    image: ghcr.io/<owner>/dbdatakit-runner@sha256:<digest>
$ sudo dbdatakit serve
...
$ sudo ls -ln /etc/dbdatakit
drwx------ 2 10101 10101 4096 Dec 12 10:00 console
drwx------ 2 10103 10103 4096 Dec 12 10:00 runner
```

Each service needs its state database before its first start: a service refuses to start without one. There are two ways to name it:

- The host's settings name one database for every service, in their `state:` section. Each service writes its own `state:` section from it at its
  first start, with a login of its own, and reads the login's password from its own secret store
  ([host-service.md](host-service.md#the-state-database)). Pick this to keep every service on one database server with no password in a file.
  With `state.image` the host starts that database itself, a PostgreSQL container, and makes each login and its password: nothing is typed. With
  `state.connection` on an external server, `dbdatakit state logins --admin <login>` makes the logins through an administrator's login of the
  server and gives each password to its service; or `dbdatakit state grants` prints the statements for an administrator to make them, and
  `dbdatakit state password` gives each login's password to its service.
- The `state:` section of the service's settings file in its host folder names the database. Pick this for a service whose database differs from
  the others'. Write the file as the service's account, readable by it alone:

| Service | Settings file in its host folder |
| --- | --- |
| the console | `/etc/dbdatakit/console/settings.yaml` |
| the Gateway | `/etc/dbdatakit/gateway/config/server.yaml` |
| the Runner | `/etc/dbdatakit/runner/server.yaml` |
| the Workspace | `/etc/dbdatakit/workspace/server.yaml` |

```
$ sudo install -d -m 0700 -o 10103 -g 10103 /etc/dbdatakit/runner
$ sudo -u '#10103' tee /etc/dbdatakit/runner/server.yaml > /dev/null <<'YAML'
state:
  engine: postgres
  connection: "Host=db.example.com;Database=runner;Username=dbdatakit_runner;Password=<the login's password>"
YAML
$ sudo chmod 0600 /etc/dbdatakit/runner/server.yaml
```

The host joins the Gateway, the Runner and the Workspace to the console that runs on the same machine, with nothing typed
([host-service.md](host-service.md#joining-the-services)). A service whose console runs on another machine joins it with the `pair` command that
console prints ([Pairing](#pairing)).

The host makes each service's login and stores its password, and `install.sh` installs the host as a systemd unit ([host-service.md](host-service.md#the-state-database)).

## The Gateway's configuration repository

The Gateway keeps its settings in a git repository, the `config` folder of its data folder, which it makes at its first start. Git refuses a repository
whose folder another account owns. When git refuses `config` for its owner, the Gateway does not start: the start-failure file names the folder, its
owner, the account the Gateway runs as and the fix. This happens when another account made the folder, for example an administrator's command run
before the service first started, or a folder copied from another machine.

Example: `C:\ProgramData\DbDataKit\gateway\config` is owned by `CONTOSO\ada`. The start-failure file says: `The configuration repository
'C:\ProgramData\DbDataKit\gateway\config' cannot be opened: 'C:\ProgramData\DbDataKit\gateway\config' is owned by CONTOSO\ada, and
NT SERVICE\DbDataGateway, the account this runs as, does not own it, so git refuses the repository. As an administrator, make NT SERVICE\DbDataGateway
the owner of the folder and what is in it (icacls "C:\ProgramData\DbDataKit\gateway\config" /setowner "NT SERVICE\DbDataGateway" /T /C), then start
it again.`

## One startup sequence

Every server's `server run` (as a service or not) runs the same steps before it serves anything, from one shared library, on Windows and Linux: settle the
folder and its permissions, then keys, then the certificate, then the state and its migrations, then bind the ports, then join the console. A failure in a
step looks the same in every product, and a fix reaches all four. The library is `Shared/src/DbDataKit.Hosting.Startup`; the join it ends with lives in `DbDataKit.Web`. The library reads one table, `SuiteServices` (each service's name, account, description, program, data and log folders, port sub-block and start order), the only place a service's name is spelled.

| Step | What it does | What a failure says |
| --- | --- | --- |
| folder | the top folder exists and its owner and access list are as the install set them (or `--skip-folder-permissions-check` says otherwise); creates the subfolders it needs | the folder, its owner, the account the service runs as, and that `dbdatakit-console setup single-server` sets it up |
| keys | opens or makes the key ring and secret store as itself | the key file and which grant is unexpected |
| certificate | opens or makes its certificate | the file and the account |
| state | opens or makes the state database and runs its migrations | the engine, the database and the migration |
| ports | binds each listener: the configured port, or a pinned one, or a free one of its sub-block ("Ports" below) | the port, who holds it if Windows says, the excluded ranges |
| join | consumes `join-request.yaml` if there is one and joins the console ("Pairing" below); otherwise checks it is paired | the console's address, what it answered |
| join, in the console | writes the join request of each member its `setup.members` lists that needs one ("Members the console joins at its start" below) | `settings.yaml` and the setting that cannot be used |

A Gateway with a join request waiting joins at the start of its ports step, before its listeners start: a listener of its own on the management API's
address, with the certificate the management API presents, answers the console's call back and then stops. The Gateway then starts its listeners on the
ports and with the key the join handed over, and an instance of a group serves the group's certificate. A refused join still fails the join step.
The console lists the Gateway a few seconds before its listeners answer, between the join and the start of the listeners, and retries its first
calls to it.

The `logs` subfolder and the failure file come before the first step. A step that fails writes the failure file and the process exits non-zero (the
service manager records the failure); `service check` and `setup single-server` print the file.

Example: the Gateway's service starts on a folder an administrator's account made before this design. It stops at the folder step, and
`C:\ProgramData\DbDataKit\logs\startup-failure-dbdatakit-gateway.txt` names the folder, its owner, the account `NT SERVICE\DbDataGateway`, and that
`dbdatakit-console setup single-server` sets it up; `services.msc` shows a failed start, and `setup single-server` prints the same file.

## Logs and the startup-failure file

Logs are in one place: `C:\ProgramData\DbDataKit\logs\<program>\` (Linux `/var/log/dbdatakit/<program>/`). A failed start is reported in
`C:\ProgramData\DbDataKit\logs\startup-failure-<program>.txt`: at each start the service writes "starting since <time>, step: <step>, not finished",
rewritten as each step begins ("starting since 2026-11-17T09:12:03Z, step: certificate, not finished"), so a crash says how far it got; it deletes the
file when startup succeeds; when startup fails it writes the full reason (the account, the folders, the exception chain, hints such as Windows' excluded
port ranges). No file means a clean start; a leftover "not finished" line means a crash the service could not report. The first service to start creates `logs` with the protection below; each
service account creates and owns only its own subfolder and its own failure file; no service reads another's. Installers and `setup` print the file, so
"Cannot start service" always comes with its reason.

Where a server keeps its logs and its failure file depends on its data folder:

- The data folder is the service's folder of an install (`C:\ProgramData\DbDataKit\runner`, Linux `/var/lib/dbdatakit/runner`): the shared
  `logs` folder above (Linux `/var/log/dbdatakit`).
- The data folder has the service's folder name under another root (`D:\suite\runner`): a `logs` folder beside it (`D:\suite\logs`).
- Any other data folder, such as a run from a terminal on a folder of its own or a test's folder: a `logs` folder inside it. Such a run never writes
  to the machine's logs folder.

Example: when `dbdatakit-runner server run --repo C:\dev\runner-dev` fails at the ports step, it writes
`C:\dev\runner-dev\logs\startup-failure-dbdatakit-runner.txt`. On Linux, `--repo /home/ana/runner-dev` writes
`/home/ana/runner-dev/logs/dbdatakit-runner/startup-failure-dbdatakit-runner.txt`.

`<program>` in these names is the service's program (`dbdatakit-gateway`), the same as its systemd unit. On Windows the `logs` folder gives Administrators and SYSTEM full control, each service account "create files" and "create folders" on that folder only, and CREATOR OWNER full control, so each service owns what it creates there and nothing else; on Linux systemd creates each service's `/var/log/dbdatakit/<service>/` when it starts the unit (`LogsDirectory=`), owned by the service's user with mode `0700`, and the failure file is `/var/log/dbdatakit/<service>/startup-failure-<service>.txt`, mode `0600`. A service that finds its own subfolder or failure file owned by another account writes nothing there and says so in the event log.

## Program names

Each of the four services has a program of its own. The program's name is what a person types and the name of its file. Its releases carry the
same name: the release tag, the zips and MSIs, the image and the install folder. It is also the service's product id: what the server reports on
`/version`, what it joins the console with, and what the console and the state databases key it by.

| Service | Program, release name and product id |
| --- | --- |
| Console | `dbdatakit-console` |
| Gateway | `dbdatakit-gateway` |
| Runner | `dbdatakit-runner` |
| Workspace | `dbdatakit-workspace` |

The program `dbdatakit` is the host service, which runs the four services in containers on Linux ([host-service.md](host-service.md)). It is not a
service of its own and does not join the console. Its release is tagged `dbdatakit/v<version>`, with the zip `dbdatakit-v<version>-linux-x64.zip` and
`images.json`, which names each image of the release by its digest ([releases.md](releases.md#the-images-of-a-release)).

The Gateway's names, as an example:

- The program is `dbdatakit-gateway.exe` on Windows and `dbdatakit-gateway` on Linux.
- A release is tagged `dbdatakit-gateway/v<version>`. Its zips are `dbdatakit-gateway-v<version>-win-x64.zip` and
  `dbdatakit-gateway-v<version>-linux-x64.zip`, and its MSI is `dbdatakit-gateway-v<version>-win-x64.msi`.
- The image is `ghcr.io/<owner>/dbdatakit-gateway`.
- `install.sh --system` installs it in `/opt/dbdatakit-gateway`. The MSI and `install.ps1` install it in `%ProgramFiles%\dbdatakit-gateway`.
- On Linux the systemd unit is `dbdatakit-gateway.service`, it runs as the user `dbdatakit-gateway`, and its startup-failure file is
  `/var/log/dbdatakit/dbdatakit-gateway/startup-failure-dbdatakit-gateway.txt`.
- The Windows service is `DbDataGateway`.
- The server reports the product `dbdatakit-gateway` on `/version` and when it joins the console. `dbdatakit-console instance list` shows that product.

Example: `dbdatakit-gateway server pair --max-role admin` prints a pairing code, and `systemctl status dbdatakit-gateway` shows the service that runs
`/opt/dbdatakit-gateway/dbdatakit-gateway server run`.

`SuiteServices` (`Shared/src/DbDataKit.Hosting.Startup/SuiteServices.cs`) holds each service's product id and program. `scripts/check_program_names.py`
fails when a document, a script or the code still types an old program name with one of its commands, names an old program's file, or names an old
release tag, zip, image or install folder. It also fails on an old program name in quotes where code uses it as a program, in any kind of file: a test
that compares the first word of a printed command with it, a `program` or `BinaryPath` value, a process started by that name, or an image built or
run under it with `docker build` or `docker run`. A product id in quotes, such as the `product` of a server, is not a hit.

## Service names, accounts and descriptions

The Windows services are exactly `DbDataKit`, `DbDataGateway`, `DbDataRunner` and `DbDataWorkspace`, each running as `NT SERVICE\<that name>`. Their
descriptions:

- `DbDataKit`: "DbDataKit console: sign-in, users and management of the Gateway, Runner and Workspace servers."
- `DbDataGateway`: "DbDataKit gateway: serves data, semantic models, master data, apps, dashboards and reports to people, applications and agents."
- `DbDataRunner`: "DbDataKit runner: runs published tasks (data loads, replication, deployments and quality checks) on schedule or on demand."
- `DbDataWorkspace`: "DbDataKit workspace: where people and agents author, test and publish apps, data models, replications and master data."

The ODBC proxy's two programs are Windows services of their own, installed on a machine apart from the suite (`docs/odbc-proxy.md`):

- `DbDataOdbcProxy64`: "DbDataKit ODBC proxy (64-bit): reads data sources through this machine's 64-bit ODBC drivers for the services of a paired console."
- `DbDataOdbcProxy32`: "DbDataKit ODBC proxy (32-bit): reads data sources through this machine's 32-bit ODBC drivers for the services of a paired console."

Each Windows service's display name, the name `services.msc` lists, is its service name (`DbDataRunner`).

On Linux each service has a system user named as its program (`dbdatakit-gateway`) in the group `dbdatakit`, made by `install.sh --system`. Its
systemd unit is named as the program too (`dbdatakit-runner.service`), and the unit's `Description=` is the service's description above. Example: `systemctl
status dbdatakit-runner` shows `dbdatakit-runner.service - DbDataKit runner: runs published tasks (data loads, replication, deployments and quality checks)
on schedule or on demand.`

Each server's `service install` registers its Windows service under that name and account, with that description. The names and descriptions are
written once, in `SuiteServices` (`Shared/src/DbDataKit.Hosting.Startup/SuiteServices.cs`), and the MSI, `install.ps1` and the `dbdatakit-full` Scoop
package take the service names from there too. Example: `sc qdescription DbDataRunner` prints the runner's description above, and `dbdatakit-gateway service install` registers `DbDataGateway`
running as `NT SERVICE\DbDataGateway`.

Windows compares service names without case, and makes a virtual account's SID from the upper-case name. A Gateway registered as `dbdatagateway` by an <!-- retired-name-ok -->
earlier release is therefore the same service, and `NT SERVICE\DbDataGateway` is the account it already runs as: its key files and folders stay readable
to it.

## Ports

The suite uses one range, **7800 to 7899**, outside Windows' default ports (80, 443, 135, 445, 3389, 5040, 5357, 5985, 5986, 7680, 47001, the dynamic
range 49152 to 65535) and common developer ports. Each service has a sub-block: the console 7800 to 7819 (default 7800), the Gateway 7820 to 7839, the
Runner 7840 to 7859 (default 7840), the Workspace 7860 to 7879 (default 7860), the ODBC proxy's 64-bit program 7880 to 7884 and its 32-bit program
7885 to 7889 (`docs/odbc-proxy.md`); 7890 to 7899 are spare. With no port configured, a service takes a free
port of its sub-block at first start and pins it in its own settings. Windows' excluded port ranges (Hyper-V and WinNAT reserve ranges that move at boot)
are still skipped, because a machine whose dynamic range was lowered can reserve inside any range; when the whole sub-block is excluded the service fails
and the failure file names the ranges. A configured port is never moved. A free port is found by binding it, which skips a port another program holds. The service reads the excluded ranges from Windows at each start, because Windows can let a loopback listener bind inside an excluded range. The identity home, when it runs on its own, keeps a port in the console's sub-block. The service reports its address to the console
when it joins.

Where the console, the Runner and the Workspace take their port from, at each start:

- `--listen` is given on `server run`: that address, as given. It is never written to a file.
- The server's settings file has a `listen:` line: that address. The file is `settings.yaml` in the console's folder, and `server.yaml` in the
  Runner's and the Workspace's.
- Neither: the first port of the service's sub-block that can be bound, on `localhost` for the console and on `127.0.0.1` for the Runner and the
  Workspace. Once the server listens on it, the server writes it as the `listen:` line, so every later start uses the same port.

A port from `--listen` or from the `listen:` line that another program holds fails the ports step, and the failure file names the port. The server
never takes another one. To move a server, change its `listen:` line and restart it. The `listen:` line a first start writes:

```yaml
# The address this server listens on, chosen from its ports at its first start. Change it to move the server; --listen overrides it.
listen: https://127.0.0.1:7841
```

Where `health check` asks, with no `--url`:

- The server's settings file has a `listen:` line: that address. A server that listens on `0.0.0.0`, `::` or a host name is asked on `localhost`.
  `--repo` names the server's folder when it is not the default one.
- The file or its `listen:` line is not there: the default address (`https://localhost:7800`, `:7840` or `:7860`).
- The file cannot be read, or its `listen:` line is not an address: the check asks nothing and exits 1. It names the file and `--url`, because
  another program could answer on the default address and the check would then report the wrong server.

The Gateway's `health check` asks its Flight SQL address (`flightsql.listen`) from `config/server.yaml` in its data folder, which `--repo` names in the same way.

Example: on a Runner whose `listen:` line is `https://127.0.0.1:7841`, `dbdatakit-runner health check` asks `https://127.0.0.1:7841/health/live` and
prints `healthy: HTTP 200`. On Linux the Runner's folder is closed to every user but the service's, so the same command run by another user
prints:

```
The address the server listens on cannot be read: Access to the path '/var/lib/dbdatakit/runner/server.yaml' is denied. Fix the listen: line, or give the address with --url.
```

Run it with `sudo`, or give the address: `dbdatakit-runner health check --url https://127.0.0.1:7841/health/live`.

`dbdatakit-console setup link` and `user invite` start their links with the console's `listen:` address when `--url` is not given. The identity home on its
own (`dbdatakit-console identity run`) listens on 7819 unless `--listen` says otherwise.

Example: on a workstation with WSL, 7840 is inside a reserved range; the Runner takes 7841, pins it, and the console's Servers page shows
`https://host:7841`.

**The `listen` setting.** Every service and every listener of the Gateway has one setting, `listen`: an address written the way Kestrel writes it, with its
scheme, address and port, or a list of addresses.

```yaml
listen: https://127.0.0.1:7841                       # one address
listen: [https://0.0.0.0:7841, https://127.0.0.1:9443]   # a list: the server listens on each
```

- The address is `https://0.0.0.0:7841`, `https://127.0.0.1:9443`, `https://[::1]:9443`, `https://localhost:7800` or `https://*:7841`. A bare port, a
  host name with no port or an address with a path is refused, naming the file and the setting.
- `https` uses the service's certificate. The Gateway's Flight SQL listener is the one that takes `http`, and only when `tls.mode` is `None`.
- A list and a single address mean the same thing in every file, on the command line (`--listen https://127.0.0.1:7841;https://127.0.0.1:9443`) and in an
  environment variable. The first address of a list is the one a server reports to the console.
- A file with `port` or `address` in place of `listen` is refused naming the file and the setting; there is no other spelling.
- The Gateway has no top-level `listen`: Flight SQL's address is `flightsql.listen`, and a file, an environment variable or a flag that sets the top-level one is refused naming `flightsql.listen`.
  A Gateway of an earlier release wrote the Flight SQL port it chose at its first start as a top-level `listen` (`listen: https://0.0.0.0:7821`). After
  the upgrade that Gateway does not start, and its startup-failure file says to move the address under `flightsql:`. The Gateway never rewrites the
  line itself: write `flightsql: { listen: https://0.0.0.0:7821 }` in `config/server.yaml` in its place and start the Gateway again.

**The Gateway's listeners.** A Gateway has three listeners by default: the public HTTPS listener (`public.listen`), Flight SQL (`flightsql.listen`) and the management
API (`management.listen`, on the loopback address). None has a fixed port. A listener with no `listen` takes the first free port of the Gateway's block, 7820 to
7839, at the first start, in that order, and the Gateway writes it to `config/server.yaml` once it listens on it. A Gateway started with no settings therefore listens
on 7820, 7821 and 7822, or the next free ports, and on the same three after every restart. A module (`apps`, `identity`, `store`, `views`, `feeds`, `mcp`)
has a `listen` of its own only when the administrator writes one (`apps.listen`, `rest.listen` for feeds); without it the module answers on the public listener.
The console's Gateway overview lists each listener with the addresses it took, so the ports a first start chose are read there.
The PostgreSQL wire listener (`pgwire.listen`) is reserved the same way: it has no fixed port, 5432 included, and takes a free port of the block once
its protocol is built. Its address is written like the others, such as `https://0.0.0.0:7823`. The wire protocol negotiates TLS on its own port, so
`https` there means the listener requires TLS. Until the protocol is built, `pgwire` in `modules` is a configuration error:

- `dbdatakit-gateway config check` reports it, with exit code 2, before any start.
- The Gateway does not start and exits with code 2 before it binds any port. The message reads "`pgwire` (the PostgreSQL wire listener) is in
  `modules`, and its protocol is not built in this version of the Gateway, so the Gateway does not start with it."
- A misspelled module (`modules: [flighsql]`) is refused as "`flighsql` is not a module of this server", and the fix lists the modules a Gateway can
  start with. `pgwire` is not in that list.

The ports step of the start checks every address of every listener. A port that another program holds, or that Windows excludes, fails the step, and the failure file
names the port and the excluded ranges; the Gateway never moves a port it was given. A container sets the ports it publishes itself (`DBDATAKIT_Gateway__FlightSql__Listen=https://0.0.0.0:7821` in the image). The image does not set the public
listener, so inside the container it takes 7820 and is not published.

When a further Gateway joins an existing group, the join hands it the ports of the group's first instance: those of `public.listen`, `flightsql.listen` and
`management.listen`, as the first instance reported them when it joined. The new instance keeps an address of its own and takes the scheme and the port
from the group:

- Its `config/server.yaml` names an address for the listener: that address, with the group's port.
- It names none: the listener's default address, `0.0.0.0` (`127.0.0.1` for the management API), with the group's port.

A first instance of an earlier release reported Flight SQL's port under the old name `listen`. A further Gateway of this release does not read that
name: it takes the group's public and management ports and chooses a free port of the block for Flight SQL, such as 7823 where the first instance
listens on 7821. Clients and a balancer set for 7821 then miss the new instance. Upgrade the first instance before you add another, or write the
group's address in the new instance's `config/server.yaml` (`flightsql: { listen: https://0.0.0.0:7821 }`) before it joins.

The instance writes the result to its `config/server.yaml` and its listeners start on it. If a port is taken on the new machine, the instance fails at
the ports step naming the port, listens on nothing, and never picks another. So every instance of a group listens on the same ports, and a client or a
balancer set for one instance is right for all of them.

A `listen` given on the command line or in an environment variable (the image's `DBDATAKIT_Gateway__FlightSql__Listen`) still wins over the file, so an instance
started with one keeps the port it was given. A port that an administrator changes by hand on the first instance reaches a new instance only after the
first instance joins again.

Example: the first Gateway of group `sales` takes 7820, 7821 and 7822 for its public, Flight SQL and management listeners (or the next free values) and
pins them, with Flight SQL on `https://10.0.0.5:7821`. A second instance joined to `sales` on another machine, with no settings, gets 7820, 7821 and 7822
from its join and writes `flightsql: { listen: https://0.0.0.0:7821 }`. It does not write `https://10.0.0.5:7821`, because that is the first machine's address and the
second machine cannot listen on it. If 7821 is held on the second machine, its `startup-failure-dbdatakit-gateway.txt` names 7821 (and the program holding
it, if Windows says) and the instance does not start until the port is freed.

## Skipping the folder permissions check

`--skip-folder-permissions-check` (on `server run`, `service install` and `dbdatakit-console setup single-server`, which record it in the registered service's
settings), and the setting `startup.skip_folder_permissions_check: true`, let the folder step accept a folder whose owner or
access list is not the strict one: a test's temporary folder, a checkout, a test install. It is accepted everywhere, under a service manager too: the user
decides. It is always visible: a warning at every start, a line in `service check`, and the server marked on the console's posture page. Without a named
switch, strict checks get loosened in code "just for this case" and stay loose.

The setting goes in the server's own settings file: `settings.yaml` in the console's folder, `config/server.yaml` in the Gateway's, `server.yaml` in
the Runner's and the Workspace's.

```yaml
startup:
  skip_folder_permissions_check: true
```

Where a skipped check shows:

- At every start: a warning on standard error that names the switch and what the check would have found. A Windows service also writes it to the
  Application event log, as a warning.
- `service check`: the line `startup.folder-permissions` names the service and the switch (the registered command line, or the setting and its file).
- The console's Bindings page, under "Posture choices": a line names every server that skips the check, the console included. Each server reports it in
  the `loosened` list of its `/version` answer.

Without the switch, a folder that fails the check stops the start at the folder step. The failure file names the folder, its owner, the account, what is
wrong, and the flag and the setting.

Example: a developer starts a Runner on a folder every account can write to.

```
$ dbdatakit-runner server run --repo ~/work/runner-a
The start failed at the folder step: The folder '/home/ada/work/runner-a' is owned by ada, and the service runs as ada. Every account on the machine
can write to it (mode 0777). `dbdatakit-console setup single-server` sets the folder up. To start on the folder as it is (a test's folder, a checkout), give
`server run` --skip-folder-permissions-check or set startup.skip_folder_permissions_check: true in /home/ada/work/runner-a/server.yaml. The full reason
is in /home/ada/work/runner-a/logs/startup-failure-dbdatakit-runner.txt.

$ dbdatakit-runner server run --repo ~/work/runner-a --skip-folder-permissions-check
Warning: dbdatakit-runner skips the folder permissions check (--skip-folder-permissions-check): the data folder '/home/ada/work/runner-a' is used whatever
its owner and access list. The check would refuse it: Every account on the machine can write to it (mode 0777).
Serving on https://127.0.0.1:7840 ...
```

## Pairing

The console is the only pairing host and the root of trust; every service uses one pairing library. The console generates, on its command line or in
the web console, a command for the administrator to run on the remote machine:

```
dbdatakit-runner pair --host https://console:7800 --token <single-use> --console-thumbprint sha256:<hex>
```

The token is 128 random bits, shown once when it is made, single-use, short-lived (15 minutes by default; `--minutes` sets up to 24 hours) and scoped to one product, a role ceiling and the group it joins; the thumbprint makes the
first connection trusted. `pair` only records the join settings and (re)starts the service; the service joins at start as its own account, sends its
address and certificate fingerprint, and the console calls back once to confirm and pins it. A server calls the console once, to join; every other call is
the console calling the server. Users never copy codes between services except by running the generated command. `--token -` reads the token from
standard input for whoever prefers that. All automation is a subcommand of our programs, never an OS-specific script.

`--no-restart` writes the join request and leaves the program's installed service (a systemd unit or a Windows service) as it is. Use it for a server
you start yourself on a machine that also has the suite installed, such as a build run from a checkout with its own data folder: that server joins at
its next `server run`, and the installed service keeps running. `scripts/dev-instance.sh start` pairs its development services this way.

```
$ dbdatakit-runner pair --host https://localhost:7800 --token <single-use> --console-thumbprint sha256:<hex> --repo /srv/runner-dev --no-restart
Wrote the join request /srv/runner-dev/join-request.yaml; the server joins https://localhost:7800 at its next start.
Did not restart the service (--no-restart). Start the server to join: dbdatakit-runner server run --repo /srv/runner-dev
```

```
console (CLI or Add a server screen)       remote machine (administrator)                 the service, as itself
 invite: product, role, group  ─────►  dbdatakit-runner pair --host ... --token ... --console-thumbprint ...
   keeps a verifier made from the token     writes join-request.yaml, (re)starts ─────►  startup step "join":
                                                                                           POST <host>/api/v1/join, TLS pinned to the thumbprint
                                                                                           {token proof, product, address, certificate fingerprint, public key}
   checks the token (product, group,  ◄────────────────────────────────────────────────
   expiry, unused), calls back the address
   with the fingerprint pinned  ─────────────────────────────────────────────────────►   answers the callback
   records the instance, spends the token,
   hands the group key and any link  ─────────────────────────────────────────────────►  keeps console key, group key, link; deletes the request
```

**The token never travels in clear.** The join carries a proof made from it, as a pairing proof was made from a code, over TLS pinned to the console's
thumbprint, so a machine in the middle neither learns the token nor passes for the console. A wrong thumbprint, an expired or spent token, another product
or another group is refused, and audited with who made the token and nothing of its value.

**Join tokens are rows of the console's state**: a table of the `trust` module, added by its own migration, holding a verifier made from the token, its
product, role ceiling and group, who made it and when it ends. The verifier is the public half of a key derived from the token. It checks a join's
signature and cannot make one, so a copy of the console's state is not enough to join a server. The console's Add a server screen lists the tokens still waiting, never their values, and
cancels them.

**Groups.** The instances of a Gateway group or a Runner group share one state database, and with it one instance id. The token names the group
(`dbdatakit-console setup invite gateway --group sales`). The console keeps one key per group in its own secret store and hands it over in the join's answer: it
makes the key at the first instance's join, and every further instance that joins with a token for the group gets the same key, so nobody copies a key
by hand. The instance keeps the key in its own secret store. A key that does not open what the group's state already holds is refused, naming the
secret, and the join step fails. A Gateway that starts with a join request waiting makes no key of its own until the join has given it the group's.

A Gateway group's identity home protects its signing keys with the same key, so every instance that joined the group signs people in and checks the
home's tokens with no other key copied. Signing keys a Gateway protected with the earlier secret `dbdatakit:gateway:identity:signing-keys` are
protected again with the group's key at the next start of an instance that holds that secret, which then removes it. Until that start, an instance
that does not hold the secret refuses to start and names it, so start the instance that made the home first.

A Gateway that ran alone before it joined made its own key at its first start, and its state holds values protected with that key. The Gateway sends
the key with its join:

- The console keeps no key for the group yet: it keeps the key the Gateway sent and hands it to every further instance of the group.
- The console already keeps a key for the group: it hands that key back, and the rule above applies.

The key travels only inside the join's TLS connection, which is pinned to the console's certificate.

Example: an administrator installs a Gateway from its MSI, uses it alone for a week, then runs the `pair` command the console made. The Gateway's
pass-through sessions and its clients' secrets keep working after the join, and a second instance joined to the group later opens them.

A token for a named group is refused for a server whose state is another database than the group's (it would be a group of its own), and for an
instance the console already knows under another group. The joining server is told why:

```
The join token was made for group night, and this server is not an instance of it: the instances of a group share one state database, and this one has
its own. Point this server's state at the group's database, or make a command for a group of its own on the console.
```

**Which instance of a group the console calls.** The console calls a group at the address of the instance that joined first. `instances.yaml` has one
entry per instance id, and every instance of a group has the group's id:

- A further instance joins from another address: the entry keeps the first instance's address and certificate. The further instance accepts the
  console's calls through what the group's state holds about the console.
- The first instance joins again from its own address, for example with a new certificate after its old one was lost: its entry is replaced.
- A token that names no group is used by an instance the console already knows: the instance joins under the group the console knows it by.

Example: Gateways `gw-a` and `gw-b` are instances of `sales`, and the Servers page lists `sales` at `gw-a`'s address. When `gw-a` moves to a new
address, the console keeps calling the old one. To move it, remove the server on the Servers page, make a new command for `sales`, and run it on
`gw-a`.

Runner and Gateway groups never pair with each other directly. Linking a Gateway group with a Runner group is a console action (`docs/architecture.md`,
"What runs where"); a new instance of a linked group gets the link with its join.

**Networks where a server cannot reach the console.** A join needs the server to reach the console once. When it cannot, pair the server by a code
instead: the console calls the server, and the server never calls the console. Run `<program> server pair [--max-role <roles>]` on the server,
which prints a single-use code, then give the server's address and the code to the console: the pairing form of the Servers page, or
`dbdatakit-console instance add <address> --code <code>`. The console pins the server's certificate. Example: a Runner in a network that the console
can reach but that cannot reach the console's 7800; the administrator runs `dbdatakit-runner server pair` on it, types its address and the code on
the Servers page, and the Runner is listed ready. The console hands a Runner paired this way its group's key. A further instance of the
group is paired on the Servers page with **Join an instance to a runner group**, by its address and a code made on it.

**Planned.** The console starts a join by token itself, for a server that cannot reach it. The console still makes the command for the remote
machine, token included, and then either takes the server's address up front or waits for the administrator to run the command there and enter the
address the command prints. The console then connects to the server and pins it, with the same token scope and single use.

## The console's publisher key

The console signs each version it deploys to a Runner or a Gateway with a publisher key of its own. Every Runner and Gateway group the console
manages trusts that key for each kind of definition the group takes, so a version the console signs verifies there when the group requires
signatures. Command lines do not publish to a Runner or a Gateway: the console deploys.

The console adds its key to each group itself:

- A server joins: the console adds the key to the server's group a few seconds after the join, once the server holds the console as a client.
- The console starts: it checks every Runner and Gateway it manages and adds the key where the group does not list it yet. A group that joined, or
  was paired by code, before the console had a publisher key gets it this way.
- A server does not answer: the console tries again later, waiting longer each time, up to ten minutes between tries.

The console asks the group which kinds it takes (`GET /api/v1/trust`) and adds the key for each kind that does not list it
(`PUT /api/v1/trust/{kind}/keys`), labelled `dbdatakit console <console id>`. Adding a key needs the administrator role on the server, which a
join gives the console unless the token named a lower ceiling. The group's Publishers page (the Gateway's `/trust`, the Runner's Publishing card)
shows the key. A key an administrator revoked there stays revoked: the trust store keeps it revoked, and the console does not add it again. A server
that refuses the key is recorded in the console's audit as `server.trust`, and the console tries again later.

Example: Ana joins a Runner with the command the Add a server screen printed. A few seconds later the Runner's Publishing card lists the key
`dbdatakit console console-3f2a9c1e07b4` for `integration`, and a package the console deploys to that Runner is recorded as signed and verified.

The command lines do not send a package or an app to a Runner or a Gateway; the console deploys them. What the command lines still do:

- `dbdatasync package publish --to runner --out <folder>` writes the package, and `--check` says what it would hold.
- `dbdatabuild project publish --to runner --out <folder>` writes the package.
- `dbdatakit-gateway apps publish --dir <folder>` publishes an app into the Gateway whose data folder it is given.

## Setting up one machine, or inviting another

`dbdatakit-console setup single-server` registers, starts and joins every suite service installed on the machine, through the shared service library (a library
call, not a command line), each with a single-use join token in its settings:

1. It finds the suite's programs installed beside `dbdatakit-console` (the folders of the suite's table of services, the layout every package uses) and, for each,
   the service it should register.
2. For each, in start order: it registers the service if it is not registered (or registers it again when it points elsewhere); sets the top folder's
   owner and access list; sets the program folder's access list (Administrators and SYSTEM full control, everyone else read and execute, inheritance cut,
   so a user cannot plant a file beside a program a service runs); for a server the console does not list yet, mints a join token and writes the join request; starts the service.
3. It waits for each to be listening and joined, printing `registered · started · listening · joined` per service and, for a service that fails, the
   contents of its `startup-failure-<program>.txt`.
4. It ends with a summary: what is ready, what is not, the console's address, and the first administrator's setup link from `FIRST-RUN.txt`. Run again,
   it skips what is done: a service registered here, running and joined is left alone, so it picks up where it stopped.

`--skip-folder-permissions-check` given to `setup single-server` is passed on to the services it registers and recorded in their settings ("Skipping the
folder permissions check" above). `dbdatakit-console setup single-server --stop` stops every suite service on the machine (before `scoop update`, for example).

Example: on a fresh machine `dbdatakit-console setup single-server` prints four lines that reach `joined`, then the console's address `https://host:7800` and the
setup link; if the Runner's configured port is held, its line stops at `started`, the contents of `startup-failure-dbdatakit-runner.txt` follow, the summary
names the Runner as not ready, and a second run after the port is freed finishes it and leaves the other three alone.

`dbdatakit-console setup invite <gateway|runner|workspace|proxy-x64|proxy-x32> [--role <ceiling>] [--group <g>]` mints a join token and prints the pairing command for a remote
machine; the console's Add a server screen makes the same call.

```
$ dbdatakit-console setup invite runner --role operator --url https://console.example.com:7800
Run this on the runner's machine, as an administrator, before 2026-11-21 09:27:03Z. It works once:
    dbdatakit-runner pair --host https://console.example.com:7800 --token k7d2mq4x5vbn6r3ta2wq4zj7pa --console-thumbprint sha256:3f0c9a5e...
```

`--url` is the address the server's machine reaches the console at; without it the command names the console's `listen:` address, and a
loopback address works for a server on the console's machine only. `--minutes` sets how long the token works (15 by default, up to 1440). The
command reads the console's certificate and writes the token into the console's state, so it runs on the console's machine; it fails, saying so,
before the console's first start.

The console's **Add a server** screen (in the Servers group of the navigation, for administrators) makes the same token:

- **Make the command.** The administrator chooses the server (a Gateway, a Runner, a Workspace, or the 64-bit or 32-bit ODBC proxy), ticks the
  roles of the ceiling (admin is ticked to start with), names a group if the server joins one, sets how many minutes the command works (15 to start with) and checks the console's address.
  The address starts as the one the browser opened the console at; a server on another machine needs an address that machine reaches. The screen
  shows the command once, with a Copy button: the console keeps no copy of the token, and a command that names a loopback address carries a note
  that only a server on the console's machine reaches it. The servers, the roles and the limits on the form come from the console
  (`GET /api/join-tokens/choices`), so the screen offers exactly what `setup invite` accepts.
- **Waiting to be used.** Every token made on the screen or with `setup invite` is listed until a server spends it or it ends: the server, the
  ceiling, the group, who made it and when it ends. Cancel ends a token, so its command joins nothing. The console's audit records who made a token
  on the screen (`join_token.create`) and who cancelled one (`join_token.cancel`); a token made with `setup invite` is recorded as `server.invite`.
- **Joined.** Once the server has joined, its token leaves the list and the server is listed under All servers.

Example: Ana opens Add a server, chooses Runner, keeps admin and presses Make the command. She copies `dbdatakit-runner pair --host
https://console.example.com:7800 --token k7d2mq4x5vbn6r3ta2wq4zj7pa --console-thumbprint sha256:3f0c9a5e...` to the Runner's machine and runs it there
as an administrator. The Runner restarts and joins, its token leaves the list, and All servers shows the Runner as Ready.

When a join is refused, the server's start stops at the join step and its startup-failure file says what the console answered, for example
`The console at https://console.example.com:7800 answered: The join token was already used. Make a new command on the console (dbdatakit-console setup
invite).` The join request stays in the data folder, so the next `pair` command replaces it.

## Members the console joins at its start

The console can join servers at their first start, with nothing typed. Its `settings.yaml` lists the servers under `setup.members`. Each member names
its server and the folder the console writes its join request into, a folder that the console and the member's machine or container both reach:

```
setup:
  members:
    - server: gateway
      folder: /join/gateway
```

1. At its start, the console's join step writes `join-request.yaml` into each member's folder, with a single-use token of the administrator ceiling. A
   member of a Gateway or Runner group adds `group: <name>`. The token is in the console's audit as `server.invite`, made by the console itself. On
   Linux, only the console's own user can read the file.
2. Before the member starts, something with the right to read the file moves it into the member's data folder, owned by the member's user.
3. The server's join step joins the console named in the request and deletes the request. The console lists the server as ready.

The console writes a member's request again at a later start in one case: the member's last token ended unused. A member that joined gets none, a
member whose request is still waiting gets none, and a member whose token a person cancelled on the Add a server screen gets none. When a member did
not start within the token's 15 minutes, restart the console, then the member: the console writes a new request, and the member takes it.

The request names the console by its host name, and the console calls each member back at the member's host name.

A `setup` section that cannot be used fails the console's start at the join step, naming `settings.yaml` and the setting: a server that does not join
the console (`'store' is not a server that joins the console`), a folder that is not a full path, or a folder two members name.

The host service joins the services it starts in another way: it has the console make each request and writes it into the service's host folder
itself ([host-service.md](host-service.md#joining-the-services)), so its console needs no `setup` section.

## Scoop

Scoop installs no service by itself: the services are registered against Scoop's `current` folder, which Scoop repoints on update, and no program files
are copied. `post_install` (and the manifest's notes) print the next commands: `dbdatakit-console setup single-server`, and how to update. On an uninstall
`pre_uninstall` stops the services and prints the `sc.exe delete` commands that remove them. No other service command is run by the Scoop scripts: what
runs as an elevated script inside another program cannot be tested like our own code, so the script stays this small.

**Updating.** Scoop refuses to update an app while a process runs from its folder ("Running process detected, skip updating"), and it does so **before
any hook runs**; that refusal is why the package once copied the programs to `%ProgramData%\DbDataKit\bin\<version>` and ran the services from the copy.
Copying the programs is not an option, so an update is three commands:

```
dbdatakit-console setup single-server --stop     # or Stop-Service on each service
scoop update -g dbdatakit-full
dbdatakit-console setup single-server
```

Whether it can become one command depends on two facts about Scoop:

- **Which `pre_uninstall` runs.** During `scoop update` the hook that runs is the one in the **installed** version's manifest, not the new one's. A new
  manifest alone therefore cannot show what an update does: the check installs a version N whose manifest carries the hook, then updates to N+1.
- **The running-process check.** Scoop looks for processes running from the app's folder before it runs the hooks, unless Scoop's setting
  `ignore_running_processes` is set.

If both allow it, `pre_uninstall` stops the services itself and an update is `scoop update` followed by `dbdatakit-console setup single-server`; otherwise
stopping the services stays the user's first step. What the check found, against the Scoop version CI installs, is recorded in `docs/ci-lessons.md`.

## Commands named `check`

`service check` checks a service's registration, settings and folder permissions, and prints the startup-failure file of the last start; `health check`
asks whether a running service answers. A command that checks something is named `check`, as `cert check` and `config check` are.
`scripts/check_docs_commands.py` fails when a tracked file (a command, a type, a test, a doc or a plan) uses the earlier name of `service check`
again; CI runs it in `repo-checks.yml`.

## Clean break

The old ways of pairing still work today: a code made with `<program> server pair` and given to the console (`instance add --code`, the Servers
page), a server that announces itself to a console's `--announce-listen` port, and the single-machine bundle (`bundle init`). The old default
ports are gone: nothing listens on them.

**Planned.** The code pairing, the announcement and the bundle are being removed. Installs made before this design will then be set up again:
existing pairings, data folders made by the administrator's account, and clients set to the old ports. Nothing will be silent: each thing an old
install leaves behind will be found by someone, who says what they found and what to do. None of these messages is built yet.

| What is found | Who will say it | What it will say |
| --- | --- | --- |
| a file inside a service's top folder, other than `join-request.yaml`, owned by another account than the service (the old install made it) | the service, at the folder step | the file, its owner, and: stop the service, move the folder aside, run `dbdatakit-console setup single-server` (an install made before this design is set up again) |
| `server.yaml` listing a console paired the old way (a code, an announcement or the bundle) | the service at start (a warning), `service check`; the pairing is not used | the console and the command that pairs it again |
| `instances.yaml` with entries paired the old way | `dbdatakit-console setup single-server` (it removes them, naming each, and pairs this machine's services again), the Servers page (the entry says "paired the old way" with the generated command) | the server and the command |
| a service registered as `dbdatagateway` | `setup single-server` (it stops and removes it, registers `DbDataGateway` on the same folder, and says so) | both names <!-- retired-name-ok --> |
| services registered from `%ProgramData%\DbDataKit\bin\<version>` | `setup single-server` (it registers them against the program folder and removes the copy, saying so) | the old and the new path |
| `bundle.json` in the console's folder, `--announce-listen` | the console refuses to start | the file or option and what replaced it (as the console refuses the removed `runner:` section) |
| `DBDATAKIT_ANNOUNCE_URL` set | the service, a warning at every start | the variable, that it is not read, and how to remove it |
| a client, a connection string or an `instances.yaml` entry using an old default port (console 8480, identity home 8482, Workspace 8471, Runner 8495, Gateway 8815 to 8822) | nobody at run time (nothing listens there any more); the release notes and `docs/suite-single-server-install.md` list the old and the new defaults; the Servers page shows each server's reported address | the old and the new port |
| `server pair`, `instance add --code`, `instance pending`, `instance confirm`, `publisher pair --code`, `bundle init` | the program, which answers each as an unknown command (exit 2) | the program's usual answer for an unknown command |

Example, once it is built: an administrator upgrades a machine whose Gateway was registered as `dbdatagateway` from `%ProgramData%\DbDataKit\bin\<version>` and paired by <!-- retired-name-ok -->
a code. `dbdatakit-console setup single-server` says it removed `dbdatagateway` and registered `DbDataGateway` on the same folder, registered it against the
program folder and removed the copy, and removed the old `instances.yaml` entry and joined the Gateway again; the Gateway's folder step then names any file
the old install's administrator made and says to move the folder aside and run `setup single-server` again.
