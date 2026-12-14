# The host service

The host service, the program `dbdatakit`, runs the suite's services in containers on one Linux machine. It runs outside the containers, holds the
container platform's socket (Docker, or rootful Podman), and starts the console, the Gateway, the Runner and the Workspace from their images. It
watches the containers and starts one again when it stops. No service container gets the platform's socket, so a service can never start, stop or
read another one.

The host service is built from `DbDataHost/` (the program) and `Shared/src/DbDataKit.Host` (the library). The sandbox launcher
([sandbox.md](sandbox.md)) is a separate program and still runs author code for the Runner and the Workspace.

## The release

Each suite release releases the host service as `dbdatakit/v<version>` on GitHub. The release holds:

- `dbdatakit-v<version>-linux-x64.zip`: the program `dbdatakit`, and the relay in `relay/` beside it. The program needs the .NET 10 runtime.
- `images.json`: the images of the same release, each named by its digest ([releases.md](releases.md#the-images-of-a-release)).
- `SHA256SUMS`, which lists both.

The services in `images.json` have the names the settings file uses, so each image is copied from it into `/etc/dbdatakit/host.yaml` as it is:

```
$ cat images.json
{
  "schema": "release-images/1",
  ...
  "images": {
    "console": "ghcr.io/example/dbdatakit-console@sha256:5b1f...",
    "runner": "ghcr.io/example/dbdatakit-runner@sha256:9c1e...",
    ...
```

## Run it

```
dbdatakit serve  [--settings <file>]     # starts the services, then watches them until it is stopped
dbdatakit check  [--settings <file>]     # checks the settings and that the platform answers, then exits
dbdatakit status [--settings <file>]     # prints each service's container, whether it runs and its health
dbdatakit key export <file> [--settings <file>]   # writes the host's master key, sealed under a passphrase
dbdatakit key import <file> [--settings <file>]   # reads a master key another host exported
dbdatakit state grants [<service>] [--settings <file>]     # prints the statements that make each service's login on an external server
dbdatakit state password <service> [--settings <file>]     # stores a login's password, read from standard input, in its service's store
```

Every command reads `/etc/dbdatakit/host.yaml` unless `--settings` names another file. The host service runs as root, since the platform's socket
amounts to root on the machine.

```
$ dbdatakit serve
info: DbDataKit.Host.ServiceHost[0] The host started the runner (ghcr.io/example/dbdatakit-runner@sha256:9c1e…) in the container dbdatakit-runner.
info: DbDataKit.Host.ServiceHost[0] The host started the workspace (ghcr.io/example/dbdatakit-workspace@sha256:41d0…) in the container dbdatakit-workspace.
runner     running, starting
workspace  running, starting

$ dbdatakit status
runner     running, healthy
workspace  running, healthy
```

Under systemd, `serve` tells systemd it is ready once the containers are started, and what it prints goes to the journal. Stopping the host
service (SIGTERM or Ctrl+C) stops its watch and leaves the containers running.

## The settings file

`/etc/dbdatakit/host.yaml` names the services this machine runs and the image of each, pinned by its digest:

```yaml
schema: host/1
platform: /var/run/docker.sock          # rootful Podman: /run/podman/podman.sock
folders: /etc/dbdatakit                 # each service's host folder is folders/<service>
watch_seconds: 5                        # how often the host looks at its containers
services:
  console:
    image: ghcr.io/example/dbdatakit-console@sha256:<digest>
    publish: [7800]                     # ports published on the machine's addresses
  gateway:
    image: ghcr.io/example/dbdatakit-gateway@sha256:<digest>
  runner:
    image: ghcr.io/example/dbdatakit-runner@sha256:<digest>
  workspace:
    image: ghcr.io/example/dbdatakit-workspace@sha256:<digest>
state:                                  # the state database of every service ("The state database" below)
  engine: postgres                      # or mssql
  connection: "Host=db.example.com;Port=5432;Database=dbdatakit"   # or image: postgres@sha256:<digest>, a container the host starts
```

- `schema` is required and must be `host/1`.
- `services` lists the services this machine runs: any of `console`, `gateway`, `runner` and `workspace`. The host starts them in that order.
- `image` is required for each service. An image pulled from a registry is named by its digest (`<name>@sha256:<digest>`). An image built on this
  machine is named by its id (`sha256:<id>`), which `docker image inspect --format '{{.Id}}' dbdatakit-runner:dev` prints. A tag such as
  `dbdatakit-runner:dev` is refused, so the machine always runs the image the file names.
- `publish` lists the container's ports that the machine's addresses publish, at the same number. Each port must be in the service's own block
  ([install.md](install.md#ports)). When the line is missing, the console publishes 7800, the Gateway publishes 7821 (Flight SQL), and the Runner
  and the Workspace publish nothing.
- `platform`, `folders` and `watch_seconds` are optional and have the defaults shown.
- `state` is optional. It names the database every service keeps its state in ([The state database](#the-state-database)). Without it, each
  service's own settings file names its database.
  - `connection` names an external server and the database. The connection names no login and no password; the host refuses a connection that names
    either.
  - `image` in place of `connection` has the host start the database itself, in a PostgreSQL container from that image, pinned like the services'
    images. `engine` is then `postgres`.

A key the host does not take, a tag in place of a digest, or another schema stops the host, naming the file, the line and the key:

```
/etc/dbdatakit/host.yaml: `services.runner.image` (line 9) is 'dbdatakit-runner:dev', which is not pinned; name it by its digest, like
`<image>@sha256:<digest>`, or an image built on this machine by its id (`docker image inspect --format '{{.Id}}' <image>`).
```

The file is edited by the machine's administrator. The host reads it when it starts, so restart the host service after a change.

## The service containers

The host gives each service one container, `dbdatakit-<service>` (for example `dbdatakit-runner`). The host sets every option of the container
itself, and every service gets the same options:

- the account is the image's own `USER`, a numbered account other than root (the console 10101, the Gateway 10102, the Runner 10103, the Workspace
  10104). An image that runs as root, or names its account by name, is not started;
- every capability is dropped, `no-new-privileges` is set, and the container is never privileged;
- the root file system is read-only, with an in-memory `/tmp` of 256 MB;
- three mounts and no others: the service's host folder at `/data`, the service's own volume `dbdatakit-<service>` at `/volume`
  ([install.md](install.md#the-data-folder-and-the-volume) says what each holds), and the host's `relay` folder at `/host/relay`, read-only, which
  holds the program that serves the container's endpoint ([The host API](#the-host-api)). No container gets the platform's socket or another
  service's folder or volume;
- one variable, `DBDATAKIT_HOST_ENDPOINT=unix:/tmp/dbdatakit-host/host.sock`, which tells the service where it asks the host for its key. Every other
  variable comes from the image;
- the host name is the service's name (`runner`), so the console calls the service back at that name;
- the ports `publish` names, and no others;
- the platform's restart policy is off, since the host itself starts a container that stops;
- the image's own environment variables. The Gateway gets one more from the host, the same on every machine:
  `DBDATAKIT_Gateway__Management__Listen=https://0.0.0.0:7822`. The Gateway's image keeps its management API on the container's loopback address,
  where the console cannot call it from its own container. With this variable the Gateway listens on its container's addresses, which the console
  and the Runner reach over their networks. The port is published on the machine only when `publish` names 7822. The settings file holds no
  variables, so an administrator cannot add one.

Each service joins one network for each service it calls or is called by ([architecture.md](architecture.md#who-calls-whom)). On each network the
other service reaches it by its name:

| Network | Services on it |
| --- | --- |
| `dbdatakit-console-gateway` | the console and the Gateway |
| `dbdatakit-console-runner` | the console and the Runner |
| `dbdatakit-console-workspace` | the console and the Workspace |
| `dbdatakit-gateway-runner` | the Gateway and the Runner |

With `state.image`, each service also joins `dbdatakit-state-<service>`, which it shares with the state container alone ([A state container the
host starts](#a-state-container-the-host-starts)).

A network is made only when both of its services run on the machine. The Workspace shares a network with the console alone, so it cannot reach
the Gateway or the Runner by name or by address. A service whose partners all run on other machines gets a network of its own,
`dbdatakit-<service>`, so it still reaches the outside.

Every container, volume and network the host makes carries the label `dbdatakit.host`. A container also carries the service's name
(`dbdatakit.host.service`) and a fingerprint of the settings it was made from (`dbdatakit.host.spec`).

## The host folders

Each service has a folder on the machine, `/etc/dbdatakit/<service>/`, mounted at `/data` in its container. It holds the service's settings file,
which the administrator edits with ordinary tools, the join request and the startup logs.

Before it starts a service, the host checks the folder:

- The folder is missing: the host makes it, owned by the image's account, with mode 0700.
- The folder is a link, belongs to another account, or lets other accounts read it or write in it: the host does not start that service, and says
  why and how to fix it. The other services start.
- The folder that holds it (`/etc/dbdatakit`) belongs to an account other than root, or lets other accounts write in it: the host does not start
  the service, since another account could put another folder in its place.

For example, a Runner folder that every account may write in:

```
fail: DbDataKit.Host.ServiceHost[0] The host does not start the runner: The runner's host folder /etc/dbdatakit/runner has mode 0777, which lets
other accounts write in it; it holds the runner's settings and must be closed to them. Fix: chmod 0700 /etc/dbdatakit/runner
```

`dbdatakit status` then shows `runner     not started: ...` with the same reason. Fix the folder and restart the host service.

## What the host does at its start

When `serve` starts, the host compares what runs on the platform with its settings, service by service:

- A container of the service runs, made from the same settings: the host adopts it and leaves it running. This is the usual case after the host
  service restarts or is upgraded: the services keep running through it.
- A container of the service exists, made from other settings (a new image digest, another port, another set of services): the host removes it and
  makes a new one. The volume stays, with everything the service keeps in it.
- A container of the service exists and has stopped: the host starts it.
- The service has no container: the host pulls its image when the machine does not have it, then makes and starts the container.
- A container the host made belongs to a service the settings no longer list: the host removes the container and keeps its volume.
- A container of the same name exists that the host did not make: the host does not touch it and does not start that service. Remove or rename
  that container.

## Joining the services

The host joins every service it starts to the console that runs on the same machine. Nobody types a `pair` command:

1. The host starts the console first. Before it starts the Gateway, the Runner or the Workspace, it waits until the console's health check passes,
   for up to 3 minutes.
2. The host asks the console whether it lists the service, by running `dbdatakit-console instance list` in the console's container as the console's
   account. The console lists a service at the address it calls it at, such as `https://runner:7840`.
3. When the console does not list the service, the host runs `dbdatakit-console setup invite runner --url https://console:7800 --minutes 15` in the
   console's container. The console makes a single-use join token and answers with the join request that spends it.
4. The host writes the request as `join-request.yaml` into the service's host folder (`/etc/dbdatakit/runner/join-request.yaml`), owned by the
   service's account and readable by it alone, and starts the service.
5. At its start the service joins the console at `https://console:7800`, which is the console's container on their shared network, and deletes the
   request. The console calls the service back at its container's host name and lists it as ready.

```
info: DbDataKit.Host.ServiceHost[0] The host started the console (sha256:5b1f…) in the container dbdatakit-console.
info: DbDataKit.Host.ServiceHost[0] The host wrote the runner's join request into /etc/dbdatakit/runner; the runner joins the console at https://console:7800 at its start.
info: DbDataKit.Host.ServiceHost[0] The host started the runner (sha256:9c1e…) in the container dbdatakit-runner.

$ docker exec dbdatakit-console dbdatakit-console instance list
runner  https://runner:7840  dbdatakit-runner 0.9.0  ready
```

The console's audit records each token the host has the console make as `server.invite`, made by `dbdatakit-console (command line)`.

What the host does before each start of a service, including a start after a crash:

- The console lists the service: nothing. A service that has joined keeps its join through restarts and upgrades.
- A join request the host wrote less than 15 minutes ago is still in the service's host folder: the host leaves it for the service to take.
- A join request is older than 15 minutes: its token has ended, so the host has the console make a new one and replaces the request.
- The console does not run on this machine: the host does not join the service. Join it with the `pair` command the console prints
  ([install.md](install.md#pairing)).
- The console has not passed its health check within the 3 minutes, or its command fails: the host starts the service without a request and logs
  why. Every `watch_seconds` it tries again; once the console makes the request, the host starts the service again so it joins.

A join that the console refuses stops the service at its join step, and the service's startup-failure file in its host folder says what the console
answered. The host starts the service again with its usual wait, and replaces the request once its token has ended.

## The state database

The `state:` section of the host's settings names one SQL Server or PostgreSQL database for every service of the machine. Each service connects
to it with a login of its own and keeps its tables in schemas of its own ([state-logins.md](state-logins.md)). The database is one of two kinds:

- A PostgreSQL container the host starts (`state.image`). The host makes each service's login and its password. Nobody types a password. Choose it
  for a machine that keeps the suite's state on the machine itself.
- An external SQL Server or PostgreSQL server (`state.connection`). The administrator makes each service's login and gives its password once to the
  host. Choose it to keep the state on a server that has its own backups and monitoring.

Each login is named after its service: `dbdatakit_console`, `dbdatakit_gateway_main`, `dbdatakit_runner_main` and `dbdatakit_workspace_main`.

What a service does at its first start in a container the host started:

1. Nothing names its state engine or connection: no `state:` section in its settings file and no `DBDATAKIT_STATE_*` variable.
2. The service asks the host for the state database through its endpoint ([The host API](#the-host-api)). The host answers with the engine and the
   connection from its settings.
3. The service adds its own login and a reference to the login's password, and writes the `state:` section of its settings file in its host
   folder. The section is the one `state init --topology install` writes: the namespaces and the registry start with the login's name.
4. The service waits, for up to 3 minutes, until its own secret store holds the login's password, `dbdatakit:server:state:host`. Then it opens its
   state with that login.

For example, with an external PostgreSQL server, the Runner writes this into `/etc/dbdatakit/runner/server.yaml`:

```yaml
state:
  engine: postgres
  connection: "Host=db.example.com;Port=5432;Database=dbdatakit;Username=dbdatakit_runner_main;Password=secret:dbdatakit:server:state:host"
  namespaces:
    default: { schema: "dbdatakit_runner_main_{module}" }
  registry: { schema: "dbdatakit_runner_main_registry" }
```

At its next start the service reads this section and does not ask the host again. A change to the host's `state:` section does not move a service that
has already written its own; `state move` moves it.

The password is never in the host's settings, in a service's settings file, in a variable or in a command's arguments. A connection with a password in
the host's settings stops the host before it starts anything:

```
/etc/dbdatakit/host.yaml: `state.connection` (line 12) has a password in it (password=...), and a password is never written in the host's
settings. Remove it: each service reads its login's password from its own secret store, as the secret dbdatakit:server:state:host.
```

When the password is not stored within the 3 minutes, the service stops at its state step, and its startup-failure file names the secret it could
not read. The host starts it again with its usual wait.

### A state container the host starts

```yaml
state:
  engine: postgres
  image: postgres@sha256:<digest>
```

The host starts the container `dbdatakit-state` before the services and keeps it running as it keeps the services:

- Its database's files are in the volume `dbdatakit-state`, mounted at the image's own volume (`/var/lib/postgresql/data` for PostgreSQL 17). A new
  image keeps the volume, as a service's new image does.
- It runs as the image's account `postgres`, with the same fixed options as a service: every capability dropped, a read-only root and no port
  published on the machine.
- Each service shares a network with it alone, `dbdatakit-state-<service>`, and reaches it there as `state`. The services are given the connection
  `Host=state;Port=5432;Database=dbdatakit`. The traffic stays on these networks and is not encrypted.
- At its first start the container makes the database's files with no password for any account. The superuser `postgres` signs in only over the
  container's own socket, as the container's account. Every other login signs in over the network with its password.

Once the database answers, the host makes the database `dbdatakit`. Then, after it starts each service, it makes sure of the service's login:

1. The login is in the database and the service's store holds `dbdatakit:server:state:host`: nothing changes.
2. Either one is missing: the host makes a new password of 32 random bytes. It sets it on the login, making the login when it is new and letting it
   create its schemas in `dbdatakit`. Then it stores the password in the service's store by running the service's `secret set
   dbdatakit:server:state:host --stdin` in its container, with the password on standard input.

The host keeps no copy of a password. The login is given the password as its SCRAM verifier, so the password itself never reaches the database or
its log. A service whose volume was replaced gets a new password the same way at its next start.

```
info: DbDataKit.Host.ServiceHost[0] The host started the state database (postgres@sha256:2a3f…) in the container dbdatakit-state.
info: DbDataKit.Host.ServiceHost[0] The host started the runner (sha256:9c1e…) in the container dbdatakit-runner.
info: DbDataKit.Host.ServiceHost[0] The host made the runner's login dbdatakit_runner_main in the state database and stored its password in the runner's own store.
```

When a step fails, for example because the service's store cannot open its key yet, the host writes why and tries again every `watch_seconds`.
`dbdatakit status` lists the state container on a line of its own:

```
$ dbdatakit status
console    running, healthy
runner     running, healthy
state      running
```

### An external server

Before the services start, the administrator makes the database on the server. `dbdatakit state grants` prints, for each service the host runs, the
statements that make its login and let it create its schemas in that database:

```
$ sudo dbdatakit state grants runner
-- run as an administrator of the server in /etc/dbdatakit/host.yaml; the database dbdatakit must be there
-- the runner's login dbdatakit_runner_main: make it with a password of its own, then store that password with `dbdatakit state password runner`
CREATE ROLE dbdatakit_runner_main LOGIN;
\password dbdatakit_runner_main
GRANT CREATE ON DATABASE dbdatakit TO dbdatakit_runner_main;
```

Run them with `psql` as an administrator: `\password` asks for the login's password without echoing it. For SQL Server the statements are
`CREATE LOGIN`, `CREATE USER` and `GRANT CREATE SCHEMA, CREATE TABLE`, with a place for the password in `CREATE LOGIN`. Each login owns the schemas
it creates, and no login is granted another's.

Then start the host service. Each service writes its `state:` section and waits for its password. Give each password once to the host, on standard
input:

```
$ sudo dbdatakit state password runner < runner-password.txt
Stored the password of the runner's login dbdatakit_runner_main in the runner's own store, as dbdatakit:server:state:host.
```

The host stores it by running the Runner's `secret set dbdatakit:server:state:host --stdin` in the Runner's container. The service's container must be
running: the command refuses a container that has stopped. With `state.image`, both commands refuse to run, since the host makes the logins and their
passwords itself.

## Watching the containers

Every `watch_seconds`, the host looks at each container:

- It runs: nothing is done.
- It has stopped: the host starts it again at once. When it stops again soon after, the host waits before the next start, 5 seconds, then 10, 20 and
  on, doubling up to 5 minutes, so a service that fails at its start does not run in a tight loop. A container that has run for 5 minutes counts as
  well again.
- It is gone (someone removed it): the host makes it again from the settings.

Each start, stop and replacement is written to the host's output, which goes to the journal when systemd runs the host service. The image's own
health check reports whether the service answers; `dbdatakit status` shows its last result (`starting`, `healthy` or `unhealthy`). The host
restarts a container that stops. A container that keeps running while its health check fails is reported and keeps running.

## The host API

Each service container reaches the host through an endpoint of its own: the Unix socket `/tmp/dbdatakit-host/host.sock` inside the container. The
host serves it this way:

1. Once the container runs, the host starts a relay process in it with Docker's exec: `dotnet /host/relay/dbdatakit-relay.dll
   /tmp/dbdatakit-host/host.sock`, as the container's own account. The relay comes from the host's `relay` folder, which the release puts beside the
   `dbdatakit` program, so the relay and the host are always of the same release.
2. The relay listens on the socket and tells the host it is ready. It carries every connection made to the socket over its standard input and output,
   in the frames of the relay's framing ([sandbox.md](sandbox.md#the-relays-framing)).
3. The host answers each connection as the service whose container the relay runs in. What a request says about its caller is never believed, so a
   container can only ever ask for its own things.

The relay ends with its container, or when the host service stops. The host starts it again when it next finds the container running without one,
so a service that restarts gets its endpoint back within `watch_seconds`. The relay needs `dotnet` in the image, which every service image has. When
the relay does not listen within 30 seconds, the host writes what the relay wrote:

```
fail: DbDataKit.Host.HostEndpoints[0] The host does not serve the runner's endpoint: the relay in the runner's container did not listen within 30
seconds; the image needs dotnet to run it. The relay wrote: ...
```

The host's side of the endpoint never touches the container's files: the socket is on the container's in-memory `/tmp`, and the host reaches it only
through the relay's standard streams.

A request is one line of JSON, and the host answers each with one line of JSON on the same connection, which stays open for the next request. A line
is at most 64 KB. The call `key` asks for the service's key:

```
{"api":1,"call":"key"}                         -> {"key":"q2Vb...="}
{"api":1,"call":"key","service":"runner"}      -> from the Gateway's container: {"error":"the endpoint of the gateway's container gives the
                                                  gateway's key only, never the runner's"}
{"api":2,"call":"key"}                         -> {"error":"this host speaks version 1 of the host API, and the request names 2"}
```

A request for another service's key is refused and written to the host's output as a warning.

The call `state` asks for the state database the host's settings name ([The state database](#the-state-database)). The answer is `null` when they
name none:

```
{"api":1,"call":"state"}   -> {"state":{"engine":"postgres","connection":"Host=db.example.com;Port=5432;Database=dbdatakit"}}
```

## The key of each service

The host keeps one master key. Each service's key is derived from it (HKDF-SHA256 of the master key and the service's name), so it is the same at
every start, and one service's key tells nothing about another's.

The master key is a file only root can read, in the folder `/etc/dbdatakit/host-keys` (mode 0700). The host makes it at its first start. A folder or
file that other accounts can read stops the start, naming the file.

A service asks for its key through its endpoint and keeps it in memory only. Its secret store's keys (the key ring in `/volume/secrets/keys`) are
wrapped with that key, so the key ring opens only in that service's container on a host that holds the same master key. The key is never written to a
file or a variable in the container. A key ring copied into another service's container does not open there, and that service fails to read it
with:

```
The key file was wrapped with another key than the one the host service gives this container: it comes from another
service's volume, or from a host with another master key. Import that host's master key (`dbdatakit key import`) or restore the store's keys from
their backup.
```

A service started outside a host container (from a terminal, or as a Windows service of its own) keeps its key ring as before: under DPAPI on Windows,
and in a file only its account can read elsewhere. A key ring made one way does not open the other way, and the error names both kinds.

### Moving the master key to another machine

The services' volumes are of no use on a new machine without the master key they were made under. Export it, keep the file and its passphrase apart,
and import it on the machine that takes this host's place before its services start:

```
$ sudo dbdatakit key export /root/dbdatakit-master.yaml < passphrase.txt
The host's master key is in /root/dbdatakit-master.yaml, sealed under the passphrase. ...

# on the new machine
$ sudo dbdatakit key import /root/dbdatakit-master.yaml < passphrase.txt
The host derives the services' keys from the master key 3f9c0a12be47 of /root/dbdatakit-master.yaml from its next start. Restart the host service.
```

The passphrase is the first line of standard input, and is at least 12 characters. The file is the secret store's key backup
(`secret-key` in [formats.json](formats.json)): the key sealed with AES-256-GCM under a key derived from the passphrase, and nothing about the machine. An
import makes the imported key the one the services' keys come from; the master key the host had stays in its folder, so importing its own export
undoes the import.

## Planned changes

- **Planned:** the host makes each service's login on an external server through an administrator's login it is given once.
- **Planned:** a SQL Server container the host starts as the state database.
- **Planned:** `install.sh` installs the host service as the systemd unit `dbdatakit` from its release, with the images pinned by digest.
- **Planned:** the host service runs on Windows, on wslc. There the containers end when the host's session ends, so the host starts them again at
  its start instead of adopting them. The host keeps its master key under DPAPI for the machine, and starts each container's relay with wslc's process
  calls.
- **Planned:** upgrades by image with a way back, the host's event-log entries, and its configuration, backup and log commands.
- **Planned:** the host service runs sandboxed runs for the Runner and the Workspace, in place of the sandbox launcher.
