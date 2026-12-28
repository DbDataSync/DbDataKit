# The sandbox launcher

The sandbox launcher, `dbdatakit-sandbox`, runs author code in containers on a Linux machine. On Windows the suite runs in the VM keeper's VM,
which is a Linux machine to the launcher (`docs/vm-keeper.md`). The Runner and the Workspace ask it for each run.
It starts a fresh container for the run and removes the container when the run ends. The container has no network, sees only the run's own folder
and the folders the request names, runs as an unprivileged account with no capabilities, and is held to memory, CPU, process and time limits.

The launcher is the only program that talks to the container platform (Docker, or rootful Podman). Access to that platform's socket amounts to
root on the machine, so the launcher runs as root, checks every request before it calls the platform, and writes every option of the container
itself. A caller can only fill in the fields listed under "A request".

## Install it

Where the host service runs the Runner and the Workspace in containers, the host starts their runs itself and no launcher is installed
([host-service.md](host-service.md#sandboxed-runs)). The launcher is for a Runner or a Workspace run as a process on a Linux machine. It ships with
both, in the folder `sandbox/` beside each program, and its own `install` command sets it up as a service of its own, run as root, for the account
the Runner or the Workspace runs as:

```
sudo dotnet /opt/dbdatakit-runner/sandbox/dbdatakit-sandbox.dll install --serve ana   # Docker (or Podman) already installed
sudo systemctl enable --now dbdatakit-sandbox
```

To run on gVisor ("gVisor" below), install it first and name its runtime:

```
sudo bash /opt/dbdatakit-runner/sandbox/install-gvisor.sh
sudo dotnet /opt/dbdatakit-runner/sandbox/dbdatakit-sandbox.dll install --serve ana --runtime runsc
```

What `install` does:

- It copies the program to `/opt/dbdatakit-sandbox`, adds the account to the settings file `/etc/dbdatakit-sandbox/sandbox.yaml` (and makes the
  file when it is missing), writes the release's runtimes into it, makes the launcher's folder `/var/lib/dbdatakit-sandbox` and writes the unit
  `/etc/systemd/system/dbdatakit-sandbox.service`.
- It never installs a container platform itself, since one changes the machine for every other program on it. Without Docker or Podman, what the
  Runner and the Workspace do with author code is under "When no sandbox answers".
- Use Docker or Podman run as root. Rootless Podman on cgroup v1 ignores a run's memory, CPU and process limits.

Running `install` for the Runner's account and then the Workspace's gives one launcher that serves both accounts. A later release runs the same
command again: it replaces the program in `/opt/dbdatakit-sandbox` and the release's runtime images, and keeps every other line of the settings
file.

When the launcher starts, it removes the run folders and containers an earlier launcher left behind, then starts a probe container on its
container runtime. The containers it removes are its own: each container it starts carries the label `dbdatakit.sandbox.launcher` with
the launcher's runs folder (`/var/lib/dbdatakit-sandbox/runs`), so a second launcher on the same Docker, such as a developer's test run, leaves
the runs of the first alone. A probe that fails stops the start, and `journalctl -u dbdatakit-sandbox` shows why, for example:

```
The sandbox launcher's probe run on the container runtime 'runsc' with the image mcr.microsoft.com/dotnet/runtime:10.0@sha256:0a0e… failed
(exit 2): … Check that the runtime is registered with the container platform and works on this machine.
```

`dbdatakit-sandbox check` runs the same probe and exits, without serving.

## The settings file

`/etc/dbdatakit-sandbox/sandbox.yaml` holds every setting of the launcher. Every key is optional except `runtimes`, and the launcher refuses
to start on a key it does not take, naming the file, the line and the key.

```yaml
root: /var/lib/dbdatakit-sandbox             # runs/ and shared/ live under it
socket: /var/lib/dbdatakit-sandbox/sandbox.sock
socket_group: dbdatakit                      # the group that may open the socket (mode 0660)
platform: /var/run/docker.sock               # rootful Podman: /run/podman/podman.sock
runtime: runc                                # runsc for gVisor
runtimes:                                    # what a request's runtime names, each image pinned by digest
  dotnet: mcr.microsoft.com/dotnet/runtime:10.0@sha256:0a0e20d12b84b081fb737fddb92d8d205edce9ac2dc62796d2aab30f03804498
serve: [dbdatakit-runner, dbdatakit-workspace]  # the accounts (names or uids) the launcher answers
sandbox_uid: 65534                           # the account runs have inside their containers
limits:                                      # the ceilings of a request, and the launcher's own limits
  memory_mb: 2048
  cpus: 2
  processes: 512                             # the container's process limit, gVisor's allowance included
  gvisor_processes: 256                      # added to a run's process limit under runsc
  timeout_seconds: 3600                      # one hour, the Runner's default time limit of a task
  variables: 64
  variable_bytes: 65536
  output_bytes: 1048576                      # kept of each output stream; the rest is cut and the result says so
  request_bytes: 1048576
  tmp_mb: 64                                 # the in-memory /tmp of each run
```

The values above are the defaults. The release's own runtimes are written in by the install. A release of the suite names its own runtime image
under `dotnet`: `ghcr.io/<owner>/dbdatakit-runtime@sha256:<digest>`, built from `dist/images/Dockerfile.runtime` and pushed by the same release
([releases.md](releases.md#the-images-of-a-release)). A launcher built from the repository names the .NET runtime image shown above. An
administrator can add a runtime of their own: a request can then name it, and the install keeps it.

## Who may call it

The launcher answers on a Unix socket. It serves a caller only when the caller's account is listed under `serve`. It reads that account from the
socket itself (the peer credentials), so a caller cannot claim another account, and the socket file's group is only the first gate.

A Runner or a Workspace in a container reaches the launcher through its socket and folder mounted into the container, for example the host's
`/var/lib/dbdatakit-sandbox` at `/sandbox`. Its `server.yaml` then names where they are mounted (see "The service's settings"). The account the
launcher sees is the container's account as the host sees it.

## A request

A caller sends one JSON request per run:

```json
{"run": "orders-42", "runtime": "dotnet", "command": ["dotnet", "job.dll"], "readOnly": ["packages/orders/1.4.0"],
 "variables": {"ORDER": "42"}, "memoryMb": 256, "cpus": 1, "processes": 64, "timeoutSeconds": 30}
```

- `run`: the caller's name of the run, 1 to 64 lower-case letters, digits and hyphens. It is a label for the logs and the container's labels.
- `runtime`: a name under `runtimes` in the settings file. A request never names an image.
- `command`: the program and its arguments. The run's folder is the working folder.
- `readOnly`: folders under the launcher's `shared` folder. Each is bound read-only at `/input/<path>`.
- `variables`: the run's environment, name to value. Names are letters, digits and underscores, not starting with a digit.
- `memoryMb`, `cpus`, `processes`, `timeoutSeconds`: the run's limits, each at most its ceiling under `limits`.
- `relay`: on Windows only, the name of a Unix socket the caller listens on in the run's folder, such as `runner.sock`: 1 to 64 lower-case
  letters, digits, `.`, `-` and `_`. The launcher carries the run's connections to it ("The run's one channel on Windows"). A launcher on
  Linux refuses the field, since a run there reaches a socket in its folder at `/work/<name>` itself.

The launcher refuses a request before it calls the container platform when it holds:

- a field outside the list, such as `network`, `privileged`, `image`, `binds`, `capAdd`, `user`, `env` or `securityOpt`;
- a field given twice, or a variable given twice;
- a folder that is absolute, holds `..`, `:` or `,`, goes through a link, or does not exist;
- a limit over its ceiling.

The refusal names the field or the folder: `The launcher does not take the field 'privileged'; a request may name only run, runtime, …`.

A caller can ask for the ceilings before it sends a request: it sends `{"limits":true}` instead, and the launcher answers with the ceilings of the
settings file and closes the connection, for example
`{"limits":{"memoryMb":2048,"cpus":2,"processes":512,"timeoutSeconds":3600,"machine":"runner-01"}}`. Under gVisor, `processes` is what a request
may ask for, with `gvisor_processes` already taken off. `machine` is the name of the machine the launcher runs on, which a caller in a container
cannot learn by itself; it names it in its messages. The Workspace asks before each app build and lowers a time limit that is over the ceiling.
The Runner asks before each sandboxed task and refuses a task whose time limit is over the ceiling, naming the task, the launcher, the machine and
the setting to raise ([integrations.md](integrations.md#how-a-package-runs)).

## A run and its folder

A run is open for as long as the caller's connection to the launcher is open:

```csharp
await using var run = await sandbox.CreateRunAsync(request, cancel);
File.WriteAllText(Path.Combine(run.Folder, "input.json"), input);    // the inputs, before the start
var result = await run.StartAsync(cancel);                            // exit code, output, timed out
var output = File.ReadAllText(Path.Combine(run.Folder, "out.json"));  // the outputs, before the run is closed
```

1. When it accepts the request, the launcher makes the run's folder `runs/<id>` under its root, with an id of its own. The folder belongs to the
   caller's group with mode 2770, so the caller and the sandbox account reach it, and every other account is kept out. The run shares the
   caller's group but sees no other file of that group inside its container, and no account or group is made for each caller. Example: Ben's
   run writes `out.json`; the Runner's account reads it through its group; the Workspace's account, in another group, cannot.
2. The caller writes the run's inputs into the folder, then starts the run. A run starts once.
3. The launcher starts the container and binds the folder at `/work`. The process runs as the sandbox account with the caller's group. When the run
   ends, or is killed at its time limit, the launcher removes the container and answers with the exit code and the output.
4. The caller reads the outputs in the folder and closes the run.

When the connection closes, the launcher stops the container if it still runs and deletes the folder. The connection closes when the caller
disposes the run, and also when the caller's process dies, so a crashed caller leaves nothing behind. No request deletes a folder by name.

`runs` itself has mode 0711. A caller can reach the folder whose id the launcher gave it, and it cannot list `runs` or create anything in it.

## Sharing files with runs

Runs read packages and other files from the launcher's `shared` folder, which callers cannot write. Example: the Workspace shares the Bun
program its app builds run under `apps/bun/<sha256 of the program>`, and each package store under `apps/package-store/<digest of store.json>`.
A caller shares a folder in three steps:

```csharp
await using var share = await sandbox.CreateShareAsync("packages/orders/1.4.0", cancel);
File.Copy(packageFile, Path.Combine(share.Folder, "job.dll"));          // fill the staging folder
await share.SealAsync(cancel);                                          // the launcher copies it to shared/packages/orders/1.4.0
```

When the caller seals the share, the launcher first makes the staging folder and everything in it its own, so the caller can no longer change it.
It then refuses the share if the folder holds a link or anything that is not a file or a folder. Otherwise it copies the files into
`shared/<path>`, folders with mode 0755 and files with mode 0644 (0755 when they were executable). A shared folder does not change afterwards: a
second share of the same path is refused, so every run of a version reads the same files. Example: the Runner shares a package version once
under `runner/packages/<hash of its files>`, and each run of that version reads it.

The launcher records which account shared each folder, in its `owners` folder beside `shared`. That account removes the folder when it no longer
needs it, with the request `{"unshare":"<path>"}`; the Runner does so for a package version no channel serves any more
([integrations.md](integrations.md#how-a-package-runs)). The launcher answers:

- `{"unshare":"removed","message":...}`: the folder is gone, and a later run that names it is refused as for a folder never shared.
- `{"unshare":"in_use","message":...}`: an open run reads the folder (or a folder under it), so nothing is removed; the caller asks again after
  the run ends.
- `{"unshare":"not_shared","message":...}`: nothing is shared under the path.
- A refusal when another account shared the folder, or when the launcher has no record of who shared it. A folder put in `shared` by hand has no
  record, and an administrator removes it by hand, under `/var/lib/dbdatakit-sandbox/shared`.

## The container

The image is the one the request's runtime names in the settings file. The release's runtime `dotnet` (`mcr.microsoft.com/dotnet/runtime:10.0`,
pinned by digest) also runs the Workspace's app builds: the image has no Bun, and the Workspace shares the Bun that `bun.pin` names into the run
([apps.md](apps.md#where-the-bun-that-builds-an-app-comes-from) says where that program comes from and how a build record names it).


The launcher starts every container with:

- no network: the container has only a loopback interface;
- a read-only root and an in-memory `/tmp` of `tmp_mb`;
- no capabilities, `no-new-privileges` (and `label=disable` under gVisor, [below](#selinux-and-gvisor)) and the container platform's default seccomp profile;
- the account `sandbox_uid` with the caller's group;
- a small init as its first process, which reaps the processes a run leaves behind;
- the request's limits on memory (swap included), CPUs and processes;
- the run's folder at `/work` and each `readOnly` folder at `/input/<path>`;
- the container runtime `runtime`.

Each run gets a fresh container. Starting one through the launcher takes about 140 ms on a 4-core machine.

## gVisor

With `runtime: runsc`, each container runs on gVisor's own kernel, so a bug in the host's kernel is harder to reach from a run.
`sandbox/install-gvisor.sh` installs gVisor's release named in `sandbox/gvisor.pin` to
`/opt/dbdatakit-sandbox/gvisor-<release>` after checking its sha512, and registers it with Docker as the runtime `runsc`. The registration
uses the ptrace platform and turns gVisor's own network off. Where Docker drives cgroups through systemd, it also tells gVisor so. Docker restarts
at the end, which stops the containers it runs. Podman is not registered by the script.

The registration also passes `--host-uds=open`, so a run under gVisor can reach the Runner. The Runner listens on `runner.sock` in the run's
folder, and a task connects to it at `/work/runner.sock`. gVisor refuses that connection by default, because the socket belongs to the host. With
`--host-uds=open`:

- A process in the container can connect to a Unix socket file that the container's mounts show it. A run's mounts are its own folder and the
  read-only `/input` folders, so the only socket it can reach is the one the Runner made in the run's folder.
- A process in the container cannot create a socket that the host can see. Its own sockets in `/tmp` stay inside gVisor.
- A socket of the host outside the run's mounts stays out of reach, Docker's own socket included, since the container cannot see the file.

A runtime `runsc` registered without the flag starts runs, but a task the Runner runs fails when it connects to the Runner. Its run's log says
`The runner at unix:/work/runner.sock could not be reached: ... Connection refused`, and the run ends Failed. Run `install-gvisor.sh` again to
register the runtime with the flag.

The registration's options are the line `runtime_args` of `gvisor.pin`, the one list the script and the keeper's VM both use.

`install-gvisor.sh --archives <folder>` keeps the checked archive in the folder and registers nothing. CI caches the archive this way and points
`DBDATAKIT_GVISOR_RELEASE_BASE` at it.

The VM keeper (`DbDataKit.VmKeeper`, on Linux and on Windows) is built with the same pin. It installs gVisor in its VM from gVisor's own archive, which it checks against the
pin's sha512, and keeps the files the pin's `file.<path>` lines name, each checked against its line ([vm-keeper.md](vm-keeper.md#gvisor)).

Ubuntu's own `runsc` package is not used. The one in Ubuntu 26.04 (20240729) stops at random when a container starts.

A run under gVisor starts about 150 ms later than under runc.

Under gVisor, the container's process limit also counts gVisor's own processes and threads. The launcher adds `gvisor_processes` to the limit a
run asks for, so a run's limit means the same under runc and gVisor. The ceiling `processes` applies to the total: with the defaults, a run may ask
for at most 256 processes under gVisor.

### SELinux and gVisor

On a machine that enforces SELinux, the platform gives each container an SELinux label, and `runsc` refuses to start a container that has one:
the start fails with `OCI runtime create failed: ... SELinux is not supported: system_u:system_r:container_t:...`. Under `runsc` the launcher, and
the host for its own runs in the keeper's VM (Fedora CoreOS), therefore start each container with `label=disable` beside `no-new-privileges`.
gVisor's own kernel, with its seccomp filter on the host's kernel, is the wall between the run and the machine there, not SELinux's label. Under
`runc` the label stays. Where SELinux is off, the platform ignores the option.

## The service's settings

The Runner and the Workspace read the section `sandbox:` of their `server.yaml` when they start:

```yaml
sandbox:
  missing: refuse                              # or allow
  socket: /var/lib/dbdatakit-sandbox/sandbox.sock
  root: /var/lib/dbdatakit-sandbox             # the launcher's folder, where this service sees it
```

A service on the host leaves out `socket` and `root`. A service in a container names where they are mounted. A value the section does not take
stops the start, naming the file:

```
/var/lib/dbdatakit/runner/server.yaml: 'sandbox.missing: yes' is not a value of the setting; it takes 'refuse' or 'allow'.
```

A service in a container that the host service started has `DBDATAKIT_HOST_ENDPOINT` set. It asks the host for its runs
([host-service.md](host-service.md#sandboxed-runs)) and does not read `socket` and `root`. `missing` decides what it does when the host has no image
for runs.

## When no sandbox answers

`sandbox.missing` says what a service does with author code when the launcher, or its container platform, does not answer:

- `refuse`, or no line at all: the run fails, and its message names the setting. Example: "This Runner has no container platform for its
  sandbox (neither Docker nor Podman answers). To run author code without a sandbox, set `sandbox.missing: allow`."
- `allow`: the work runs as author code ran before the sandbox, and the run is labelled Unsandboxed (allowed).

An upgraded service has no such line, so it refuses until an administrator sets `allow`.

## Windows (wslc)

On Windows the suite runs in the VM keeper's VM, where the launcher works as on Linux (`docs/vm-keeper.md`). Run production there or on Linux.

The launcher can also run author code on Windows 11 and Windows Server 2025 itself, in wslc, WSL's containers. The suite's install on Windows does
not use it until Microsoft releases a stable version of wslc ("When a session does not end" says what fails today). This section describes that
launcher for development and tests.

The launcher runs as the Windows service `DbDataSandbox` under its virtual account `NT SERVICE\DbDataSandbox`. Windows creates and manages that
account, so the install creates no account and keeps no password. The launcher answers the same requests as on Linux on the named pipe
`\\.\pipe\dbdatakit-sandbox`, and checks them the same way.

### Install it

The launcher is set up by hand, as an administrator, once wslc is installed (`wsl --install --no-distribution`, then a restart), from the
`sandbox` folder of a build of the Runner or the Workspace:

```
dotnet "C:\Program Files\dbdatakit-runner\sandbox\dbdatakit-sandbox.dll" install --serve "NT SERVICE\DbDataRunner"
sc.exe start DbDataSandbox
```

What the install does:

- It copies the program to `%ProgramFiles%\DbDataKit\sandbox` (`--to` names another folder).
- It writes `%ProgramData%\DbDataKit\sandbox\sandbox.yaml`, or adds the account to the file that is there.
- It gives the folder `%ProgramData%\DbDataKit\sandbox` to SYSTEM, the Administrators and the service's account alone.
- It registers the service `DbDataSandbox`, and the source `dbdatakit-sandbox` in the Application event log, where the service writes what it
  would print. It does not start the service.

The install changes no machine-wide wslc setting. "Hardening a machine used only by the suite" lists the two an administrator may set.

### The settings on Windows

The settings file takes the keys of the Linux file, with these differences:

```yaml
root: C:\ProgramData\DbDataKit\sandbox            # runs\, shared\, session\ and images\ live under it
runtimes:
  dotnet: ghcr.io/<owner>/dbdatakit-runtime@sha256:<digest>
serve: ['NT SERVICE\DbDataRunner', 'NT SERVICE\DbDataWorkspace']   # Windows account names, or SIDs
pipe: dbdatakit-sandbox
session:                  # the one wslc session every run's container starts in
  name: dbdatakit-sandbox
  storage: C:\ProgramData\DbDataKit\sandbox\session
  memory_mb: 4096
  cpus: 2
relay:                    # the relay that carries a run's connections to its caller
  program: C:\Program Files\DbDataKit\sandbox\relay   # the folder of dbdatakit-sandbox-relay.dll
  start_seconds: 30       # how long a run's relay may take to listen
limits:
  timeout_seconds: 3600
```

The values above, apart from `runtimes` and `serve`, are the defaults. The default of `relay.program` is the folder `relay` beside the
launcher's own program, where the install puts the relay. `socket`, `socket_group`, `platform`, `runtime` and `sandbox_uid` are not
used on Windows.

A Runner or a Workspace on Windows reaches the launcher at `\\.\pipe\dbdatakit-sandbox` and `%ProgramData%\DbDataKit\sandbox` unless its
`server.yaml` names others:

```yaml
sandbox:
  socket: \\.\pipe\dbdatakit-sandbox
  root: C:\ProgramData\DbDataKit\sandbox
```

### Who may call it

The pipe's access list lets in only the accounts under `serve` and the launcher's own account, and refuses every connection from another
machine. The launcher then reads each caller's account from its connection and refuses an account that is not listed, naming it:
`The launcher does not serve the account S-1-5-21-…-1001; it serves S-1-5-80-….`

A run's folder belongs to the launcher's account, SYSTEM and the Administrators, and the caller's account may change what is in it. No other
account reaches it. The accounts under `serve` may read the `shared` folder, as every account may on Linux, so a caller can check a folder it
shared against the files it made it from. Only the launcher writes there.

### The session and its containers

A wslc session is a small virtual machine, and starting one takes seconds. The launcher starts one session when it starts and keeps it
running. Each run gets a fresh container in it, removed when the run ends.

The launcher starts every container with:

- no network: the container has only a loopback interface;
- every capability dropped. The launcher never asks for a privileged container or an added capability;
- the run's folder at `/work` and each `readOnly` folder at `/input/<path>`, and no other Windows folder;
- the request's command and variables, with `/work` as the working folder, and the proxy variables empty, so a run does not see the machine's
  proxy settings.

wslc cannot set a container's account, read-only root, or memory, CPU or process limit. So on Windows:

- A run has its image's account. The launcher refuses an image that runs as root, or that sets an entry point (the request's command would only be
  its arguments): `The image … runs as root (its USER is ''). On wslc a run has its image's account, …`. Our runtime image
  (`dist/images/Dockerfile.runtime`) is the Linux runtime image with the unprivileged account 65534 as its `USER`, `tar`, no file with a
  set-user-id or set-group-id bit, and none of the services' programs. `docker build -f dist/images/Dockerfile.runtime -t dbdatakit-runtime:dev
  dist/images` builds it.
- The session's `memory_mb` and `cpus` are what all the runs in it share. Size the session for the runs you expect at once.
- The launcher stops a run at its time limit itself.

What stays different from Linux: the container's root can be written (each run's container is new, so nothing it writes outlives the run);
wslc does not set `no-new-privileges`, which matters little with every capability dropped and an image with no set-user-id program of its own; a
process a run leaves behind is not reaped until the container ends.

The image of a runtime comes from its registry the first time a run needs it. A machine that cannot reach the registry can be given the image as a
file instead: save it (`wslc save -o dotnet.tar <image>`) and put it in `images\<runtime>.tar` under the launcher's folder. The launcher loads it
into its session when it starts.

When the launcher starts, it removes the containers and run folders an earlier launcher left behind, then runs a probe container. A probe that
fails stops the start; the Application event log says why, under the source `dbdatakit-sandbox`.

#### When a session does not end

When the launcher stops, it ends its session in one fixed order, straight through on one thread, and waits for each call to return: the event
handlers on the runs' containers are removed, the relays' channels stop writing and their streams close, each container is stopped with `SIGTERM` and
five seconds and deleted, then the session is ended (`Terminate`) and released. Each step logs its time and, when it fails, wslc's error with its
HRESULT and message. No call is given up on: a call that has not returned is not abandoned, because the session it would leave behind keeps its disk
open until Windows restarts, and wslc's error after a long wait says why. The launcher's stop therefore lasts as long as the end of the session.

In the lab (Windows Server 2025 under KVM, wslc 3.1.0) the end of a session did not return in these cases, and neither stop order, a guest `sync`,
nor a wait of 2 minutes before it changed that (counts in [host-service.md](host-service.md#the-order-of-a-clean-stop)):

- after wslc loaded an image, the end did not return in 2 of 3 attempts (5 of 5 earlier), and one attempt did not return in 900 seconds;
- after 50 concurrent downloads through a published port, the end did not return in 3 of 7 attempts with wslc's own command line, and the next
  session of our own service could not start in 7 of 7.

The session's VM then stays, its storage folder stays in use, and WSLService cannot stop. Only a restart of Windows has been seen to end it. The next
launcher cannot start a session in that storage folder (`0x80070020 The process cannot access the file because it is being used by another process`,
or `0x800700B7` for the session's name) until Windows restarts. Restart Windows, then start the service.

On GitHub's `windows-2025` runners, which are themselves VMs, a probe of ending sessions did not see the hang: in 114 sessions started and ended one
after another, every end returned.

| What ran in the session before its end | Sessions | Ended | Did not end | Time to end |
| --- | --- | --- | --- | --- |
| nothing | 15 | 15 | 0 | 0.3 s |
| a running container | 15 | 15 | 0 | 10.3 s |
| a container stopped first | 15 | 15 | 0 | 0.3 s |
| a privileged container that powered the guest off | 15 | 15 | 0 | 10.4 s |
| nothing, with wslc's `settings.yaml` (`%LOCALAPPDATA%\wslc`) set to `plan9` file sharing and `nat` networking | 15 | 15 | 0 | 0.3 s |
| 20 containers with a writable and a read-only folder shared, and an 8 MB file written | 15 | 15 | 0 | 0.3 s |
| the same, on the bridged network | 15 | 15 | 0 | 0.3 s |
| the same work for 8 minutes | 9 | 9 | 0 | 0.4 s |

The runners were Windows Server 2025 build 26100.34034 on AMD EPYC 7763, 9V74 and 9V45 and Intel Xeon 6973P-C processors, with
virtualization-based security running and memory integrity off. That `settings.yaml` does not reach a session the wslc SDK makes: its device
host (`wsldevicehost.dll`, in a `dllhost.exe`) was loaded in every session, `plan9` and `nat` included.

### The run's one channel on Windows

A task the Runner runs in the sandbox talks to the Runner over a Unix socket. On Linux the Runner listens on `runner.sock` in the run's folder,
and the task connects to it at `/work/runner.sock`. A wslc container sees the run's folder through a file share from Windows, and a socket in a
shared folder does not reach Windows. So on Windows the launcher carries the run's connections itself, through a relay inside the container:

1. The Runner asks for the run with `"relay": "runner.sock"` and listens on `runner.sock` in the run's folder, as on Linux.
2. The launcher starts the container with no network, as for any run. Its first process is the relay program,
   `dotnet /sandbox/relay/dbdatakit-sandbox-relay.dll`, from the launcher's `relay` folder shared read-only. The relay gets none of the request's
   variables. It listens on `/tmp/dbdatakit-relay/runner.sock` and tells the launcher it is ready.
3. The launcher starts the request's command as a second process in the same container, with the request's variables. The Runner gives the task
   the endpoint `unix:/tmp/dbdatakit-relay/runner.sock`. The run ends when this process ends, and the launcher then removes the container.
4. Each connection the task makes to the relay goes out over the relay's standard input and output, in frames. The launcher connects it to
   `runner.sock` in the run's folder. The Runner checks the run's token on every call, as on Linux.

The container never gets a network interface beyond its loopback, and the relay leads only to the socket the Runner named in the run's own
folder. The launcher could instead have mapped a port of the container to a listener on the machine's loopback, checked by the run's token, but a
port mapping needs the container on a network: the container would then have an interface and a route to the machine's loopback, where every
other local service listens.

The relay needs `dotnet` in the runtime's image, as our runtime image has. When the relay does not listen within `relay.start_seconds`, the run
fails before its command starts, with what the relay wrote:

```
The relay in the container of the image ghcr.io/… did not listen within 30 seconds (…), so the run's command did not start. The image needs dotnet
to run the relay; the relay wrote: …
```

The launcher reads what comes from the container as untrusted: a frame it does not take ends the run's channel, and a run may have at most 64
connections open at once.

### The relay's framing

The relay and the program that started it, the launcher here, talk over the relay's standard input and output. One channel carries connections
opened from either end: the connections a program inside the container makes to the relay's socket, and connections the launcher opens into the
container. Every byte travels in a frame:

| Bytes | What they hold |
| --- | --- |
| 1 | The frame's type: 1 Ready, 2 Open, 3 Data, 4 Close. |
| 4 | The connection's number, big-endian. |
| 4 | The length of the bytes that follow, big-endian, at most 65,536. |
| the length | A Data frame's bytes of the connection, or a Ready frame's one byte. Open and Close frames have a length of 0. |

What each frame does:

- **Ready**: the relay sends it once it listens. Its one byte is the framing's version, 2.
- **Open**: one end opened a connection, under a number of its own. The launcher numbers the connections it opens 1, 3, 5 and on, and the relay
  numbers its own 2, 4, 6 and on, so both ends can open connections at the same time.
- **Data**: bytes of one connection, in either direction.
- **Close**: one end closed the connection, and the other end closes its own side.

The end that receives an Open connects it to its target. The launcher connects it to the socket the caller named. The relay connects it to the
second socket on its command line, as in `dbdatakit-sandbox-relay /tmp/dbdatakit-relay/runner.sock /tmp/service/service.sock`. When the target
does not answer, that end sends Close, and the program that opened the connection sees it closed. The launcher starts a run's relay with one
socket only, so a run's relay never connects anything inside the container, and the launcher never opens a connection into a run.

Each end reads what the other sends as untrusted. Each of these ends the channel and every connection on it:

- a frame of an unknown type, a frame longer than 65,536 bytes, or a stream that ends inside a frame;
- an Open whose number the other end does not give, or whose connection is open;
- an Open to an end that was given no target;
- a Ready of another version.

When the other end already has 64 connections open, its next Open is closed as it opens, and the channel goes on. The connections an end
opens itself do not count toward the other end's 64.

An end that stops the channel ends its writing first: a frame being written is cancelled, and no frame is written after it, not even the Close of
a connection that ends at the same moment. Only then does it close the relay's standard input, which ends the relay. The host service stops its
relays this way, so a connection that ends while the host stops never writes into a closed stream.

The relay program comes from the launcher's own `relay` folder, so the relay and the launcher are of the same release. When the folder holds a
relay of another release, the run fails before its command starts:

```
The other end of the relay speaks version 1 of the relay's framing and this end version 2; the relay program and the program that started it come
from different releases, so the run's command did not start.
```

Copy the `relay` folder of the launcher's release into place again, or set `relay.program` to the folder that holds it.

### Hardening a machine used only by the suite

wslc has two machine-wide policies under `HKLM\Software\Policies\WSL`, also offered through Intune. They hold for every account and every
program on the machine that uses wslc, so the install does not set them. On a machine that runs only the suite, an administrator may set them:

- `AllowWSLContainerPrivileged` set to 0 refuses a container with an added capability. Anyone else on the machine then cannot run a container
  that needs one. It does not hold a container marked privileged: wslc gives such a container only its default capabilities, which cannot mount.
- `WSLContainerRegistryAllowlist` (the key's string values, one registry each) lets images come only from the listed registries, such as the
  registry of our runtime image. Anyone else on the machine then cannot pull from another registry, and `wslc build` is refused while the list
  has an entry.

```
reg add HKLM\Software\Policies\WSL /v AllowWSLContainerPrivileged /t REG_DWORD /d 0 /f
reg add HKLM\Software\Policies\WSL\WSLContainerRegistryAllowlist /v AllowedRegistry1 /t REG_SZ /d ghcr.io /f
```

## Planned changes

- **In progress:** the Runner and the Workspace will run author code through the launcher. The Workspace runs its app builds through it
  ([apps.md](apps.md#offline-builds-the-package-store-and-the-allow-list)), and the Runner runs every task written for hosted connections
  through it, on Linux and on Windows ([integrations.md](integrations.md#how-a-package-runs)), and the Workspace runs an integration's tests and
  a Sync script's Test through it ([integrations.md](integrations.md#running-the-tests-in-the-sandbox),
  [authoring-metadata.md](authoring-metadata.md#a-scripts-test-runs-in-the-workspaces-sandbox)); `sandbox.missing` applies to each.
