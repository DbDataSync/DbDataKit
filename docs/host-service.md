# The host service

The host service, the program `dbdatakit`, runs the suite's services in containers on one Linux machine. It runs in a container of its own image
([The host in its own image](#the-host-in-its-own-image)), holds the container platform's socket (Docker, or rootful Podman), and starts the
console, the Gateway, the Runner and the Workspace from their images. It watches the containers and starts one again when it stops. No service container gets the platform's socket, so a service can never start, stop or
read another one.

The host service is built from `DbDataHost/` (the program) and `Shared/src/DbDataKit.Host` (the library). The sandbox launcher
([sandbox.md](sandbox.md)) is a separate program and still runs author code for the Runner and the Workspace.

The same program can also keep the host service in a VM of its own, on a container operating system its vendor publishes: `dbdatakit vm`
([vm-keeper.md](vm-keeper.md)). Inside the VM the host service runs exactly as on any Linux machine.

## The release

Each suite release releases the host service as `dbdatakit/v<version>` on GitHub. The release holds:

- `dbdatakit-v<version>-linux-x64.zip`: the program `dbdatakit`, and the relay in `relay/` beside it. The program carries its own .NET runtime.
  A Linux machine runs the host from its image instead, so the zip is what the host image is built from, what the keeper runs on Linux, and what
  Windows names a release by.
- `dbdatakit-v<version>-win-x64.zip`: the program for Windows, with its relay and its own .NET runtime. A Windows machine needs the Hyper-V role and
  nothing else. It runs the Linux release above in the VM it keeps, so a Windows machine installs both zips: the Scoop package carries them
  ([On Windows](#on-windows-in-the-vm-keepers-vm)).
- `images.json`: the images of the same release, each named by its digest ([releases.md](releases.md#the-images-of-a-release)): the services',
  the PostgreSQL image the host starts as the state database (`state`), and the host's own image (`host`), which the host runs from.
- `SHA256SUMS`, which lists the zips and `images.json`.
- `release.sigstore.json`: the release's attestation, which shows that the suite's release workflow made the zips, `images.json`, `SHA256SUMS`
  and every image `images.json` names ([Signed releases](#signed-releases)).

The services in `images.json` have the names the settings file uses, so each image is copied from it into `/etc/dbdatakit/host.yaml` as it is:

```
$ cat images.json
{
  "schema": "dbdatakit-release-images/3",
  ...
  "images": {
    "console": "ghcr.io/example/dbdatakit-console@sha256:5b1f...",
    "runner": "ghcr.io/example/dbdatakit-runner@sha256:9c1e...",
    ...
    "state": "ghcr.io/example/dbdatakit-state@sha256:2a3f..."
```

## Install it on Linux

`install.sh` installs the host service from its release. Run it as root with `--system`. The machine needs Docker or rootful Podman, and `openssl`
to check the release's attestation. The host runs in a container of the release's host image, so the install puts no program and no systemd unit
on the machine; the platform's restart policy starts the host's container at each boot ([Kept running by the
platform](#kept-running-by-the-platform)).

**Rootful Podman with AppArmor.** On Ubuntu, and other systems where Podman uses AppArmor, the install also writes the AppArmor profile
`/etc/apparmor.d/dbdatakit-container`, which it loads with `apparmor_parser -r`. The host starts every service, state, vault, egress and run container under
it, so the processes of a container can signal each other ([What the platform needs](#what-the-platform-needs) says why). The system's AppArmor
service loads it again at each boot. The machine needs `apparmor_parser` (the package `apparmor`); without it the install stops before it writes
the settings.

The services keep their state in one SQL Server or PostgreSQL database, each with a login of its own ([The state database](#the-state-database)).
Choose where with `--state-database`:

- `postgres`, the default: the host starts a PostgreSQL container from the image the release names, and makes each service's login and its password
  itself. Choose it to have the suite running on this machine with nothing more to do.
- `none`: the install names no state database. Choose it to keep the state on a database server of your own, with its own backups and monitoring;
  you name the server in `host.yaml`, and the host makes the logins through an administrator's login once the services' containers are there.

A SQL Server database is always a server of your own: choose `none` and name it in `host.yaml`. `--state-database sqlserver` stops the install
before it downloads anything, since the host does not start a SQL Server container.

With the default, the install ends with the suite running:

```
$ curl -fsSL https://github.com/DbDataSync/DbDataKit/releases/download/dbdatakit/dist/install.sh | sudo bash -s -- --system
Installing DbDataKit 2026.12.14.1200 from its image
The release's attestation names the host image, images.json and SHA256SUMS, signed by https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml@refs/heads/main.
Kept the release's images.json, SHA256SUMS and attestation in /etc/dbdatakit/releases/2026.12.14.1200.
Pulling the host image ghcr.io/example/dbdatakit-host@sha256:7d2e...
Wrote /etc/dbdatakit/host.yaml: the console, the Gateway, the Runner and the Workspace, each from its image of release 2026.12.14.1200, and their state database in a PostgreSQL container the host starts (ghcr.io/example/dbdatakit-state@sha256:2a3f...).
Wrote the machine's command /usr/local/bin/dbdatakit: it runs each command in the host's container.
Starting the host service: its first start pulls the images, starts the state database and the services, and waits for the console; this takes some minutes.
Started the host service in the container dbdatakit (ghcr.io/example/dbdatakit-host@sha256:7d2e...), from /etc/dbdatakit/host.yaml; it starts the services and becomes ready, which takes some minutes at its first start.
The host service is ready after 212 s.
release    2026.12.14.1200, built from the commit 26d16513386ffaa790b1c32f927544f1322e4194 (https://github.com/DbDataSync/DbDataKit/commit/26d16513386ffaa790b1c32f927544f1322e4194)
host       dbdatakit, from the host image sha256:7d2e...
console    running, healthy
gateway    running, starting
runner     running, starting
workspace  running, starting
state      running
The host service runs and joins the Gateway, the Runner and the Workspace to the console; 'dbdatakit status' shows each service's health.
```

The install does these things:

1. It downloads the release's `images.json`, `SHA256SUMS` and `release.sigstore.json`. It checks the attestation and that it names `images.json`,
   `SHA256SUMS` and the host image `images.json` names ([Signed releases](#signed-releases)), and checks `images.json` against `SHA256SUMS`. A
   release without an attestation, an attestation the suite's release workflow did not sign, or a file whose hash differs stops the install before
   anything is written.
2. It finds the container platform: Docker when `docker info` answers, else rootful Podman. With neither, it stops and says to install one.
3. It keeps the release's files in `/etc/dbdatakit/releases/<version>`, which only root reads. The host reads the attestation there, and
   `dbdatakit upgrade --images` and `dbdatakit release check` read the files there.
4. It pulls the host image by its digest.
   On rootful Podman that reports AppArmor enabled (`podman info`), it writes the profile `/etc/apparmor.d/dbdatakit-container` from the host
   image (`dbdatakit container apparmor`) and loads it with `apparmor_parser -r`. It does so at every install, so an install of a release whose
   profile changed loads the new one.
5. When `/etc/dbdatakit/host.yaml` is not there, it writes the file with `dbdatakit settings init --images images.json --state-database <choice>`,
   run in a one-off container of the host image. The file names the four services, each with its image of the release by its digest, and the
   release's runtime image of sandboxed runs as `runtime`. With `postgres` it also has the `state:` section of the state container, from the
   release's `state` image:

   ```yaml
   state:
     engine: postgres
     image: ghcr.io/example/dbdatakit-state@sha256:2a3f...
   ```

   On rootful Podman the file also names Podman's socket, `platform: /run/podman/podman.sock`. The install makes the folder `/etc/dbdatakit` owned
   by root, with mode 0755.
6. It writes the machine's command `/usr/local/bin/dbdatakit` ([The command on the machine](#the-command-on-the-machine)), with
   `dbdatakit container wrapper` in a one-off container of the host image.
7. On rootful Podman it enables `podman-restart.service`, which starts the host's container at each boot.
8. With `postgres`, it creates and starts the host's container with `dbdatakit container install`, waits until the host is ready, and prints
   `dbdatakit status`. The host has then started the state container and the services, and the console answers its health check. The host joins
   the Gateway, the Runner and the Workspace to the console.

The host's container runs `dbdatakit serve` as root, with the platform's socket and `/etc/dbdatakit` mounted, and the TPM's resource manager
`/dev/tpmrm0` when `master_key: tpm` seals the master key with it ([The master key sealed to the TPM](#the-master-key-sealed-to-the-tpm)).

When the host does not become ready, the install stops with `the host service did not become ready; 'dbdatakit journal --boot' says why`. The
container stays, and the platform keeps it running: fix what the journal names, and the host becomes ready at its next start
(`docker restart dbdatakit`, or `podman restart dbdatakit` on Podman).

### Your own database server

With `--state-database none` the install writes `host.yaml` without a `state:` section and the machine's command, and creates no container:

```
$ curl -fsSL https://github.com/DbDataSync/DbDataKit/releases/download/dbdatakit/dist/install.sh | sudo bash -s -- --system --state-database none
...
Before the first start, name the state database in host.yaml (docs/host-service.md, "Install it on Linux").
Then start the host service in its container, which starts the services and joins them to the console: dbdatakit container install --wait 0
Then make each service's login through an administrator's login of that server (it asks for the login's password): dbdatakit state logins --admin <login>
```

Before the first start:

1. Add the `state:` section to `/etc/dbdatakit/host.yaml`. It names the engine, the server and the database, with no login and no password:

   ```yaml
   state:
     engine: postgres
     connection: "Host=db.example.com;Port=5432;Database=dbdatakit"
   ```

2. Make the database on the server, if it is not there yet.

Then start the host service in its container without waiting for it. At its first start each service writes its own `state:` section and waits up
to 3 minutes for its login's password:

```
$ sudo dbdatakit container install --wait 0
```

Once `dbdatakit status` lists the services' containers, have the host make each service's login through an administrator's login of the server.
The host asks for its password, which is typed without echo (a script pipes it in instead), and keeps it nowhere:

```
$ sudo dbdatakit state logins --admin dbadmin
Password of dbadmin:
console    dbdatakit_console: made on the server, with a new password stored in the console's own store as dbdatakit:server:state:host.
gateway    dbdatakit_gateway_main: made on the server, with a new password stored in the gateway's own store as dbdatakit:server:state:host.
runner     dbdatakit_runner_main: made on the server, with a new password stored in the runner's own store as dbdatakit:server:state:host.
workspace  dbdatakit_workspace_main: made on the server, with a new password stored in the workspace's own store as dbdatakit:server:state:host.
```

To keep the administrator's login away from the host, make the logins yourself instead ([An external server](#an-external-server)). A service whose
password is not stored within the 3 minutes stops, and the host starts it again. When every service runs, each answers its health check:

```
$ sudo dbdatakit status
console    running, healthy
gateway    running, healthy
runner     running, healthy
workspace  running, healthy
```

### Installing again

Running the install again keeps the release's files in their folder, pulls the release's host image and writes the machine's command again. It keeps
the rest:

- `host.yaml` is there: the install keeps it, since the administrator may have changed it. When the file names other images than the release's, the
  install says which services differ.
- The host's container is there: the install starts nothing, whatever `--state-database` says, and the host keeps running. It prints the upgrade to
  the release, which moves the host and the services to the release's images with a way back ([Upgrade to a release](#upgrade-to-a-release)):

  ```
  The install started nothing: the host service runs in its container. To move it and the services to release 2026.12.20.900, with a way back:
    dbdatakit upgrade --images /etc/dbdatakit/releases/2026.12.20.900/images.json
  ```

An install without `--system`, or on another system than Linux, puts the program in place for the user who ran it and sets up no host service.

## Signed releases

Every release of the host service carries an attestation, `release.sigstore.json`. It is a Sigstore bundle that the suite's release workflow
signs while it builds the release, with the identity GitHub gives that workflow at the ref it runs on:

```
https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml@refs/heads/main
https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml@refs/tags/dbdatakit/v2026.12.14.1200
```

The host trusts that workflow on two kinds of ref:

- `refs/heads/main`: a release, a beta or a snapshot of `main`.
- `refs/tags/dbdatakit/v*`: the host's version tags, which every release creates. Running the workflow from the tag of an older release releases
  that release's commit again, for example to rebuild it with newer base images:
  `gh workflow run suite-release.yml --ref dbdatakit/v2026.12.14.1200`.

The workflow releases the commit it runs at and no other.

The attestation names the SHA-256 of the release's zip, `images.json` and `SHA256SUMS`, and the digest of every image `images.json` names. Its
certificate also names the commit the workflow ran at. A person who changes one of these files, or an image in the registry, cannot change the
attestation to match, so the install and the host refuse the change.

The host service checks it before it uses a release:

- `install.sh` checks the attestation, and that it names `images.json`, `SHA256SUMS` and the host image (on Linux) or the zip (elsewhere), before
  it writes anything.
- `dbdatakit upgrade` and an upgrade from the console check the attestation beside `images.json`, and that it names every image of the release,
  before they pull an image.
- `dbdatakit serve` pulls an image the machine does not hold only when an attestation the host keeps names its digest. Those attestations are in
  `/etc/dbdatakit/releases/<version>`: the installed release's, which `install.sh` or the VM's seed put there, each release an upgrade from
  the console fetched, and each release `dbdatakit upgrade` was given, which the host copies there from wherever its files are.

The check has five parts:

1. The attestation's certificate was issued by Sigstore's certificate authority (Fulcio) to the release workflow, for a token of GitHub Actions
   (`https://token.actions.githubusercontent.com`).
2. The certificate's ref (Fulcio's extension Source Repository Ref) is the ref in the workflow's identity, and it is `main` or a version tag of the
   host, or the certificate's commit is one the machine lists (below).
3. Sigstore's transparency log (Rekor) or a timestamp authority recorded the signature while the certificate was valid. The certificate is valid for
   ten minutes, so the record shows the workflow signed during its run.
4. The signature covers the list of file hashes and image digests.
5. The commit `images.json` records is the certificate's commit (Fulcio's extension Source Repository Digest), so the release is the one that run
   built.

The workflow, its refs, the OIDs of Fulcio's extensions and Sigstore's public keys are in the program, and `install.sh` carries the same. They come
from `dist/release-trust.json` in the repository, so a program of one release checks the releases after it with the keys it was built with.

A test build can carry another trust in place of `dist/release-trust.json`: `DbDataHost/scripts/package.sh <version> <out> --release-trust <file>`,
or `dotnet publish ... -p:ReleaseTrustFile=<file>` for the program alone. Its program then accepts only releases that trust's signer signed. CI
uses it to sign its own test releases with a test Sigstore and to upgrade to them end to end. A release of the suite is built without the option.
Nothing at run time, no setting and no variable, changes the trust a program carries, so whoever can write a machine's settings cannot make its
host accept another signer's release.

`install.sh` checks parts 1, 2, 4 and 5 and the chain of the certificate with `openssl`, which the install of the host service requires. For part 3
it checks the transparency log's signed entry timestamp (a log of Rekor version 1, where GitHub's attestations are logged) or the timestamp
authority's token (a log of Rekor version 2). It does not walk the Merkle inclusion proof of a Rekor version 2 entry. The host checks that proof at
each upgrade and with `dbdatakit release check`. A machine without `openssl` stops the install before it copies anything:

```
error: openssl is required to check the release's attestation.
```

A refused release names the file and what the host trusts:

```
$ sudo dbdatakit upgrade --images /etc/dbdatakit/releases/2026.12.14.1200/images.json
dbdatakit: /etc/dbdatakit/releases/2026.12.14.1200/images.json has the SHA-256 4f1c..., which the release's attestation /etc/dbdatakit/releases/2026.12.14.1200/release.sigstore.json does not name: the file is not the one https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml on refs/heads/main or refs/tags/dbdatakit/v* made. The host upgrades nothing.
```

`dbdatakit release check` prints who signed a release folder's attestation, at which commit, and what it names:

```
$ sudo dbdatakit release check /etc/dbdatakit/releases/2026.12.14.1200
/etc/dbdatakit/releases/2026.12.14.1200/release.sigstore.json: attested by https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml@refs/heads/main at the commit 26d16513386ffaa790b1c32f927544f1322e4194 (https://github.com/DbDataSync/DbDataKit/commit/26d16513386ffaa790b1c32f927544f1322e4194).
SHA256SUMS                               attested
images.json                              attested
console                                  ghcr.io/example/dbdatakit-console@sha256:5b1f... attested
...
host                                     ghcr.io/example/dbdatakit-host@sha256:7d2e... attested
```

Some releases have no attestation the host trusts, and the host refuses them:

- A dry run of the release workflow publishes nothing and signs nothing.
- A snapshot of a branch other than `main` is signed with that branch's identity. A machine that lists its commit accepts it (below).
- A release built in a fork is signed with the fork's identity.

### Trusting a branch's release on a test machine

A team that tests a snapshot of a feature branch on a test machine lists the snapshot's commit on that machine. With the list, the machine also
trusts the release workflow on any ref of the repository, but only at a listed commit. A machine with no list trusts `main` and the version tags
alone.

The list is `trusted_release_commits` in `host.yaml`, full commit ids:

```yaml
trusted_release_commits:
  - 0123456789abcdef0123456789abcdef01234567
```

`install.sh --trust-release-commit <commit>` accepts the snapshot at install, and a new `host.yaml` lists the commit, so the host also pulls the
snapshot's images. Repeat the option for several commits. When `host.yaml` is there already and does not list the commit, the install says so and
prints the line to add.

```
$ sudo ./install.sh --system --version 2026.12.16.1400-snapshot.g0123456 --trust-release-commit 0123456789abcdef0123456789abcdef01234567
The release's attestation names the host image, images.json and SHA256SUMS, signed by https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml at the commit 0123456789abcdef0123456789abcdef01234567 (https://github.com/DbDataSync/DbDataKit/commit/0123456789abcdef0123456789abcdef01234567), which --trust-release-commit lists.
```

Without the option the install stops and names the commit to list:

```
error: the release's attestation does not check: it was signed by https://github.com/DbDataSync/DbDataKit/.github/workflows/suite-release.yml@refs/heads/feature-x at the commit 0123456789abcdef0123456789abcdef01234567, and the host trusts that workflow only on refs/heads/main or refs/tags/dbdatakit/v*. A machine meant to run this release is installed with --trust-release-commit 0123456789abcdef0123456789abcdef01234567. ...
```

`dbdatakit status` and the console's posture page show the listed commits, so the extra trust is visible on the machine and in the console.

On Windows the same option goes on `dbdatakit service install`, `dbdatakit vm create` and `dbdatakit upgrade --release`. The program checks the
release against the suite's trust and the listed commits before it changes anything, and the seed disk has the host in the VM add the commits to the
`trusted_release_commits` of its own `host.yaml` (`dbdatakit settings trust <commit>...` does it, and keeps every other line), so the host in the VM
trusts the release's images too. The Windows `host.yaml` takes no such list; give the option again with each `upgrade --release`.

```
PS> dbdatakit service install --os fedora-coreos --os-version 45.20261118.3.1 --image .\fedora-coreos-45.20261118.3.1-hyperv.x86_64.vhdx `
      --host-settings .\vm-host.yaml --trust-release-commit 0123456789abcdef0123456789abcdef01234567
PS> dbdatakit config show
  trusted commits         0123456789abcdef0123456789abcdef01234567
```

Without the option the install stops before the VM is made, naming the commit and the option:
`C:\ProgramData\scoop\apps\dbdatakit\current\release.sigstore.json: it was signed by ...suite-release.yml@refs/heads/feature-x at the commit 0123...4567, and the host trusts that workflow only on refs/heads/main or refs/tags/dbdatakit/v*.`

### The release a machine runs

`dbdatakit status` names the release the services run and the commit it was built from, with a link to the commit on GitHub. It is the newest
release the host holds in `/etc/dbdatakit/releases/` whose `images.json` names every service's image in `host.yaml`. For a machine with no
service, such as one that holds only a zone's OpenBao node, it is the newest one that names the machine's runtime and vault images. The line `host` names the host's
container and the host image it runs from. The
console's posture page shows the same, and the commit of each upgrade, its way back and the last upgrade's outcome.

```
$ sudo dbdatakit status
release    2026.12.14.1200, built from the commit 26d16513386ffaa790b1c32f927544f1322e4194 (https://github.com/DbDataSync/DbDataKit/commit/26d16513386ffaa790b1c32f927544f1322e4194)
host       dbdatakit, from the host image sha256:7d2e...
console    running, healthy
gateway    running, healthy
runner     running, healthy
workspace  running, healthy
state      running
```

### Images you build yourself

To run an image no release attests, such as an image you built, put it on the machine yourself (`docker pull <image>`, or build it there) and name
it in `host.yaml`. The host checks only what it pulls, and starts an image the machine holds as it is. Whoever can put an image on the machine
already holds the container platform's socket, which is root there, so a check of held images would stop no one. The host still stops a registry or
a mirror from handing it an image no release names.

`dbdatakit status` and the console's posture page mark each running service whose image no release the host holds attests, such as
`unreleased console build` or `unreleased Runner build`, so a person sees which services run a build of their own.

## Run it

```
dbdatakit serve  [--settings <file>]     # starts the services, then watches them until it is stopped
dbdatakit check  [--settings <file>]     # checks the settings and that the platform answers, then exits
dbdatakit status [--settings <file>]     # prints the release the services run, then each service's container, whether it runs and its health
dbdatakit key export <file> [--settings <file>]   # writes the host's master key, sealed under a passphrase
dbdatakit key import <file> [--settings <file>]   # reads a master key another host exported
dbdatakit key rotate [--settings <file>]          # makes a new master key and writes every service's key ring again under it
dbdatakit settings init --images <images.json> [--state-database postgres|none] [--trusted-release-commit <commit>]... [--settings <file>]   # writes the settings file for a release's images, when there is none
dbdatakit state logins [<service>] --admin <login> [--settings <file>]   # makes each service's login on an external server through an administrator's login
dbdatakit state grants [<service>] [--settings <file>]     # prints the statements that make each service's login on an external server
dbdatakit state password <service> [--settings <file>]     # stores a login's password, read from standard input, in its service's store
dbdatakit state reset <service> [--admin <login>] [--settings <file>]   # gives a service's login a new password, stored in its service's store
dbdatakit upgrade --images <images.json> [--admin <login>] [--settings <file>]   # upgrades the services to a release's images, with a way back
dbdatakit upgrade rollback [--admin <login>] [--settings <file>]   # goes back to the images, the state and the host folders of before the upgrade
dbdatakit upgrade finish [--admin <login>] [--settings <file>]     # keeps the upgrade and drops its way back
dbdatakit release check <folder> [--settings <file>]   # checks a release's files and images against its attestation
dbdatakit logs <service> [--lines <n>] [--settings <file>]   # prints the last lines of a service's output, or the state container's (state); 100 unless --lines says
dbdatakit config show [<service>] [--json] [--settings <file>]   # prints the host's report of the machine and its services
dbdatakit policy import <file|-> [--settings <file>]   # keeps a group's part of the suite's policy for a machine that cannot reach the console
dbdatakit vault reset [--settings <file>]   # on the machine of a zone's first OpenBao node whose volume was lost: sets the cluster up again, with no secrets
```

A machine runs the host from its image ([Install it on Linux](#install-it-on-linux)). `dbdatakit serve` also runs the host as a plain process,
which development (`scripts/dev-instance.sh`) and the CI checks of what the host does use: joining a remote console, the state database, the
services' keys. Example: `DbDataHost/tests/check-remote-join.sh` tries a change to the host's join in about a minute, with no host image built.
The install, the handover, the keeper's VM and the Windows upgrade are checked from the image. No install runs the host as a plain process.

Every command reads `/etc/dbdatakit/host.yaml` unless `--settings` names another file. On a machine where the host runs from its image, the
machine's `dbdatakit` command runs each of them in the host's container ([The command on the machine](#the-command-on-the-machine)). The host
service runs as root, since the platform's socket amounts to root on the machine.

```
$ dbdatakit serve
info: DbDataKit.Host.ServiceHost[0] The host started the runner (ghcr.io/example/dbdatakit-runner@sha256:9c1e…) in the container dbdatakit-runner.
info: DbDataKit.Host.ServiceHost[0] The host started the workspace (ghcr.io/example/dbdatakit-workspace@sha256:41d0…) in the container dbdatakit-workspace.
runner     running, starting
workspace  running, starting

$ dbdatakit status
runner     running, healthy
workspace  running, healthy
master key last rotated on 2026-12-01 09:12 UTC
link       policy (https://console.example.com:7802): last worked at 2026-12-22 09:50:00Z, deadline 2026-12-29 09:50:00Z
link       renewal (https://console.example.com:7802): last worked at 2026-12-21 10:00:00Z, deadline 2027-01-20 10:00:00Z
```

In the host's container, what `serve` prints is the container's log, as JSON lines that `dbdatakit journal` reads ([The host's
record](#the-hosts-record)). Stopping the host service (SIGTERM or Ctrl+C) stops its watch and leaves the containers running. `serve` run by hand
from the program, outside a container, is how the suite's development instance and some of its checks run the host.

## The settings file

`/etc/dbdatakit/host.yaml` names the services this machine runs and the image of each, pinned by its digest:

```yaml
schema: host/1
platform: /var/run/docker.sock          # rootful Podman: /run/podman/podman.sock
folders: /etc/dbdatakit                 # each service's host folder is folders/<service>
watch_seconds: 5                        # how often the host looks at its containers
runtime: ghcr.io/example/dbdatakit-runtime@sha256:<digest>   # the image of the sandboxed runs
releases: https://github.com/DbDataSync/DbDataKit/releases/download   # where the host fetches a release the console asks for
network: relay                          # or gateway: each service reaches only what its outbound list names
egress: ghcr.io/example/dbdatakit-egress@sha256:<digest>     # the image of the egress sidecar, which network: gateway starts
master_key: file                        # or tpm: the master key sealed to the machine's TPM
trusted_release_commits: []             # further commits whose releases this machine trusts from any branch
prefix: dbdatakit                       # the start of the names of the host's containers, volumes and networks
services:
  console:
    image: ghcr.io/example/dbdatakit-console@sha256:<digest>
    publish: [7800, 7802]               # ports published on the machine's addresses
  gateway:
    image: ghcr.io/example/dbdatakit-gateway@sha256:<digest>
  runner:
    image: ghcr.io/example/dbdatakit-runner@sha256:<digest>
    group: main                         # the Runner's group ("A Runner's group" below)
  workspace:
    image: ghcr.io/example/dbdatakit-workspace@sha256:<digest>
state:                                  # the state database of every service ("The state database" below)
  engine: postgres                      # or sqlserver
  connection: "Host=db.example.com;Port=5432;Database=dbdatakit"   # or image: postgres@sha256:<digest>, a container the host starts
vault:                                  # the image of a zone's OpenBao node, which runs when the trust policy places one here
  image: ghcr.io/example/dbdatakit-vault@sha256:<digest>
  backup_directory: /backup/vault       # where the host keeps a daily snapshot of the zone's cluster
console:                                # a console on another machine, written by `dbdatakit join`, never beside services.console
  address: https://console.example.com:7802   # the console's listener for peers
  suite_root: sha256:<64 hex digits>    # the suite's root, which every call to the console checks the console's certificate against
  machine: runner-1.example.com         # where the console calls this machine's services
```

- `schema` is required and must be `host/1`.
- `services` lists the services this machine runs: any of `console`, `gateway`, `runner` and `workspace`. The host starts them in that order. A
  machine that only holds a zone's vault node names `vault:` and no service.
- `vault.image` names the OpenBao image the host runs a zone's node from, pinned like the services' images. It is the image `vault` of the release,
  and the install writes it. The host runs a node only where the trust policy places one ([The vault node](#the-vault-node)).
- `vault.backup_directory` names an absolute folder of the machine where the host keeps a snapshot of its zone's cluster each day, the newest 14
  ([vaults.md](vaults.md#snapshots-of-the-cluster)). Any other key under `vault:` stops the host, naming the line.
- `image` is required for each service. An image pulled from a registry is named by its digest (`<name>@sha256:<digest>`). An image built on this
  machine is named by its id (`sha256:<id>`), which `docker image inspect --format '{{.Id}}' dbdatakit-runner:dev` prints. A tag such as
  `dbdatakit-runner:dev` is refused, so the machine always runs the image the file names.
- `publish` lists the container's ports that the machine's addresses publish, at the same number. Each port must be in the service's own block
  ([install.md](install.md#ports)). When the line is missing, the console publishes 7800 (its web address) and 7802 (its listener for
  trusted suite peers, where machines and services join), the Gateway publishes 7820 (its public listener, where
  people sign in at the identity home) and 7821 (Flight SQL), and the Runner
  and the Workspace publish nothing. On a machine whose settings name a `console:` section, each service also publishes the port the console calls
  it at: the Gateway 7822, the Runner 7840 and the Workspace 7860. A `publish` line that leaves that port out stops the host, naming the line.
- `group`, under `runner`, names the Runner's group ([A Runner's group](#a-runners-group)): 1 to 64 lowercase letters, digits, `-` or `_`,
  starting with a letter or digit. Without it the Runner is in `main`. A name of another form, or `group` under another service, stops the host,
  naming the line.
- `runtime` names the image the host starts sandboxed runs from ("Sandboxed runs"), pinned like the services' images. It is the image `runtime` of
  the release. Without it, the host answers every request for a run as unavailable, and the Runner and the Workspace do what their setting
  `sandbox.missing` says ([sandbox.md](sandbox.md#when-no-sandbox-answers)). The host writes a warning at its start when the line is missing.
- `releases` is where the host fetches a release when the console asks for an upgrade to it ([Upgrade from the
  console](#upgrade-from-the-console)): an https address, or a `file://` folder on the machine, holding each release's files at
  `dbdatakit/v<version>/images.json`, `dbdatakit/v<version>/SHA256SUMS` and `dbdatakit/v<version>/release.sigstore.json`. A mirror of the suite's GitHub releases, or a folder an offline
  machine is given, has that layout. Any other address stops the host, naming the line.
- `network` says how the service containers reach other machines ([The gateway network](#the-gateway-network)). `relay`, the default, lets each
  service reach any address. `gateway` puts the services on networks whose only way out is the egress sidecar, which lets each service reach only
  the names, addresses and ports of its `outbound` list. Any other value stops the host, naming the line.
- `egress` names the egress sidecar's image, pinned like the services' images. It is the image `egress` of the release, and the install writes it.
  `network: gateway` needs it; with `network: relay` the host starts no sidecar.
- A service's entry takes no `outbound` line: what a service reaches is its own outbound list, which the console gives the host ([What each
  service may reach](#what-each-service-may-reach)). A line left there stops the host, naming the line and where the list is set.
- `master_key` says how the host keeps its master key ([The master key sealed to the TPM](#the-master-key-sealed-to-the-tpm)). `file`, the
  default, keeps it in a file only root can read. `tpm` seals that file to the machine's TPM 2.0 with `systemd-creds`. Any other value stops the
  host, naming the line.
- `trusted_release_commits` lists full commit ids whose releases this machine trusts from any branch, such as a snapshot on a test machine
  ([Trusting a branch's release on a test machine](#trusting-a-branchs-release-on-a-test-machine)). Without it, the host trusts releases of `main`
  and of its version tags alone. A value that is not 40 hex digits stops the host, naming the line.
- `prefix` starts the name of every container, volume and network the host makes, and is the value of the label `dbdatakit.host` on each of them:
  with `prefix: ddk2` the Runner's container is `ddk2-runner`. It is 1 to 24 lower-case letters and digits, starting with a letter; the default is
  `dbdatakit`. Two host services on one container platform, each with its own settings file, `folders` and prefix, leave each other's containers
  alone. A test machine uses this to stand for two machines, and a person who wants two hosts on one machine uses the same key.
- `console` names a console on another machine that this machine's services join ([Joining a console on another
  machine](#joining-a-console-on-another-machine)). `dbdatakit join` writes it; the administrator does not. It has three keys: `address`, the https address of the
  console's listener for trusted suite peers; `suite_root`, `sha256:` and the 64 hex digits of the suite's root; and `machine`, the name or address the console calls
  this machine's services at. The section and `services.console` together stop the host, naming both lines, since the services join one console.
- `platform`, `folders`, `watch_seconds`, `releases`, `network`, `master_key` and `prefix` are optional and have the defaults shown.
- `state` is optional. It names the database every service keeps its state in ([The state database](#the-state-database)). Without it, each
  service's own settings file names its database.
  - `engine` is `postgres` or `sqlserver`. An alias a connection takes, such as `mssql`, is refused with the name to write:
    ```host.yaml` in the settings folder of the host service (`dbdatakit`) on `db-01`: `state.engine` (line 12) is 'mssql', which the host's settings do not take; write 'sqlserver'.``
  - `connection` names an external server and the database. The connection names no login and no password; the host refuses a connection that names
    either.
  - `image` in place of `connection` has the host start the database itself, in a PostgreSQL container from that image, pinned like the services'
    images. `engine` is then `postgres`.
- `signer` is optional, on the machine that runs the console. Its one key, `backup_directory`, names the absolute folder of the machine where the
  host keeps a sealed copy of the signer's records each day ([Copies of the signer's records](#copies-of-the-signers-records)). A relative folder
  or one with `..` in it stops the host, naming the line.

A key the host does not take, a tag in place of a digest, or another schema stops the host, naming the file, the line and the key:

```
`host.yaml` in the settings folder of the host service (`dbdatakit`) on `db-01`: `services.runner.image` (line 9) is 'dbdatakit-runner:dev', which is not pinned; name it by its digest, like
`<image>@sha256:<digest>`, or an image built on this machine by its id (`docker image inspect --format '{{.Id}}' <image>`).
```

The file is edited by the machine's administrator. The host reads it when it starts, so restart the host service after a change.

### A Runner's group

Runners that share a state database and a group name are one group: they share the group's work, its instance id on the console and its key
([install.md](install.md#joining-the-console), "Groups"). A Runner reads its group from the line `group:` of its `server.yaml` before it opens its state or reaches the
console, so the line is a value of the machine, never one the console sends.

Before the host starts the Runner's container, it writes the line from the Runner's entry in `host.yaml` into
`/etc/dbdatakit/runner/server.yaml`, owned by the Runner's account. The rest of the file is kept as it is. With `group: eu`:

```yaml
# The group this server belongs to, read before it opens its state. It never changes: a server of another group is a new server.
group: eu
```

The group also names what the host makes for the Runner:

- its state login, `dbdatakit_runner_eu` ([The state database](#the-state-database));
- its join token: the host asks the console for a token for the group (`setup invite runner --group eu`), so the console hands the Runner the key
  it keeps for `eu` ([Joining the services](#joining-the-services)).

A Runner never changes its group: its state rows, its instance id and its key belong to the group it started in. So the host does not start the
Runner when its `server.yaml` says another group than `host.yaml`, or when the file names a state database and no group, which means the Runner
already keeps its state as `main`. The Runner's status shows why:

```
runner     refused: its /etc/dbdatakit/runner/server.yaml says `group: eu` and `services.runner.group` of the host's settings says west; a Runner never
           changes its group. Set `services.runner.group` of the host's settings back to eu, or, to start a new Runner in the group west, forget this
           one on the console and remove its host folder /etc/dbdatakit/runner.
```

The host reads `server.yaml` without following a link, so a link the Runner's account put there stops the start and is not read.

A Runner started without the host service has the line written by its administrator. The flag `--group` and the variable `DBDATAKIT_RUNNER_GROUP`
are not read: either stops the Runner's start and names the line.

## The service containers

The host gives each service one container, `dbdatakit-<service>` (for example `dbdatakit-runner`). The host sets every option of the container
itself, and every service gets the same options:

- the account is the image's own `USER`, a numbered account other than root (the console 10101, the Gateway 10102, the Runner 10103, the Workspace
  10104). An image that runs as root, or names its account by name, is not started;
- every capability is dropped, `no-new-privileges` is set, and the container is never privileged;
- the root file system is read-only, with an in-memory `/tmp` of 256 MB;
- four mounts and no others: the service's host folder at `/data`, the service's own volume `dbdatakit-<service>` at `/volume`
  ([install.md](install.md#the-data-folder-and-the-volume) says what each holds), the host's `relay` folder at `/host/relay`, read-only, which
  holds the program that serves the container's endpoint ([The host API](#the-host-api)), and the service's part of the backup set,
  `/etc/dbdatakit/backups/<service>`, at `/backup` ([backup-and-recovery.md](backup-and-recovery.md#the-backup-set)). The host makes that folder
  for the service's account with mode 0700; when it cannot, it says so in its output and starts the service without it. No container gets the
  platform's socket or another service's folder or volume;
- three variables: `DBDATAKIT_HOST_ENDPOINT=unix:/tmp/dbdatakit-host/host.sock`, which tells the service where it asks the host for its key,
  `DBDATAKIT_HOST_MACHINE=db-01`, the machine's name, which the service's messages name
  ([error-handling.md](error-handling.md#a-message-names-a-file-by-its-service)), and `DBDATAKIT_BACKUP=/backup`, where the service writes its
  snapshots. Every other variable comes from the image. A machine that is renamed gets new containers at the host's next start;
- the host name is the service's name (`runner`), so the console calls the service back at that name;
- the ports `publish` names, and no others;
- the platform's restart policy is off, since the host itself starts a container that stops;
- the image's own environment variables, and no other. The settings file holds no variables, so an administrator cannot add one. The Gateway's
  image listens on its management port, 7822, on the container's addresses, where the console and the Runner reach it over their networks. The
  machine's addresses publish 7822 only when `publish` names it.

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

With `network: gateway` the networks have other names and no route out, and the egress sidecar publishes the services' ports ([The gateway
network](#the-gateway-network)).

Every container, volume and network the host makes carries the label `dbdatakit.host`. A container also carries the service's name
(`dbdatakit.host.service`) and a fingerprint of the settings it was made from (`dbdatakit.host.spec`).

## The gateway network

The setting `network` chooses how the service containers reach other machines.

- `network: relay`, the default: each service sits on Docker's bridge networks, and Docker forwards its connections to any address. What a
  service may reach is up to the service itself, for example the Runner's outbound list
  ([DbDataRunner/README.md](../DbDataRunner/README.md#where-the-runner-connects)).
- `network: gateway`: each service sits on networks with no way out of their own. The one way out is the egress sidecar, a container the host
  starts, `dbdatakit-egress`. The sidecar's DNS server answers a service only the names on its list, and its firewall forwards a service's
  connection only to the addresses and ports on its list. Everything else is dropped.

Choose `gateway` when the machine, not each service, should decide what a service reaches, or when you want to read and test those rules with
standard Linux tools. The sidecar is nftables and dnsmasq in an Ubuntu image, so `nft list ruleset` and dnsmasq's log answer questions about it. A connection the list
allows goes through the kernel's forwarding, with no program of the suite in its path.

The host API, the sandboxed runs and the networks between the services stay the same with either setting. A sandboxed run still has no network,
and a run's calls to its service still go through the host's relay ([Sandboxed runs](#sandboxed-runs)).

### What each service may reach

What a service reaches through the sidecar is the service's own outbound list, the one the service checks itself
([DbDataKit.Outbound](../Shared/src/DbDataKit.Outbound/README.md)): the Runner's `outbound:` of its `runner.yaml`
([DbDataRunner/README.md](../DbDataRunner/README.md#where-the-runner-connects)), the Workspace's `outbound:` of its `workspace.yaml`
([DbDataWorkspace/README.md](../DbDataWorkspace/README.md#where-the-workspace-connects)), the Gateway's `gateway/outbound.yaml`
([DbDataGateway/README.md](../DbDataGateway/README.md#where-the-gateway-connects)). An administrator sets it on the service's page in the
console, and the console's repository keeps it in the service's configuration folder (`servers/<instance id>/`). The Runner's list also names port 8200 of the OpenBao nodes of its group's
zones, where it reads its secrets ([vaults.md](vaults.md#a-zones-vault)).

The console's own list is its `outbound.yml` ([DbDataKit/README.md](../DbDataKit/README.md#where-the-console-connects)), with the destinations
the console adds itself: the servers it manages on other machines, the identity home and its telemetry endpoint, each as `tcp://host:port`. A
service beside the console is left out of it, because the console reaches that service over the networks between them.

The console gives the host each list with the host API's call `outbound`, which only the console's container may make. A service cannot widen what
it reaches by changing its own copy: the sidecar applies only what the console gives. The console gives every list once after it starts, and a
list again after each change it takes into its repository, at its next pass over the servers' configuration (a minute at most, at once after a
commit). The host gives the running sidecar its settings again at once, with no restart. A service beside the console is a server the console calls
at the service's own name, such as `https://runner:7840`.

```
{"api":2,"call":"outbound","service":"runner","entries":["https://api.example.com","tcp://*.db.example.com:5432","tcp://10.20.0.15:1433","tcp://host.internal:1433"]}
  -> {"outbound":{"service":"runner","changed":true,"applied":true,"note":null}}
```

The host keeps the last list of each service in `/etc/dbdatakit/egress-lists.json`, which only root reads, so the sidecar starts with it before the
console is up. The console's Bootstrap screen shows each service's list as the host holds it (the call `config`).

- An entry is `scheme://host[:port]`. The scheme gives the port when the entry names none: `http` 80, `https` 443, `ssh` 22, `git` 9418; `tcp`
  needs a port. The sidecar allows TCP and UDP on the port; the scheme does not limit the protocol.
- A name stands for itself alone. `api.example.com` lets the Runner resolve and reach `api.example.com`, and `x.api.example.com` stays unknown to it.
- `*.db.example.com` stands for every name under `db.example.com`, and not for `db.example.com` itself.
- An IPv4 address is reached without a name. An IPv6 address is refused, naming the entry: the gateway network carries IPv4 only.
- `host.internal` is this machine ([The machine's own ports](#the-machines-own-ports)).
- A service the console gave no list reaches nothing outside the machine's containers. So does a service whose own list allows every destination
  (no `outbound:` line): the sidecar forwards only what a list names, and the host's log and the call's answer say so. The console, the Gateway and
  the Runner still reach each other over their own networks, which need no entry.
- Each service has its own DNS server in the sidecar, so a service cannot resolve a name that only another service's list names. Its firewall
  rules are its own too: the Runner cannot reach the Workspace's `api.nuget.org` by its address either.

On a machine whose services joined a console on another machine, no console runs beside the host to give it the lists: the sidecar keeps the lists
of `/etc/dbdatakit/egress-lists.json`, and each service with none reaches nothing outside the machine's containers.

A name that is not on the list does not resolve:

```
$ docker exec dbdatakit-runner getent hosts www.example.org; echo $?
2
```

An address that is not on the list does not answer: the connection times out, since the sidecar drops it without a reply.

### How a service's connections reach the sidecar

The service containers hold no capability, so they cannot change their own routes or DNS server. The host makes Docker set both when it starts the
container (on Podman, see [The gateway network on Podman](#the-gateway-network-on-podman)):

- Each service gets a network of its own, `dbdatakit-egress-<service>`, which it shares with the sidecar alone. The network is made with Docker's
  option `com.docker.network.bridge.inhibit_ipv4`: Docker gives the service a default route to the network's gateway address, and the machine
  does not take that address. The sidecar takes it. So the service's default route leads to the sidecar from its first packet.
- The host names the sidecar's address as the service's DNS server, so every name the service looks up goes to the sidecar's DNS server for that
  service.
- The networks between services are `dbdatakit-internal-<a>-<b>` (for example `dbdatakit-internal-console-runner`), made with Docker's
  `--internal`: they carry the services' calls to each other and have no route out. With `state.image`, each service and the state container
  share `dbdatakit-internal-state-<service>`, also internal.
- The sidecar's own network toward the machine and beyond is `dbdatakit-egress`. It is the only network with a way out, and only the sidecar is on
  it.

Every other way would need more: services that share the sidecar's network namespace would see each other's ports, and the sidecar's firewall
could not tell them apart; a service that sets its own route needs `NET_ADMIN` in its container.

The sidecar's container has these options, and only the sidecar has `NET_ADMIN`:

- it runs as root with every capability dropped but `NET_ADMIN`, which nftables and the routes need, with `no-new-privileges`;
- its root file system is read-only, with an in-memory `/tmp` and `/run`;
- forwarding is on in its own network namespace, which changes nothing on the machine;
- its interface on each service's network is named `svc-<service>` and its interface toward the machine `outside`, so its rules name them (on Docker; on Podman the sidecar finds them by their addresses);
- on each service's network its hardware address is made from the gateway address (`02:dd:ac:19:00:01` for 172.25.0.1), so a sidecar the
  host starts again takes over at once: the services' kernels remember the gateway's hardware address;
- it publishes every port the services publish ([Published ports](#published-ports)), and the services publish none themselves.

Until the host gives it its settings, the sidecar forwards nothing and answers no DNS query. The host gives it its settings with
`dbdatakit-egress apply`, on standard input, after it starts the sidecar and each time it starts a service. Settings it cannot read change nothing,
and the host logs why.

### The DNS server and the firewall

For each service the sidecar runs dnsmasq on the gateway address of the service's network. It answers the names on the service's list. For any
other name it answers that the name does not exist (NXDOMAIN). For the listed names it asks the DNS servers of the sidecar's own `/etc/resolv.conf`:
on Docker, Docker's DNS server inside the sidecar; on Podman, Podman's DNS server on the outside network. Either one asks the machine's DNS servers.

Each address an answer holds goes into the nftables set for that service and port before the answer leaves the sidecar, so the firewall allows
the address by the time the service connects. dnsmasq does this itself (`nftset=`). CoreDNS has no nftables support in its own build: a second
program would have to watch its answers and add the addresses, and a service could connect before that program added them.

The firewall (`table inet dbdatakit_egress` in the sidecar) drops what it does not allow:

- a connection from a service goes out only to an address in one of that service's sets, on that set's port;
- an address entry is in its set from the start;
- the replies of an allowed connection come back;
- a service reaches the sidecar only for DNS, on its own network's gateway address.

Limits of the sets:

- An address stays in its set while the sidecar runs. When a name's address changes, the old address stays reachable until the host starts the
  sidecar again.
- The firewall allows addresses. When two names share an address, a service whose list names one of them reaches the other's address on the same
  port.
- An exact name and a wildcard under it, on one service's list, fill the same sets, so the names under the exact name reach its ports too.

To see what the sidecar does:

```
docker exec dbdatakit-egress nft list table inet dbdatakit_egress     # the rules and the addresses in each set
docker exec dbdatakit-egress cat /run/egress/dns-runner.conf          # the runner's DNS server and the names it answers
docker logs dbdatakit-egress                                          # dnsmasq's start and its errors
```

### The machine's own ports

A service reaches a port of this machine, such as a SQL Server or the ODBC proxy on the machine, at `host.internal` when its list names the port:

```yaml
    outbound:
      - tcp://host.internal:1433
```

The sidecar answers `host.internal` with its own address on the service's network, and forwards the listed ports to the machine's address on
the outside network (the gateway of `dbdatakit-egress`, for example 172.24.0.1). Every other port of the machine is dropped, and so is the
machine's address itself.

- The program on the machine must listen on that address. A SQL Server that listens on every address does; one that listens on `127.0.0.1` alone
  is not reached.
- The machine's own firewall must let in connections from the outside network's addresses (`docker network inspect dbdatakit-egress` shows the
  subnet).
- A container on the machine that publishes a port is reached the same way, at `host.internal` and its published port.

### Published ports

The sidecar publishes the ports of every service, at the same numbers, and forwards each connection to the service that publishes it. A client on
another machine keeps its own address: the console sees the address of the browser that signed in. A connection from the machine itself, or from
a container on the machine, reaches the service from the sidecar's address. Docker would otherwise send the service's answer past the sidecar.

### The gateway network on Podman

Rootful Podman carries the gateway network too. Its bridge networks (netavark) have none of the Docker options above, so the host makes the
networks through Podman's own API, on the same socket, from what netavark has:

- Each service's own network, `dbdatakit-egress-<service>`, is internal and has no DNS server. Podman then puts no address of the machine on it.
  The network has a static route to everything (`0.0.0.0/0`) through its first address, for example 10.89.3.1 on 10.89.3.0/24. The sidecar
  takes that address, and the service takes the second one.
- The networks between services and the networks to the state container are internal with no DNS server too, so the machine holds no address on
  them either.
- With no DNS server on these networks, each container takes a fixed address by its place on the network, and the host writes the other
  containers' names into its `/etc/hosts`. On `dbdatakit-internal-console-runner`, the console takes the first address and the runner the second;
  the console's `/etc/hosts` names `runner`, and the runner's names `console`.
- The outside network, `dbdatakit-egress`, is a plain bridge with Podman's DNS server, which the sidecar asks for the listed names.
- Podman does not name the sidecar's interfaces as the host asks, and it needs its own names to remove the container. The sidecar finds each
  interface when the host gives it its settings: a service's is the one that holds that network's first address, and the outside one is the one
  on the machine's network. Its firewall rules name those interfaces, for example `eth1`, where on Docker the rule names `svc-runner`.
- Podman gives the sidecar a default route on each of its networks, each with the metric 100. The sidecar adds its own default route through the
  outside network with the metric 0, so every connection out leaves that way.
- Where Podman uses AppArmor, the sidecar runs under the host's profile `dbdatakit-container`, as the service and run containers do ([What the platform
  needs](#what-the-platform-needs)). The sidecar stops a service's DNS server with a signal when that service's list changes, and the profile
  allows that signal. Under Podman's own profile the new list would never take effect, and the host's log would say `The egress sidecar could
  not put its settings in force (exit code 1): dbdatakit-egress: the workspace's DNS server (process 135) did not end within 10 seconds (kill:
  ... Permission denied ...)`: load the profile again ([What the platform needs](#what-the-platform-needs)). Every other security option of the
  sidecar's container is as on Docker.

What a service reaches, the sidecar's firewall and the commands to look at it are the same as on Docker, with `podman` in place of `docker`:

```
$ sudo podman network inspect dbdatakit-egress-runner --format '{{.Internal}} {{.DNSEnabled}} {{range .Routes}}{{.Destination}} via {{.Gateway}}{{end}}'
true false 0.0.0.0/0 via 10.89.3.1
```

### What the platform needs

- **Docker 28 or later** (API 1.48). The host names the sidecar's interfaces and makes the outside network with Docker's
  `com.docker.network.bridge.gateway_mode_ipv4=nat-unprotected`. Docker's default mode drops a packet that reaches a container's address from
  another bridge, which is the path every connection of the gateway network takes through the sidecar. The sidecar's own firewall guards that
  network instead.
- **Rootful Podman 5 or later.** Podman 5 makes its networks with netavark, whose static routes and internal networks the gateway network is made
  of. With an older Podman, `dbdatakit check` and `dbdatakit serve` stop with the reason, and the host starts no service:

  ```
  $ dbdatakit check
  `host.yaml` in the settings folder of the host service (`dbdatakit`) on `db-01`: `network` is gateway, and the gateway network needs Podman 5 or later, and the Podman on /run/podman/podman.sock is
  4.9.3. Use `network: relay` on this platform.
  ```

  On Ubuntu, and other systems where Podman uses AppArmor, the host starts every service, state, vault, egress and run container under a profile of
  its own, `dbdatakit-container`. The reason: with `no-new-privileges`, which the host sets on each of these containers, Podman runs each process under the container's profile stacked on
  the profile of its runtime, crun. Under Podman's own profile the process carries the label `containers-default-0.66.0//&crun`, and that profile
  allows a signal only to the label `containers-default-0.66.0`, so it refuses every signal between two processes of the same container. A Runner
  could then not end a task's process when the task is cancelled or goes over its memory limit, and a service could not end a child process it
  started. The host's profile has the rules of Podman's own profile and allows signals between the processes of one container under both labels,
  `dbdatakit-container` and `crun//&dbdatakit-container`.

  - install.sh writes the profile to `/etc/apparmor.d/dbdatakit-container` and loads it with `apparmor_parser -r` ([Install it on
    Linux](#install-it-on-linux)). The system's AppArmor service loads it again at each boot. The profile comes from the host image, and
    `dbdatakit container apparmor` prints it. An upgrade with `dbdatakit upgrade --images` keeps the profile that is loaded; when a release
    changes the profile, run its install.sh again to load the new one.
  - Where Podman reports AppArmor enabled (`host.security.apparmorEnabled` in Podman's `/libpod/info`), the host starts each service container,
    the state container, the vault node, the egress sidecar and each sandboxed run with `--security-opt apparmor=dbdatakit-container`. Without
    AppArmor (Podman on Fedora) Podman refuses a named profile, so the host leaves the option out there. Docker gets no AppArmor option from the
    host. The host's own container keeps Podman's default profile: it runs without `no-new-privileges`, so its processes are not stacked.
  - `dbdatakit check` starts a short container under the profile, in which one process ends another with a signal, and reports what went wrong:

    ```
    $ sudo dbdatakit check
    Podman could not start a container under the AppArmor profile dbdatakit-container: The container platform could not start the container (500):
    {"cause":"AppArmor profile \"dbdatakit-container\" specified but not loaded", ...} Write and load the profile with install.sh, or with
    `dbdatakit container apparmor > /etc/apparmor.d/dbdatakit-container` and `apparmor_parser -r /etc/apparmor.d/dbdatakit-container`.
    ```

    With the profile loaded it says `Podman on /run/podman/podman.sock uses AppArmor, and a container under the profile dbdatakit-container ends
    a process of its own with a signal.` The check needs an image on the machine; before the host's first start pulled one, it says so and
    checks the rest.
- With an older Docker the message names its version.
- Run one container platform on the machine. Docker sets the firewall's policy for forwarded packets to drop, and the policy stays after Docker
  stops. The gateway network on Podman is tested on a machine where Docker is stopped and the policy is set back with
  `sudo iptables -P FORWARD ACCEPT`.

The networks of the two settings have different names. After you change `network`, the host makes the new networks and starts every container
again on them; the old networks stay until you remove them with `docker network rm`.

### On Windows (wslc)

On Windows the host runs the services in the keeper's VM, where the gateway network works as on Linux. A host on wslc waits for a stable release of
wslc ([Planned changes](#planned-changes)); the gateway network there would need these things of wslc. The SDK (`Microsoft.WSL.Containers` 3.0.5, `wslcsdk.h`) shows what it offers; the lab checks below settle the rest.

| The gateway network needs | What the 3.0.5 SDK offers |
| --- | --- |
| A network whose containers' default route leads to an address the sidecar holds | `WslcCreateSessionNetwork` takes a subnet and a gateway address, and `WSLC_NETWORK_FLAG_INTERNAL`; a container can take a fixed address on a network (`WslcContainerNetwork.ipv4Address`). Whether the session's bridge holds the gateway address is not said |
| A DNS server for each container | No setting: a container uses the session's DNS |
| `NET_ADMIN` for the sidecar alone | `WslcSetContainerSettingsCapabilityAdditions`; a machine policy can refuse it (`WSLC_E_CAPABILITY_ADDITIONS_DISABLED`) |
| Forwarding on in the sidecar | No sysctl setting |
| Fixed interface names and hardware addresses | No setting |
| nftables in the session's kernel | Not said |
| The machine's own ports | The session's host name for the host's loopback (`WslcSetSessionSettingsHostLoopback`); the lab reached SQL Server and IIS on the host through it |
| Published ports | Port mappings on a container, which listen on the host's loopback only (the lab's finding) |

How the session reaches other machines matters too. The session most likely uses WSL's user-mode networking, which carries TCP and UDP through a
proxy in Windows, rather than a NAT on a Hyper-V switch. Nobody has confirmed it. Inside the session, the sidecar's rules work the same either way;
the difference shows in the Windows firewall and in what other machines see.

Lab checks on `srv1`, each in a session made as the host service makes it, with the egress image imported and a stand-in service of the
runtime-deps Alpine image:

1. **The session's network mode.** Before and after the session starts, run `Get-NetAdapter -IncludeHidden | Where-Object Name -like 'vEthernet*'`,
   `Get-NetNat` and `hnsdiag list networks`. A NAT session adds a `vEthernet` adapter and an HNS network of type NAT; a user-mode session adds
   neither. In a container, `ip route` and `cat /etc/resolv.conf` show the session's gateway and DNS server; from `dc1`, a listener sees which
   address a container's connection comes from.
2. **nftables in the session's kernel.** In the egress image with `NET_ADMIN` added, run
   `nft add table inet t && nft add set inet t s '{ type ipv4_addr; }' && nft list ruleset`. Then start
   `dnsmasq --no-daemon --group= --listen-address=<the container's address> --nftset=/example.com/4#inet#t#s --server=/example.com/<the session's DNS>`,
   ask it from the stand-in with `nslookup example.com <the egress container's address>`, and check that `nft list set inet t s` holds the address.
3. **Forwarding in the sidecar.** In the same container, `cat /proc/sys/net/ipv4/ip_forward`, then `sysctl -w net.ipv4.ip_forward=1`: does
   `NET_ADMIN` let the sidecar turn it on in its own namespace?
4. **A network that routes through a container.** Make a network with `WslcCreateSessionNetwork` and a gateway of `10.250.1.1/24`, then:
   from inside a container on it, does the session's bridge answer at `10.250.1.1` (`ping -c1 10.250.1.1` before the sidecar starts)? Start the
   sidecar on it with the fixed address `10.250.1.1`, and a stand-in with none: does the stand-in's `ip route` show `default via 10.250.1.1`, and does
   a connection from the stand-in leave through the sidecar (`nft add rule ... counter` in the sidecar counts it)? Repeat with
   `WSLC_NETWORK_FLAG_INTERNAL`: does the stand-in then have no default route at all?
5. **The DNS server a container asks.** On a network made with `WslcCreateSessionNetwork`, read the stand-in's `/etc/resolv.conf`. If it names
   Docker's `127.0.0.11`, check whether that server forwards to the address the stand-in's default route leads to (a dnsmasq in the sidecar that logs
   queries shows it), or to the session's DNS server.
6. **The machine's ports through the sidecar.** From the sidecar, connect to the loopback host name's address on a port the host listens on (SQL
   Server on 1433); then from the stand-in through the sidecar, with the sidecar forwarding that port to that address.
7. **Published ports.** Map a port on the sidecar, forward it in the sidecar to the stand-in, and connect from `srv1` and from `dc1`: the lab found
   that published ports listen on the host's loopback only.
8. **A new sidecar.** Remove the sidecar and start a new one on the same address: how long until the stand-in reaches it again? `ip neigh` in the
   stand-in shows the hardware address it remembers for `10.250.1.1`; on Docker the host keeps that address the same, and the SDK has no setting
   for it.
9. **Capability policy.** Whether `NET_ADMIN` is allowed on the lab's machines, and which policy refuses it.

Check 4 decides whether the gateway network can be built on wslc as it is on Docker. Checks 3 and 5 decide what the host has to set up inside the
sidecar and the services that Docker sets up on Linux.

## The Windows front

On Windows, other machines reach the services through the host's front. The front is a web server in the host service that answers on the
machine's addresses through HTTP.sys, the web server built into Windows. It forwards each request to the service's listener on the container
platform, and it signs people in with their Windows account when a service asks for it.

The front answers on each port the settings file publishes (`services.<name>.publish`), at the same number. Each port is one listener of a
service:

| Service | Port | Listener | How the front serves it |
| --- | --- | --- | --- |
| console | 7800 | the web app | HTTPS and WebSockets through HTTP.sys |
| console | 7802 | the listener for trusted suite peers ([suite-trust.md](suite-trust.md#the-consoles-listener-for-trusted-suite-peers)) | passed through |
| gateway | 7820 | the public listener: the identity home, apps and pages | HTTPS and WebSockets through HTTP.sys |
| gateway | 7821 | Flight SQL | gRPC over HTTP/2 through HTTP.sys |
| gateway | 7822 | the management API | passed through |
| runner | 7840 | the management API | passed through |
| workspace | 7860 | the management API | passed through |

The front passes the connections of a management API and of the console's listener for trusted suite peers through unopened: TLS runs from end to end, so
each side checks the other's own certificate, as it does on Linux. The service sees the front's address on those connections.

On the ports it serves through HTTP.sys, the front stands where the container platform's port forwarding stands on Linux. A person's client
checks the certificate the front serves for the name it asked for (below): the certificate an administrator bound, or the one generated for that
service ([suite-trust.md](suite-trust.md#the-certificate-a-persons-client-sees)). The front reaches the service over TLS and accepts the
certificate the service presents without checking it. In the keeper's VM the service answers at the VM's address on the keeper's internal network,
where no other program on the machine can take its port, so this hop is checked no more than port forwarding on Linux checks its own.

A published port that is not in this table stops the host's start with a message naming the port.

### Names and certificates

The section `front:` of the settings file lists the names clients use to reach the machine, each with the certificate the front serves for it.
The certificates come from the machine's certificate store (`LocalMachine\My`):

```yaml
front:
  - name: suite.example.com
    certificate: CN=suite.example.com          # the newest valid certificate of this subject
  - name: build-1.example.com
    certificate: 0A0E20D12B84B081FB737FDDB92D8D205EDCE9AC   # or one certificate, by its thumbprint
```

- A certificate named by its subject is the newest certificate of that subject that is valid now and has its private key. A certificate the
  machine renews, such as one from Active Directory Certificate Services autoenrollment, is served without a change to the file.
- A certificate named by its thumbprint is that certificate until you change the file.
- A client that names one of the names gets that name's certificate. A client that connects by IP address, or names no name, gets the first
  name's certificate.

The front binds each certificate to each port it serves through HTTP.sys (`netsh http show sslcert` lists them under the application id
`{6d1f2c3a-7b9e-4c41-9a55-0d6b0a7f7800}`).

The front looks at the store once an hour, counted from the start of the service. When a newer certificate of the subject is there, it binds it on
every port and writes `The front serves the renewed certificates: srv1.lab.test 862CFB794D2DE2A06291727A2DB4108CE47071AF.` to the Application event
log. Clients that connect after that get the new certificate. For example, with the service started at 08:03, a certificate made at 08:10 was
served from 09:04, and one made at 09:08 from 10:04.

### Signing in with Windows

A person signs in with Windows at the Gateway's identity home, `https://suite.example.com:7820/-/identity/upstream/windows`. The browser
negotiates with the front: Kerberos in a domain, and NTLM where the browser falls back to it. The front then tells the identity home who the person
is, with their user principal name and the SIDs of their groups, and the home gives them a session as it does after any Windows sign-in.

HTTP.sys checks the person's Kerberos ticket with the machine's own account. Each name the front answers on, other than the machine's own name,
needs its `HTTP/<name>` service principal name on the machine's computer account:

```
setspn -S HTTP/suite.example.com BUILD-1$
```

The machine's own name (`build-1.example.com` on `BUILD-1`) is covered by the computer account's `HOST` name and needs nothing. The Gateway's
Kerberos accounts, whose keytabs the containers use for connections, take no part in this sign-in.

#### Turn it on

The Gateway offers Windows sign-in when its `server.yaml` says so. Set it in the console, on the Gateway's **Identity home** page (the card **Signing in from
outside**) or in its Server settings screen (the YAML tab), or in `/etc/dbdatakit/gateway/config/server.yaml` in the VM:

```yaml
identity:
  windows:
    enabled: true
```

A Gateway in a container of the host service takes the sign-in from the front and needs no `kerberosAccount` and no `ldap`; the front reads the
person's groups from Windows. The Gateway reads the setting when it starts, so run `Restart-Service DbDataKit` on Windows after the change: the
VM shuts down and starts again, and the services are back about two minutes later. Before the restart,
`/-/identity/upstream/windows` answers with the identity home's plain text page; after it, the front answers `401` with `WWW-Authenticate: Negotiate`
and `NTLM`, and the Gateway's log says `Identity home on ...; sign-in with a passkey, with Windows.`

#### What a sign-in leaves behind

Ana is `LAB\spike-user`, in the group `LAB\spike-users`, signed in on `dc1` and calling `https://srv1.lab.test:7820/-/identity/upstream/windows`:

- Ana's machine holds a ticket for `HTTP/srv1.lab.test` (`klist`), encrypted with AES-256: the sign-in used Kerberos.
- The machine of the front logs event 4624 in its Security log: logon type 3, authentication package `Kerberos`, account `spike-user`,
  the client's address 192.168.150.10. An NTLM sign-in names the package `NTLM` there.
- The Gateway's log has `... signed in at the identity home through windows from 192.168.150.10.`: the address is the client's, not the front's.
- The identity home makes the person Ana: the address `spike-user@lab.test` (the user principal name), the Windows credential with her SID, and her groups,
  each as its SID and as `lab\spike-users`, `lab\domain users` and so on, which `identity map-group --source windows` maps to roles.

A client that reaches the front by its IP address has no `HTTP/` name to ask a ticket for, and falls back to NTLM. Calling
`https://192.168.150.20:7820/-/identity/upstream/windows` signs Ana in as well: the 4624 event names the package `NTLM` and `NTLM V2`, the Gateway's
log has the same line with her address, and the person is the same one.

A client that cannot send a Kerberos token the front accepts gets `401` again. `curl.exe` on Windows (Schannel) is such a client: HTTP.sys refuses
its token, and the front machine's Security log has event 4625 with status `0x80090346` (the channel bindings are wrong). .NET's `HttpWebRequest`
with `UseDefaultCredentials` signs in.

### What a service sees

The front adds a header, `X-DbDataKit-Front`, to each request it forwards. The header names the client's address and port, the name the client
asked for and, after a Windows sign-in, the person. It is signed with a key the host derives from the service's own key
([The key of each service](#the-key-of-each-service)), and it is good for two minutes.

Each service checks the header before anything else on its listeners:

- The signature checks: the service takes the client's address from the header, so its records name the person's machine. The identity home's
  log line of each sign-in ends with that address: `... signed in at the identity home through windows from 10.20.1.15.`
  The Gateway's Flight SQL records each caller with that address, and counts failed sign-ins by it, so one person's wrong passwords do not lock
  out everyone behind the front.
- The header is missing, or its signature or age is wrong: the service removes it, uses the connection's own address, and signs nobody in from
  it. A program on the machine that reaches a service's port directly cannot sign anyone in.

A request that reaches a service's port without the front, such as `curl.exe -k https://10.78.70.70:7820/-/identity/upstream/windows` from the machine
to the VM's address, is answered `403` with the sign-in page, and nobody is signed in. A made-up `X-DbDataKit-Front` header changes nothing.

The front asks the host in the VM for the header's keys every minute. When the master key is rotated ([Rotating the master
key](#rotating-the-master-key)), the host restarts each service in turn. The front answers `502` for a service while it restarts (about 30 seconds for
the Gateway), and sign-ins work again as soon as the Gateway answers, with no sign-in refused for its header.

The service asks the front for a Windows sign-in with the header `X-DbDataKit-Front-Challenge: windows` on a `401` answer. The front answers the
browser with its own Negotiate challenge in its place, and the browser never sees that header.

### The firewall

The host makes one inbound rule in the Windows firewall for each of the front's ports when it starts the front, named `DbDataKit front <port>`
(`DbDataKit front 7820`), and `dbdatakit service uninstall` deletes them.

## On Windows, in the VM keeper's VM

On a Windows machine, such as a Windows VM on VMware ESXi, the host service runs the suite in a Linux VM on the machine's Hyper-V, which the VM
keeper makes and runs ([The VM keeper](vm-keeper.md)). The host in the VM is the Linux host this page describes: it starts the containers, keeps
the master key (sealed to the VM's virtual TPM with `master_key: tpm`), and joins the services to the console. The host on Windows is the Windows
service `DbDataKit`. It starts the VM when Windows starts, serves [the front](#the-windows-front) on the machine's addresses, passes your
commands to the host in the VM, and shuts the VM down when the service stops.

Windows needs the Hyper-V role, and a Windows VM needs nested virtualization from its hypervisor (on ESXi, "Expose hardware assisted
virtualization to the guest OS"). Run every command below as an administrator.

### The two settings files

The host on Windows reads `C:\ProgramData\DbDataKit\host.yaml` unless `--settings` names another file. With `platform: vm` it takes only these
settings:

```yaml
schema: host/1
platform: vm                            # the services run in the VM keeper's VM
folders: C:\ProgramData\DbDataKit       # the host's folder; the VM is in its subfolder vm (the default)
front:                                  # the names the front answers on, each with its certificate of the machine's store
  - name: suite.example.com
    certificate: CN=suite.example.com
```

Everything else is a setting of the host in the VM: its services and their images, its state database, `master_key`, `releases`, the console
it joins. You write those into a second `host.yaml`, which goes into the VM when it is made. A line of them in the Windows file stops the host,
naming the line: ```host.yaml` in the settings folder of the host service (`dbdatakit`) on `pc-01`: `services` (line 3) is a setting of the host in the VM, and `platform` is vm``.

### Install

The program comes from the Windows release with Scoop, from an elevated prompt:

```
PS> scoop install -g https://github.com/DbDataSync/DbDataKit/releases/download/dbdatakit/dist/dbdatakit.json
```

The package puts the program `dbdatakit` on the machine's path, with the relay beside it and the files of the release it belongs to: the Linux zip
`dbdatakit-v<version>-linux-x64.zip` the VM installs, `SHA256SUMS`, `release.sigstore.json` and `images.json`, and gVisor's archive
`gvisor.tar.bz2`, which Scoop downloads from gVisor's own address and checks against the pinned hash ([gVisor](vm-keeper.md#gvisor)). A per-user `scoop install` is refused
with the command to use. The package registers no service, since the install needs the options of the VM and the images, which you choose.

`dbdatakit service install` makes the VM from the options of [`dbdatakit vm create`](vm-keeper.md#its-commands), without `--folder`, registers the
Windows service and starts it. With `-- join ...` at the end, a new VM joins a console on another machine before any service starts
([Installing a machine that joins a console](#installing-a-machine-that-joins-a-console)). Without `--release` it takes the release zip beside the program and `SHA256SUMS`, `release.sigstore.json` and
`images.json` with it, and checks them against the release's attestation before it makes anything. Without `--gvisor` it takes gVisor's archive
beside the program, and checks it against the pinned hash. `--release` names a zip of your own, with `--release-file` for each of its files:

```
PS> dbdatakit service install --os fedora-coreos --os-version 45.20261118.3.1 --image .\fedora-coreos-45.20261118.3.1-hyperv.x86_64.vhdx `
      --host-settings .\vm-host.yaml --load-images .\images.tar --cpus 4 --memory-mib 8192 --data-gib 100
Made the VM dbdatakit in C:\ProgramData\DbDataKit\vm: fedora-coreos 45.20261118.3.1, 4 CPUs, 8192 MiB, a data disk of 100 GiB, the host's release 2026.12.20.0900.
Registered and started the service DbDataKit, writing to the Application event log as DbDataKit. `dbdatakit status` shows the services once they run.
```

With a zip that does not come from the package, give it and its files:

```
PS> dbdatakit service install --os fedora-coreos --os-version 45.20261118.3.1 --image .\fedora-coreos-45.20261118.3.1-hyperv.x86_64.vhdx `
      --release .\dbdatakit-v2026.12.20.0900-linux-x64.zip --release-file .\images.json --release-file .\SHA256SUMS --release-file .\release.sigstore.json `
      --host-settings .\vm-host.yaml --load-images .\images.tar
```

A folder with more than one release zip beside the program (a package copied over another) is refused: `<folder> holds 2 release zips (...); name the one to
install with --release.`

The install:

- gives the host's folder to SYSTEM and the Administrators group alone, since it holds the VM's disks and the key of the keeper's channel;
- makes the VM, unless the folder has one already: an install again keeps the VM and its data, and refuses the options of a new one;
- registers the service to start with Windows, as LocalSystem, which drives Hyper-V, binds the certificates in HTTP.sys and keeps the firewall
  rules, and registers the event-log source `DbDataKit`.

`dbdatakit service uninstall` stops and removes the service, the front's firewall rules and its certificate bindings. It keeps the VM and its data
in the host's folder. `scoop uninstall -g dbdatakit` runs it first, so removing the package leaves no service pointing at a program that is gone.

The service runs the program from Scoop's folder for the installed version, `C:\ProgramData\scoop\apps\dbdatakit\current`.
`scoop update -g dbdatakit` refuses to run while the service does (`The following instances of "dbdatakit" are still running`), so stop it first and
the update starts it again from the new version. An update run while the service runs fails and changes nothing, and the program is not
replaced behind a running service:

```
PS> Stop-Service DbDataKit
PS> scoop update -g dbdatakit
PS> Get-Service DbDataKit
Running  DbDataKit  DbDataKit
```

The VM and the host in it stay on the release they run until `dbdatakit upgrade --release` moves them ([Upgrade the host in the VM](#upgrade-the-host-in-the-vm));
the zip and the files the update puts beside the program are the release it moves them to.

### What the service does

The service depends on Hyper-V's `vmms` service, so Windows starts it after Hyper-V's VM management. When the service starts, it:

1. starts the VM, unless it runs already (Windows starts a VM that ran when it shut down a few seconds into its own start; the service takes
   that VM as started);
2. asks the host in the VM, through the keeper's channel, which services it runs, which ports they publish, and the keys of the front's header
   (`dbdatakit front show`; the keys are derived from each service's key, never the service's key itself). It asks again while the host in the
   VM starts, for up to five minutes;
3. starts the front on each published port, forwarding to the same port at the VM's address on the keeper's network, and makes the ports'
   firewall rules and certificate bindings.

While it runs, it asks the host in the VM for the keys again each minute, so a rotation of the master key reaches the front. It binds a renewed
certificate within an hour.

When the service stops, it stops the front, asks the guest to shut down and gives it two minutes. A VM still not off then is turned off once
its guest has shut down; a guest that still runs is left running, since turning it off would be a power cut of its disks, and Hyper-V shuts it
down with Windows ([Stopping the VM](vm-keeper.md#stopping-the-vm)). If Hyper-V has not turned the VM off after three minutes, the service
stops anyway and leaves the VM as Hyper-V has it. Its event-log entry says so, with what Hyper-V reports of the VM, and points at Hyper-V's own
logs (`Microsoft-Windows-Hyper-V-Worker-Admin` and `-VMMS-Admin`). A restart of Windows ends that state.

A host that fails to start ends the service with an error, and Windows starts it again after 5 seconds, then 15, then 60. For example, if the VM
cannot be started because Hyper-V refuses its settings, the event log has `Hyper-V refused setting the memory, processors and console of ... (32775).`
and the service runs again 5 seconds later.

On a restart of Windows the service starts with it. In the lab (a Windows Server 2025 VM with 14 GB under KVM, a keeper's VM of 4 CPUs and 4 GB), the
service was running 5 seconds after Windows had started, the VM booted, and the console, the Gateway and the Runner were healthy about 2 minutes after
the restart was issued, with nobody signed in to Windows. `Stop-Service DbDataKit` took 19 to 27 seconds: the guest shut itself down, its journal
ends with `Journal stopped` and the next boot recovers nothing, and the event log says `The VM dbdatakit shut down.` `dbdatakit service uninstall`
took 28 seconds.

The service writes what it does to the Application event log under the source `DbDataKit`:

```
PS> Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'DbDataKit' } -MaxEvents 5 | Format-Table TimeCreated, Message -Wrap
```

### Commands

On Windows, `dbdatakit` runs `service`, `serve`, `check`, `status` and `upgrade` itself, and [`vm`](vm-keeper.md#its-commands) as the keeper. It passes
every other command to the host in the VM through the keeper's channel and prints its answer: `logs`, `config show`, `join`, `key`, `state`,
`secret`, a service's own commands ([A service's own commands](#a-services-own-commands)) and the console's commands.

```
PS> dbdatakit status
vm         dbdatakit, running, fedora-coreos 45.20261118.3.1, the host's release 2026.12.20.0900, in C:\ProgramData\DbDataKit\vm
console    running, healthy
gateway    running, healthy
runner     running, healthy
PS> dbdatakit logs gateway --lines 20
```

A command that asks for a passphrase or a password asks it here, without echo, and passes it to the host in the VM on its standard input:
`key export` and `key import`, `state password`, `state logins --admin`, `join --token -`, and the `secret` commands of the console and of each
service (`runner secret set ...`). A single-use join
token may be given on the command line.

### Upgrade the host in the VM

There are two ways to upgrade the suite on Windows. Both move the host in the VM to the release's host image by a handover
([A handover](#a-handover)) and the services to the release's images, with a way back that returns both:

- From the console ([Upgrade from the console](#upgrade-from-the-console)): the host in the VM fetches the release from its `releases` address.
  Use it when the VM reaches the releases address and the registry.
- With `dbdatakit upgrade --release` on Windows: the release's files and image archives are on this machine, and go into the VM on a seed disk.
  The VM needs no access to the releases address or to a registry. Use it on a machine without that access.

`dbdatakit upgrade --release` runs with the service stopped. It shuts the VM down, writes a new seed disk with the release's files and image
archives, and starts the VM. The seed loads the images and leaves the release for the host, which applies it at its start: it upgrades the services
with a way back, as the work of a handover to the release's host image ([Upgrading the host's release](vm-keeper.md#upgrading-the-hosts-release)).
The command waits for the host's outcome, prints the seed's output and the host's, and leaves the VM running; start the service again, and it
serves the VM that runs:

```
PS> Stop-Service DbDataKit
PS> dbdatakit upgrade --release .\dbdatakit-v2026.12.21.0900-linux-x64.zip --release-file .\images.json --release-file .\SHA256SUMS `
      --release-file .\release.sigstore.json --load-images .\images.tar
The VM dbdatakit shuts down, and starts again on a seed disk of release 2026.12.21.0900; the host in it applies the release by an upgrade and a handover. This takes a few minutes.
loading the images of images.tar
putting the files of release 2026.12.21.0900 in /etc/dbdatakit/releases/2026.12.21.0900
the host applies release 2026.12.21.0900 at its start, by an upgrade and a handover to ghcr.io/example/dbdatakit-host@sha256:7d2e...
...
Upgraded the host in the VM dbdatakit from release 2026.12.20.0900 to 2026.12.21.0900: the host moved to the release's host image by a handover, and its services to the release's images, with a way back. `dbdatakit upgrade rollback` goes back. The VM runs; start the service: Start-Service DbDataKit
PS> Start-Service DbDataKit
```

`images.json`, `SHA256SUMS` and `release.sigstore.json` are the release's files; `images.json` names the host image. Before the VM shuts down,
`dbdatakit upgrade` checks the zip and each file as `install.sh` does: the attestation names each of them, and `SHA256SUMS` lists each with its
hash. A release that does not check changes nothing. The host in the VM then checks `images.json` and the images as `upgrade --images` does on any
machine ([Signed releases](#signed-releases)). `--load-images` names archives made with `docker save` of the images `images.json` names, the host
image among them; an image the VM holds already needs no archive. The zip names the release's version; the VM runs no program from it.
Without `--gvisor` the upgrade takes gVisor's archive beside the program, which the Scoop package keeps current, and the seed puts it in the VM in
place of the gVisor of before; with neither, the VM keeps its gVisor ([gVisor](vm-keeper.md#gvisor)).

`dbdatakit upgrade rollback` goes back, also with the service stopped: it starts the VM and asks the host in it, through the keeper's channel, for
`upgrade rollback`. The host stops the services, puts the state and the host folders of before back, and hands over to the host image of before,
which starts the services on their images of before. For a state database on another server, `--admin <login>` names its administrator, and the
command asks for the password. Keep the upgrade from the console's Bindings page ("What the host runs", Keep the upgrade); `dbdatakit upgrade
finish` is refused on Windows and says so.

```
PS> Stop-Service DbDataKit
PS> dbdatakit upgrade rollback
The host in the VM dbdatakit rolls back, and hands over to its host image of before.
...
Rolled the host in the VM dbdatakit back from release 2026.12.21.0900 to 2026.12.20.0900. The VM runs; start the service: Start-Service DbDataKit
PS> Start-Service DbDataKit
```

What the commands refuse:

- The service runs: `the service DbDataKit runs; stop it first (Stop-Service DbDataKit), then run the command again.`
- `--images`: on Windows, the release goes in with `--release` and its files.
- A release whose `images.json` names no host image: `... names no host image (images.host), which the VM runs the host from.`
- The release the VM runs already, and a VM an earlier keeper made, which needs to be made again
  ([What the keeper refuses](vm-keeper.md#what-the-keeper-refuses)).
- A guest that does not shut down: the command stops before the seed disk changes, as `vm stop` without `--force` does.

When the upgrade fails in the VM, the host rolls back what it changed, the release's host image does not take over, and the host runs on as it
was. The command prints the seed's output with the reason and exits with 1.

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

### SELinux

On a machine that enforces SELinux (Fedora, Fedora CoreOS, Red Hat Enterprise Linux), a container may write only files labelled for containers. The
host asks the platform to set these labels when it starts a container:

- each service's host folder is mounted with `Z`: the platform labels it for that one container, so the service can write its settings and logs
  and no other container can read them;
- the relay folder is mounted read-only with `z`: the label every container may read, since each service container and each sandboxed run uses it.

Where SELinux is off, the platform ignores both. Without them, a service on such a machine stops at its start with `Access to the path
'/data/...' is denied`.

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

Before it starts the services, the host removes what is left of the sandboxed runs of its last start: each run's container and volume, and the
shared volumes ("Sandboxed runs"). The Runner and the Workspace share their files again for their next runs. A failure to remove them stops the
start.

## Joining the services

The host joins every service it starts to the console that runs on the same machine. Nobody types a `pair` command:

1. The host starts the console first. Before it starts the Gateway, the Runner or the Workspace, it waits until the console's health check passes,
   for up to 3 minutes.
2. The host asks the console whether it lists the service, by running `dbdatakit-console instance list` in the console's container as the console's
   account. The host looks for the service's instance id, which the service makes at its first start and tells with `dbdatakit-runner server id`
   in its container. A server listed at an address that names the service, such as `https://runner:7840`, under another id is another machine's
   Runner and does not count. A service that has not started yet has no id, so the console does not list it.
3. When the console does not list the service, the host runs `dbdatakit-console setup invite runner --url https://console:7800 --minutes 15` in the
   console's container, with `--group <group>` for a Runner whose group is not `main`. The console makes a single-use join token and answers with
   the join request that spends it.
4. The host writes the request as `join-request.yaml` into the service's host folder (`/etc/dbdatakit/runner/join-request.yaml`), owned by the
   service's account and readable by it alone, and starts the service.
5. At its start the service joins the console at `https://console:7802`, the console's listener for trusted suite peers in its container on their shared
   network, and deletes the
   request. The console calls the service back at its container's host name and lists it as ready.

```
info: DbDataKit.Host.ServiceHost[0] The host started the console (sha256:5b1f…) in the container dbdatakit-console.
info: DbDataKit.Host.ServiceHost[0] The host wrote the runner's join request into /etc/dbdatakit/runner; the runner joins the console at https://console:7802 at its start.
info: DbDataKit.Host.ServiceHost[0] The host started the runner (sha256:9c1e…) in the container dbdatakit-runner.

$ sudo dbdatakit console instance list
runner  https://runner:7840  dbdatakit-runner 0.9.0  ready  id runner-0f3c9a…
```

The console's audit records each token the host has the console make as `server.invite`, made by `dbdatakit-console (command line)`.

What the host does before each start of a service, including a start after a crash:

- The console lists the service's id: nothing, wherever the console lists it now. A service that has joined keeps its join through restarts.
- The host does not know the service's id yet, because the host service itself started again since it last asked: the host starts the service,
  asks its id once it runs, and when the console does not list it, writes a request and starts the service again so it joins. A container made
  again, at an upgrade or after a change of its settings, gets a request before its start, and the service joins again under the id it has and
  the suite certificate it serves ([Joining](suite-trust.md#joining)).
- A join request the host wrote less than 15 minutes ago is still in the service's host folder: the host leaves it for the service to take.
- A join request is older than 15 minutes: its token has ended, so the host has the console make a new one and replaces the request.
- The console runs on another machine and `dbdatakit join` wrote it into the settings: the host asks that console for the service's token
  ([Joining a console on another machine](#joining-a-console-on-another-machine)).
- No console runs on this machine and the settings name none: the host does not join the service. Join the machine with `dbdatakit join`.
- The console has not passed its health check within the 3 minutes, or its command fails: the host starts the service without a request and logs
  why. Every `watch_seconds` it tries again; once the console makes the request, the host starts the service again so it joins.

A join that the console refuses stops the service at its join step, and the service's startup-failure file in its host folder says what the console
answered. The host starts the service again with its usual wait, and replaces the request once its token has ended.

A service in a container the host started does not run `pair`: the command refuses there and names `dbdatakit join`, because the host joins its
services.

## Joining a console on another machine

A machine whose host service runs a Gateway, a Runner or a Workspace, and no console, joins a console on another machine once, with one command.
After that the host joins each service at its start, and a service added to `services` later joins at the host's next start with no command. A new
machine needs no other step: [the install runs the command](#installing-a-machine-that-joins-a-console) before the host's first start.

1. On the console's machine, an administrator makes one single-use token for the machine's services, on the Servers page (Add a server, "A
   machine's services") or on the command line. The token names the machine (`--machine`: the name or address the console calls its services
   at), each service the machine may join, a Gateway's or a Runner's group after a colon, and the role ceiling the console gets on each:

   ```
   $ sudo dbdatakit setup invite host runner:eu gateway --machine runner-1.example.com --url https://console.example.com:7800
   Run this on runner-1.example.com, as root, before 2026-12-19 10:15:00Z. It works once, and lets the machine join runner (group eu), gateway:
       sudo dbdatakit join --console https://console.example.com:7802 --token k7d2mq4x5vbn6r3ta2wq4zj7pa --suite-root sha256:3f0c… --machine runner-1.example.com
   ```

   The console's own container runs it as `dbdatakit-console setup invite host`. `--role` sets the ceiling (admin by default) and `--minutes` how long
   the token works (15 by default). A machine that runs no service and holds only a zone's vault node joins with a token that names no service,
   `setup invite host --machine <name>` with no service: its host gets its suite certificate and the policy, and runs the node the policy places there.
2. On the other machine, root runs the command. It joins the services that `services` names, or, on a machine whose host has started no service
   and whose settings are the install's (all four services, no `console:` section), the services the token names, which it writes into `services`
   ([below](#installing-a-machine-that-joins-a-console)). Once the command has run, the token is spent, so a shell
   history that keeps it keeps nothing of use. To keep it out of the history anyway, give `--token -`: the command asks for the token without
   echo, or reads the first line piped in:

   ```
   $ sudo dbdatakit join --console https://console.example.com:7802 --token k7d2mq4x5vbn6r3ta2wq4zj7pa --suite-root sha256:3f0c… --machine runner-1.example.com
   This machine joined the console dbdatakit console at https://console.example.com:7802 as runner-1.example.com; it may join runner (group eu), gateway. /etc/dbdatakit/host.yaml names the console now.
   The host read /etc/dbdatakit/host.yaml again and starts the services from it.
   ```

   The command reads the suite's root from the console and keeps it only when its fingerprint is the one in the command. It then spends the token
   for every service the settings name, over TLS that takes only a console certificate chaining to that root, and writes the `console:` section
   into the settings. The console also issues the host its suite certificate ([suite-trust.md](suite-trust.md#a-trusted-suite-peers-certificate)), which the
   host keeps in `host-keys/suite`. `--machine` names the name or address the console calls this machine's services at, which must be the machine the token names; without it, the
   machine's full host name. The host's certificate carries the token's name ([suite-trust.md](suite-trust.md#a-machines-name)). The
   running host reads its settings again, and each service joins at its start. A host with other settings and folders, such as `join --settings
   /etc/dbdatakit/test/host.yaml` next to the host of `/etc/dbdatakit/host.yaml`, is not the running one: the command leaves the running host's
   services as they are and says to start the host of the other file.
3. At each start of a service, the host asks the console for that service's join token, signed with the machine's key, and writes the join request
   into the service's host folder as it does for a console on the same machine. The request names the address the console calls the service back
   at: the machine at the service's port, such as `https://runner-1.example.com:7840`. A service the console lists already at that address gets no
   token. A service the console lists at another address, a further instance of a group or one whose machine moved, gets one and joins from this
   address, which the console adds to its group ([install.md](install.md#joining-the-console), "Which instance of a group the console calls").

The machine's key is an Ed25519 key the host makes at the first join, in `host-keys/machine` beside the master key and kept the same way (a file
only root reads, or sealed to the TPM with `master_key: tpm`). The console records the machine by the public half. A rotation of the master key
leaves the machine's key as it is. The key is why the machine needs only one command: the join token stays single-use, `host.yaml` holds nothing
secret, and a service added to `services:` later asks the console for a 15-minute token of its own, signed with the key, but only for a service
the machine's token named.

What the console refuses, with what `dbdatakit join` prints:

- A token used already: `The join token was already used. Make a new command on the console (dbdatakit-console setup invite host).`
- A token past its time: `The join token expired at 2026-12-19 10:15:00Z.`, with the same advice.
- A token made for one server, such as `setup invite runner`: `The join token was made for a runner, not for a machine's services.`
- Another machine than the token names: `The join token was made for the machine runner-1.example.com, and this host joins as
  runner-2.example.com.` The token is not spent: run the command as the console printed it, or make a command for this machine.
- A machine that holds a host's certificate already, joined before and not forgotten: `the machine runner-1.example.com holds a host's
  certificate already (...): forget the machine first (sudo dbdatakit host forget runner-1.example.com on the console's machine), which revokes
  it`. The console spent the token before the signer refused, so the message ends `The token is spent: forget the machine, then make a new
  command and run it.`
- A machine's token from an older release, which names no machine: `The join token names no machine`, with the advice to make a new command.
- A service in the settings that the token does not name, or a Runner of another group: `The console refused: the workspace is not among the
  services the token names (runner (group eu), gateway).` Nothing is spent: change `services`, or make a token that names what the machine runs.
- An address that gives another suite's root: the command sends nothing and names both fingerprints.

A console that runs on Windows, in the VM keeper's VM, is reached through [the Windows front](#the-windows-front). The front passes the console's
listener for trusted suite peers (7802) through unopened, as it passes 7822, 7840 and 7860, so a joining machine sees the console's own suite certificate. The
join pins the suite's root, so a renewed certificate of the front or of the console never breaks a machine's join.

The join refuses before it sends anything when the settings run a console themselves (`services.console`, on a machine whose host has started a
service or whose list you changed), or name another console in their `console:` section; to move a machine to another console, forget it on the
first one, remove the section and run the new command.

A machine's token for a service is also refused when the service is not one the machine's token named, when the machine was forgotten, and when
the machine's clock is more than 5 minutes from the console's. The host then logs the console's answer and asks again every `watch_seconds`.

The console lists the machines that joined and forgets one on its command line only; the Servers page lists each service once it has joined. A forgotten machine gets no more tokens; the services that joined
stay listed until `instance remove`:

```
$ sudo dbdatakit host list
h-4f2a9c01b7e3  runner-1.example.com  runner:eu, gateway  joined 2026-12-19 10:02:11Z with a token of Ada
$ sudo dbdatakit host forget runner-1.example.com
Forgot the machine runner-1.example.com (h-4f2a9c01b7e3): its host gets no more join tokens. Its services stay listed until 'instance remove'.
```

The console's audit records each machine's join as `host.join`, each refused request for a service's token as `host.token`, and each machine
forgotten as `host.forget`; the token's value is never in it.

With `network: gateway`, the console's address and port are on the list of every service that joins it, beside the service's own outbound list.

### Installing a machine that joins a console

The install runs the join itself, once the host's image is in place and before the host's first start. Give the command the console printed
after `--`, from `join` on. A token given as `--token -` is read from the install's standard input, or typed at the terminal when the script itself
came on standard input (`curl ... | sudo bash -s --`):

```
$ sudo dbdatakit setup invite host runner:eu --machine runner-1.example.com --url https://console.example.com:7800
    sudo dbdatakit join --console https://console.example.com:7802 --token k7d2mq4x5vbn6r3ta2wq4zj7pa --suite-root sha256:3f0c… --machine runner-1.example.com

$ echo k7d2mq4x5vbn6r3ta2wq4zj7pa | sudo ./install.sh --system -- join --console https://console.example.com:7802 --token - \
      --suite-root sha256:3f0c… --machine runner-1.example.com
```

Nothing is edited on the new machine. The install writes `host.yaml` with all four services, the join replaces the `services:` block with the services
the token names, here the Runner of group `eu` alone, and the install then starts the host. No console starts on the machine.

- The settings keep each service's image and its `publish` line, and a Runner gets the token's group. A token that names no service (a machine that
  only holds a zone's vault node) leaves no `services:` line.
- When the install writes `host.yaml`, the host starts no service until the join succeeds, whoever starts it: the install puts a mark
  (`join-pending`) in the host's folders, which the join removes, and `dbdatakit status` says the machine has a join to make. A state
  container the settings name runs meanwhile, on no network, as it does on a machine whose token names no service. To run the listed services
  with no join, delete the file and restart the host's container (`docker restart dbdatakit`, or `podman restart dbdatakit` on Podman): the host reads the mark when it starts.
  When `host.yaml` was there before the install, no mark is written, and a host started after a refused join runs the services the file lists.
- A refused join ends the install with the console's message and no host container. Make a new command on the console and run the install again
  with it after `--`.
- The words after `--` go to the host as they are. The install refuses any command but `join`, and refuses them over a host that runs already: a
  running machine joins with `dbdatakit join`.

On Windows, `dbdatakit service install ... -- join ...` does the same, for a new VM: it marks the VM's host as having a join to make, starts the
VM, waits for the host in it and runs the command there. A refused join shuts the VM down and leaves the Windows service registered and not
started; run `Start-Service DbDataKit` and `dbdatakit join` with a new command. When the host in the VM is not ready in time, `service install`
ends before it registers the service and leaves the VM running, and it refuses `-- join` for a VM that is there already: run
`dbdatakit service install` again with no `-- join` and none of the options of a new VM, then `dbdatakit join` with a new command.
`dbdatakit vm create ... -- join ...` does the same as the install on Linux ([vm-keeper.md](vm-keeper.md#a-machine-that-joins-a-console)).

### The host's suite key

The host keeps the key of its suite certificate, together with that certificate, in `/etc/dbdatakit/host-keys/suite/key.json`, wrapped under its
[master key](#the-key-of-each-service) in the same way as the [vault node's keys](#the-vault-node). The folder holds no readable private key. With
`master_key: tpm`, a copy of the disk or of the folder therefore cannot sign as this host: the key opens only with that master key: on the machine
whose TPM sealed it, or where its export is imported. A [rotation of the master key](#rotating-the-master-key) wraps the suite key again under the new one. A host that imports another master
key after it joined cannot open its suite key. Its `policy` and `renewal` links fail with a message naming `key.json`. Import the master key it
was wrapped under again (`dbdatakit key import`), or delete `key.json` and `certificate.pem` and join again: forget the machine first (`sudo dbdatakit host forget <machine>` on the console's machine), which revokes its certificate; the host of the console's
machine then joins by itself, and another machine runs a new join command.

A host that finds a plain `suite/key.pem` does not start, and `dbdatakit join` refuses before it spends the token:

```
/etc/dbdatakit/host-keys/suite/key.pem is a suite key in a plain file, which this host does not use: it keeps the key wrapped under its master key.
Join again: delete /etc/dbdatakit/host-keys/suite/key.pem and /etc/dbdatakit/host-keys/suite/certificate.pem. ...
```

To join again, delete both files and forget the machine first (`sudo dbdatakit host forget <machine>` on the console's machine), which revokes its certificate; the host of the console's
machine then joins by itself, and another machine runs a new join command.

### The host's links

A host that joined a console keeps its suite certificate and the hosts' part of the policy fresh, as every trusted suite peer does
([suite-trust.md](suite-trust.md#link-health)), and records its links to the console, `policy` and `renewal`, in `host-keys/suite/links.json`, with `raft`, `snapshot` and `vault-rules` on a machine that runs a zone's OpenBao node ([vaults.md](vaults.md)). The host of the console's machine also gives them to the console with its health.
`dbdatakit status` reads that file and prints a line for each link: when it last worked and its deadline, or what Monitoring says of it once it has
failed for an hour or is within a day of its deadline:

```
link       warning: renewal (https://console.example.com:7802): failing for 3 hours (last failure: network, Connection refused); last worked at 2026-12-21 10:00:00Z; its deadline is at 2027-01-20 10:00:00Z.
```

A host that has joined no console prints no link.

### A machine that cannot reach the console

A machine whose services cannot reach the console takes the suite's policy from a file. On the console's machine, `dbdatakit signer export-policy
<part> <file>` writes the part of a group (`runner/eu`) or the hosts' part (`host`); on the machine, root runs `dbdatakit policy import <file>`:

```
$ sudo dbdatakit policy import /etc/dbdatakit/runner-eu.json
The part for runner/eu is imported: number 42, issued 2026-12-22 10:00:00Z. The services of runner/eu on this machine take it at their next check, within ten minutes, unless they hold a newer one.
```

The host checks the file against the suite's root it holds and keeps it in `host-keys/suite/imported/`, one file a part; each service asks for its
own group's part with the host API call `policy`. A part signed by another suite, the whole policy and a part older than the one kept are refused,
naming the file. On Windows, the host service reads the file and passes it to the host in the keeper's VM
([suite-trust.md](suite-trust.md#a-peer-that-cannot-reach-the-console)).

## The state database

The `state:` section of the host's settings names one SQL Server or PostgreSQL database for every service of the machine. Each service connects
to it with a login of its own and keeps its tables in schemas of its own ([state-logins.md](state-logins.md)). The database is one of two kinds:

- A PostgreSQL container the host starts (`state.image`). The host makes each service's login and its password. Nobody types a password. Choose it
  for a machine that keeps the suite's state on the machine itself.
- An external SQL Server or PostgreSQL server (`state.connection`). The host makes each service's login through an administrator's login it is
  given for one command, or the administrator makes the logins and gives each password once to the host. Choose it to keep the state on a server
  that has its own backups and monitoring.

Each login is named after its service: `dbdatakit_console`, `dbdatakit_gateway_main`, `dbdatakit_runner_main` and `dbdatakit_workspace_main`. A
Runner's login names its group instead of `main` when its entry names one ([A Runner's group](#a-runners-group)), such as `dbdatakit_runner_eu`.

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
`host.yaml` in the settings folder of the host service (`dbdatakit`) on `db-01`: `state.connection` (line 12) has a password in it (password=...), and a password is never written in the host's
settings. Remove it: each service reads its login's password from its own secret store, as the secret dbdatakit:server:state:host.
```

When the password is not stored within the 3 minutes, the service stops at its state step, and its startup-failure file names the secret it could
not read. The host starts it again with its usual wait.

The password belongs to the service, so the secrets screens and the secrets API leave it out, as they leave out the password of the service's own
certificate ([install.md](install.md#the-servers-own-certificate)). A service's secrets overview does not list a name under
`dbdatakit:server:state:`, and the Runner's `PUT` and `DELETE /api/v1/secrets/<name>` refuse one with 409 and record the refusal in its audit. The
answer names the two ways to change the password: `dbdatakit state reset <service>` on the host, or `<program> secret set <name>` on the
service's machine.

### A state container the host starts

```yaml
state:
  engine: postgres
  image: postgres@sha256:<digest>
```

The install writes this section with the release's PostgreSQL image, unless it is given `--state-database none` ([Install it on
Linux](#install-it-on-linux)).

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

1. The login is in the database, the service's store holds `dbdatakit:server:state:host`, and the store holds no
   `dbdatakit:server:state:host-changing`: nothing changes.
2. Otherwise the host makes a new password of 32 random bytes and gives it to both, in four steps, each by running the service's `secret`
   command in its container:
   1. It writes `dbdatakit:server:state:host-changing` into the service's store. This secret holds no password; it says a change has started.
   2. It sets the password on the login, making the login when it is new and letting it create its schemas in `dbdatakit`.
   3. It stores the password as `dbdatakit:server:state:host`, piped into `secret set dbdatakit:server:state:host`.
   4. It deletes `dbdatakit:server:state:host-changing`.

The login and the store are two places, and the host cannot write both at once. When the change stops partway, for example because the container
or the host service stopped between steps 2 and 3, `dbdatakit:server:state:host-changing` stays in the store. At the service's next start the host
finds it and makes the change again with a new password, so the service opens its state without a `dbdatakit state reset`. When step 1 fails, the
host leaves the login as it was.

The host keeps no copy of a password. The login is given the password as its SCRAM verifier, so the password itself never reaches the database or
its log. A service whose volume was replaced gets a new password the same way at its next start.

```
info: DbDataKit.Host.ServiceHost[0] The host started the state database (ghcr.io/example/dbdatakit-state@sha256:2a3f…) in the container dbdatakit-state.
info: DbDataKit.Host.ServiceHost[0] The host started the runner (sha256:9c1e…) in the container dbdatakit-runner.
info: DbDataKit.Host.ServiceHost[0] The host made the runner's login dbdatakit_runner_main in the state database and stored its password in the runner's own store.
```

When a step fails, for example because the service's store cannot open its key yet, the host writes why and tries again every `watch_seconds`:

```
warn: DbDataKit.Host.ServiceHost[0] The host could not make the runner's login dbdatakit_runner_main: the host could not write to the runner's store, so the login dbdatakit_runner_main keeps its password: ...
```

The login and the store can stop holding the same password, for example when someone changes one of them by hand. The service then stops at its
state step with "password authentication failed", and the host starts it again and again. `dbdatakit state reset <service>` puts them back in one
step:

1. It stops the service's container.
2. It starts a short-lived container, `dbdatakit-<service>-state-reset`, from the service's image, with the service's host folder, volume and
   endpoint and no network. That container runs nothing of the service, so the service's restarts cannot cut the next step short.
3. It makes a new password, sets it on the login, and stores it in the service's store through the short-lived container, as at the first start.
4. It removes the short-lived container and starts the service, which reads the new password from its store.

```
$ sudo dbdatakit state reset runner
The runner's login dbdatakit_runner_main has a new password, stored in the runner's own store as dbdatakit:server:state:host, and the runner starts again with it.
```

Run it while the host service runs: the service reaches its store's key through the host service once it starts again. While the reset works on
the service, the host service's watch leaves that service alone ([Commands that stop a service](#commands-that-stop-a-service)). A short-lived
container that an interrupted reset left behind is removed the next time the host service starts. On an external server the reset needs an administrator's login
([An external server](#an-external-server)).
`dbdatakit status` lists the state container on a line of its own:

```
$ dbdatakit status
console    running, healthy
runner     running, healthy
state      running
```

### An external server

The database must be on the server before the services start. The administrator gives each service its login in one of two ways:

- The host makes the logins through an administrator's login of the server. Choose it when you can give the host such a login for one command.
- The administrator makes the logins with the statements the host prints, and gives each password once to the host. Choose it when the server's
  administrators make every login themselves.

#### The host makes the logins

Start the host service. Each service writes its `state:` section and waits for its password. Then run `dbdatakit state logins` with an
administrator's login. The host asks for its password, which is typed without echo (a script pipes it in instead), and keeps it only in memory
while the command runs:

```
$ sudo dbdatakit state logins --admin dbadmin
Password of dbadmin:
runner     dbdatakit_runner_main: made on the server, with a new password stored in the runner's own store as dbdatakit:server:state:host.
```

For each service the host runs, or only the one named (`dbdatakit state logins runner --admin dbadmin`), the host:

1. Makes a new password of 32 random bytes.
2. Makes the service's login on the server when it is missing, sets the password on it, and lets it create its schemas in the database: on
   PostgreSQL `CREATE ROLE`, `ALTER ROLE ... PASSWORD` with the password's SCRAM verifier, so the password itself never reaches the server, and
   `GRANT CREATE ON DATABASE`; on SQL Server `CREATE LOGIN` or `ALTER LOGIN`, then `CREATE USER` (or `ALTER USER ... WITH LOGIN` for a user that is
   there) and `GRANT CREATE SCHEMA, CREATE TABLE` in the database.
3. Stores the password in the service's own store, as `state password` does below.

A service whose login is on the server and whose running container's store holds its password keeps both, so the command can be run again after
adding a service:

```
runner     dbdatakit_runner_main: kept; the runner's store holds its password.
```

The administrator's login needs these rights:

- PostgreSQL: `CREATEROLE` and the right to grant on the state database (its owner), or a superuser.
- SQL Server: `securityadmin` on the server, and `db_owner` in the state database (or `db_securityadmin` and `db_accessadmin`).

The command changes nothing on the server while the service has no container yet, since its store would have nowhere to take the password: start
the host service first. A database that is not on the server, or an administrator's login the server refuses, stops that service's login with the
server's answer. The exit code is 1 when one service's login was not made.

`dbdatakit state reset <service> --admin dbadmin` gives a login a new password the same way when the login and the store no longer agree: it stops
the service, stores the new password from the short-lived container `dbdatakit-<service>-state-reset` ([A state container the host
starts](#a-state-container-the-host-starts)), and starts the service again.

#### The administrator makes the logins

`dbdatakit state grants` prints, for each service the host runs, the statements that make its login and let it create its schemas in that
database:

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

Then start the host service. Each service writes its `state:` section and waits for its password. Give each password once to the host. It asks for
the password twice, without echo, since a mistyped one would keep the service from signing in; a script pipes it in instead:

```
$ sudo dbdatakit state password runner
Password of the runner's state login:
Confirm password:
Stored the password of the runner's login dbdatakit_runner_main in the runner's own store, as dbdatakit:server:state:host.
```

The host stores it by running the Runner's `secret set dbdatakit:server:state:host` in the Runner's container, with the password piped in, where the waiting Runner takes
it at once. A Runner that keeps stopping at its state step, for example after its password was changed on the server, is not running when the
command comes: the host then stops it, stores the password from `dbdatakit-runner-state-reset`, a short-lived container of the Runner's image with
its host folder, volume and endpoint and no network, removes that container and starts the Runner. With `state.image`, `state logins`, `state grants`
and `state password` refuse to run, since the host makes the logins and their passwords itself; `dbdatakit state reset` gives such a login a new
password.

## The vault node

A machine can hold an OpenBao node of a zone, where the suite keeps the secrets of that zone ([vaults.md](vaults.md)). Two things decide whether
the host runs one:

- The settings file names the release's OpenBao image. The install writes it when the release carries one:

  ```yaml
  vault:
    image: ghcr.io/<owner>/dbdatakit-vault@sha256:<digest>
  ```

- The trust policy places a node on the machine ([vaults.md](vaults.md#a-zones-vault)). The host reads the policy it holds from the console and
  looks for its machine among the zones' nodes, by the name the machine joined the console with. The console's machine runs a node only where the
  policy names it, as any other machine; setup names it for the zone of a policy that names no zones when the host of that machine first joins.

The host takes the rest from the policy: the zone, the node's name and the address the other nodes and the services reach it at (both the
machine's name), the other nodes of the zone, and whether the node votes. For example, with this zone in the policy, the host of
`runner-2.example.com` runs a voting node of the zone `work` that joins the nodes of `runner-1.example.com` and `runner-3.example.com`:

```yaml
zones:
  - name: work
    groups: [runner/eu]
    vault:
      nodes:
        - machine: runner-1.example.com
        - machine: runner-2.example.com
        - machine: runner-3.example.com
```

The host fetches the policy every 10 minutes, so a node added to a zone starts within 10 minutes. When the policy changes the zone's other nodes,
the host makes the node's container again with the new peers, and keeps its volume. It does the same when a new release of the host configures
the node otherwise: the container's fingerprint covers the node's configuration, so the node restarts once on the new one, unseals itself and
rejoins its cluster. When the policy no longer places a node on the machine, the host
removes the node's container and keeps its volume, and the reconciler of another machine of the zone removes the node from the cluster
([vaults.md](vaults.md#a-node-that-leaves-the-zone)):

```
warn: DbDataKit.Host.ServiceHost[0] The host removes the vault node's container dbdatakit-vault: the trust policy places no zone's OpenBao node on this machine (runner-2.example.com). Its volume dbdatakit-vault is kept. If the zone keeps other nodes, its cluster removes this one, and the machine rejoins only with an empty volume: remove this one (`docker volume rm dbdatakit-vault`) before the policy places the machine in the zone again.
```

A host that holds no policy yet, or no suite certificate, runs no node, and its log says why.

The node's container (`dbdatakit-vault`) publishes OpenBao's API on port 8200 and its cluster port on 8201 of the machine's addresses. It has the
same fixed options as a service container: a read-only root, no capability, no new privilege, and no variable from the host. Its Raft files are in
its volume (`dbdatakit-vault`); nothing else of it is on a disk.

The node's secrets never reach a disk in the clear. The host keeps the zone's seal key and the node's certificate key in its key folder, wrapped under
its master key (`vault-seal.json`, `vault-node.json`, the zone's reconciler certificate key `vault-reconciler.json` ([vaults.md](vaults.md#the-zones-rules)), and on the zone's first node the cluster's recovery key, `vault-recovery.json`). The container starts with an empty in-memory folder and waits. The host then writes the node's
configuration, the seal key, the node's certificate and key and the zone's authority into that folder through standard input, and the server starts
on them. Each file is written by a command that reads exactly the file's length; one that has not ended after 30 seconds fails, and the host
gives the files again at its next look rather than wait. The node unseals itself with the seal key (OpenBao's static seal), so no person types a key. When the container stops and starts again, its
in-memory folder is empty, and it waits until the host gives it the files again at its next look.

For example, after a power cut the host starts, starts the node, gives it its files, and the node unseals and answers; the services on the machine
then read their secrets from it.

OpenBao's configuration of the node:

- Raft storage, joining the zone's other nodes at their API addresses, checked against the zone's authority.
- A TLS listener with the node's certificate, which takes only a caller that presents a certificate issued under the suite's root: the host as its
  node, the other nodes of the zone, and the services that read secrets. Any other caller is refused at the TLS handshake, so no program on the
  network can initialise the cluster before the host does ([vaults.md](vaults.md#setting-up-the-cluster)).
- The static seal reading the seal key from the in-memory folder.
- A file audit device writing to the folder `audit` of the volume, which the API cannot turn off ([vaults.md](vaults.md#the-audit-log)).
- No user interface.

The host asks the console for the node's certificate of the kind `vault`, and renews it
([vaults.md](vaults.md#the-nodes-certificate)). It gets the zone's seal key the same way, and gives it to the other hosts of the cluster
([vaults.md](vaults.md#the-seal-key)). The host of the zone's first node initialises the cluster
([vaults.md](vaults.md#setting-up-the-cluster)), and refuses a cluster it finds initialised by someone else, or a node that no longer holds the
cluster it set up: it writes no rules into it, `dbdatakit status` on the first node's machine prints it as an error, and the console's
Monitoring shows it when that machine is the console's ([vaults.md](vaults.md#a-cluster-someone-else-initialised),
[vaults.md](vaults.md#a-node-that-lost-its-cluster)). After a node lost its volume, a person restores a snapshot or runs `dbdatakit vault reset`
on the first node's machine to set the cluster up again with no secrets. The host signs in to the cluster with its node's certificate only to read the cluster's health and
take its snapshots, and that sign-in cannot read a secret or change a rule ([vaults.md](vaults.md#what-a-node-may-do-when-it-signs-in)). A host that holds no seal key of the zone, or no certificate for the node, does not start the
node, and its log says which is missing.

`dbdatakit status` lists the node beside the services, with its image and whether its container runs, and `dbdatakit logs vault` shows its output.

The host looks at its zone's cluster every 10 minutes as the node, and keeps a snapshot of it each day in the folder `vault.backup_directory`
names. Both are links of the host, `raft` and `snapshot`, beside `vault-rules` for the zone's rules it writes, which `dbdatakit status` prints and the console's Monitoring shows for the host of the
console's machine ([vaults.md](vaults.md#the-clusters-health-in-monitoring), [Snapshots of the cluster](vaults.md#snapshots-of-the-cluster)).
The host's container mounts the snapshots' folder at the same path, as it mounts the signer's copies.

The node's configuration also declares a file audit device, so the node records every request it answers on its volume. The host looks at the log
each minute. Once a day it renames the file; it removes files past the days the console's settings keep, warns before the volume fills, and sends
the copy to a syslog server when one is named ([vaults.md](vaults.md#the-audit-log)). It keeps those settings, the day of the last rotation and how
far the copy has come in `vault-audit.json` in its folder.

## The host of the console's machine

The host of the machine that runs the console holds a suite certificate of its own, as a host that joined a console on another machine does
([Joining a console on another machine](#joining-a-console-on-another-machine)). Nobody types a command for it:

1. Once the console's container runs and passes its health check, a host that holds no suite certificate runs `dbdatakit-console setup invite host
   --machine <the machine's full host name> --vault-node` in the console's container. The console makes a token for that machine that names no
   service. When the trust policy names no zones and no vault yet, it also names the machine there as the machine of the OpenBao node of zone
   `main` ([vaults.md](vaults.md#a-zones-vault)), so the policy the join brings back places that node on this machine.
2. The host joins the console with that token at the console's listener for peers on the machine's loopback address (`https://127.0.0.1:7802`),
   under the machine's full host name. The console issues the host its certificate and gives it the policy. The host keeps both in
   `host-keys/suite`.
3. Every 10 minutes the host fetches the policy and renews its certificate when it is due, as every trusted suite peer does
   ([suite-trust.md](suite-trust.md#on-each-trusted-suite-peer)). The host gives its links to the console with its health, and the console's
   Monitoring shows them on the console's rows ([The host API](#the-host-api)).

The host reaches the console's listener for peers at the port the console publishes, so keep 7802 in `services.console.publish`. The services beside
the console keep joining it as before, each with a token the host has the console make for it ([Joining the services](#joining-the-services)).

The console lists the machine with `dbdatakit host list`, under its full host name. A zone that places one of its nodes on the console's machine
names it by that name ([vaults.md](vaults.md#a-zones-vault)). A host that lost its suite certificate while the signer still holds a current one for
the machine is refused a second ([suite-trust.md](suite-trust.md#a-machines-name)). Each try spends a token, so the host logs the refusal and tries
again after a wait that doubles from `watch_seconds` up to five minutes. Forget the machine with `sudo dbdatakit host forget <name>`, which revokes
its certificate and no other: the console's and the services' certificates stand. The host then joins by itself at its next try, within five
minutes.

## The signer

The signer holds the suite's keys: the root, the issuing key, the policy key and the publisher key ([suite-trust.md](suite-trust.md#the-signer)).
The console holds none of them: it asks the signer for a management key each hour and for each version's signature. On the machine
whose settings run the console, a host service that runs from its own image also runs the signer, in a container of its own:

- **The container**: `dbdatakit-signer`, made from the image the host service runs, which runs `dbdatakit signer serve`. It runs as the account
  10105, with no network, no published port and no volume, and the same fixed options as a service container: a read-only root, no capability
  and no new privilege.
- **Its folder**: the host folder `/etc/dbdatakit/signer`, mounted at `/data`. The signer keeps its keys in its own secret store there, under the
  key the host gives its container, and its records in `records/signer-records.json`.
- **Who reaches it**: only the console's container, through its host (the host API's call `signer`). The host connects that call to the socket
  where the signer answers, through the relay it runs in the signer's container. No other container can make the call, and the signer's container
  may ask the host for its own key and nothing else.

The host starts the signer before the console, starts it again when it stops, and keeps it at its next start. `dbdatakit status` lists it
beside the services, and `dbdatakit logs signer` shows its output.

The signer has no image of its own. It moves to a release with the host's own upgrade, apart from the services, so the console and the signer can
be a release apart: a change to the signer's protocol is a new version (`signer/<n>`) that the signer answers beside the version before, as the
host does with the host API.

The signer makes the suite's root and keys at its first start. A console that kept keys of its own before its host ran the signer is refused at
its start, and that install is set up again ([suite-trust.md](suite-trust.md#the-signer)). A host service started by hand from its program, as
the suite's development instance runs it, has no image to run the signer from: it runs none, and its console keeps the signer in its own process.

The upgrade's way back copies the services' host folders and never the signer's, so a rollback never takes the signer's records back. The
rotation of the master key writes the signer's key ring again with the services' ([Rotating the master key](#rotating-the-master-key)).

### Copies of the signer's records

The state backup does not hold the signer's records: they are in the signer's folder, not in the state database. When that folder is lost, so
are the join tokens the signer recorded and the certificates it issued, and every server and machine joins again. The host keeps a copy of them
once a day in a folder its settings name:

```yaml
signer:
  backup_directory: /backup/signer   # an absolute folder of the machine, best on another disk or a mounted share
```

Each copy is `signer-records-<date>.sealed`, the records sealed under a key derived from the host's master key, readable by root alone. The host
writes the first copy of a day at its next look once the signer has records, and keeps the newest 14. The rotation of the master key seals each
copy again under the new key ([Rotating the master key](#rotating-the-master-key)), so a copy opens with the master key the machine holds. Back up
the master key with `dbdatakit key export` as well: a copy without it opens nowhere.

The host's container mounts the folder at the same path. A folder added to `host.yaml` after the host's container was made is not mounted until
the container is made again with `dbdatakit container handover --image <the host image it runs>` ([A handover](#a-handover)); until then the copies
wait. `dbdatakit status` shows the copies on the machine that runs the signer, and a warning when no folder is named or the container does not
mount it:

```
copies     warning: nothing copies the signer's records: name a folder of the machine in the host's settings, `signer: {backup_directory: /backup/signer}`
copies     of the signer's records in /backup/signer: 14, the newest of 2026-12-24
```

When the signer's folder is lost, put the newest copy back with `dbdatakit signer restore <file>` on the signer's machine. The host opens the copy
under its master key and the signer takes the records whole. Records of another schema, or a copy sealed under another master key, are refused and
nothing changes. A certificate issued after the copy is not in it, and a peer that holds a policy numbered above the copy's tells the signer, signed with its own
certificate's key, that it was restored; the signer then renews nothing until `dbdatakit signer confirm-restore` ([The signer's commands](#the-signers-commands)). A join token
recorded after the copy is gone, and its machine is given a new one.

### The signer's commands

The root's export, the keys' replacement and the revocation of the console's certificate are commands of the signer's machine. Root runs them on that machine, and the host runs each one in
the signer's container. The signer answers them on a socket of their own, `/tmp/dbdatakit-signer/machine.sock`, outside the folder the host's
relay serves, so only a process the host starts in the signer's container reaches it. The console cannot run them, and no call of the signer's
protocol does what they do. A passphrase is typed without echo,
or read from the first line of piped standard input:

```
dbdatakit signer export-root <file>        # the root, sealed with a passphrase, written to a new file and then taken out of the signer
dbdatakit signer replace-keys <file>       # a new issuing key, policy key and publisher key, made with the root in an export file
dbdatakit signer restore <file>            # put back the records of a copy the host kept (- reads it from standard input)
dbdatakit signer confirm-restore           # after a restore from a backup, let the signer renew certificates again
dbdatakit signer revoke-console            # the console lost the key of its certificate: revoke it, so the console is issued a new one
dbdatakit signer export-policy <part> <file>   # a group's part of the last policy (runner/eu, or host), signed again, for `dbdatakit policy import` (- writes to standard output)
dbdatakit signer status                    # the root, whether the signer still holds it, the policy's number, the certificates and the publisher key
```

For example, at setup:

```
$ sudo dbdatakit signer export-root /etc/dbdatakit/suite-root.sealed
Passphrase:
Confirm passphrase:
The suite's root is in /etc/dbdatakit/suite-root.sealed, sealed under the passphrase, and the signer no longer holds it. Keep the file and the passphrase apart, off this machine; `dbdatakit signer replace-keys` reads it.
$ sudo mv /etc/dbdatakit/suite-root.sealed /media/usb/
```

The machine's `dbdatakit` command runs in the host's container, which sees only the folders it mounts from the machine: `/etc/dbdatakit`, the
folder of the settings file and the folder of the signer's copies. The signer's commands refuse a file elsewhere, since the container would keep it and the machine would never see it:

```
dbdatakit: /media/usb/suite-root.sealed is not a file of the machine here: this command runs in the host's container, which sees only the folders mounted from the machine (/etc/dbdatakit). Name a file in one of them and move it from there, or give - and use the command's standard input or output.
```

`export-root` writes the file, reads it back, and only then tells the signer to forget the root, so a file that could not be written never costs
the root. With `-` in place of the file, the export goes to standard output and the signer keeps the root until `dbdatakit signer forget-root
<digest>` names the digest the command printed. On Windows, the host service passes the command to the host in the VM and writes the file on
Windows.

## Upgrade to a release

An upgrade moves the host and the services of the machine to the images of a release and keeps a way back. The host moves to the release's host
image by a handover ([A handover](#a-handover)): the running host stops the services, keeps the way back and writes the release's images into
`host.yaml`, then the release's host image takes over and starts the services from their new images. The way back returns both: a rollback hands
back to the host image of before. An administrator runs an upgrade in one of two ways:

- On the machine, with `dbdatakit upgrade`. The machine's command asks the running host, which does the work and reports each step. This works
  with every state database, and is the way when the state database is on an external server.
- From the console, which asks the host service for a release by its version ([Upgrade from the console](#upgrade-from-the-console)). The host
  fetches and checks the release itself. This works when the host starts the state database.

`dbdatakit upgrade` needs the release's files on the machine. Run the install of the release: it keeps the running host and `host.yaml`, puts the
release's `images.json`, `SHA256SUMS` and `release.sigstore.json` in `/etc/dbdatakit/releases/<version>`, and prints the upgrade. Then run it:

```
$ curl -fsSL https://github.com/DbDataSync/DbDataKit/releases/download/dbdatakit/dist/install.sh | sudo bash -s -- --system --version 2026.12.20.0900
...
  dbdatakit upgrade --images /etc/dbdatakit/releases/2026.12.20.0900/images.json
$ sudo dbdatakit upgrade --images /etc/dbdatakit/releases/2026.12.20.0900/images.json
The handover to ghcr.io/example/dbdatakit-host@sha256:7d2e... waits for nothing; the host stops the services.
console    ghcr.io/example/dbdatakit-console@sha256:5b1f... -> ghcr.io/example/dbdatakit-console@sha256:77a0...
runner     ghcr.io/example/dbdatakit-runner@sha256:9c1e... -> ghcr.io/example/dbdatakit-runner@sha256:e4d2...
...
Upgraded the services in /etc/dbdatakit/host.yaml to the images of release 2026.12.20.0900 (commit 26d1...), with a way back. ...
```

A host started by hand from the program, with no container of its own, upgrades the services in place and stays on its program. Stop it first;
the command then refuses nothing and leaves the services stopped for the host's next start.

The upgrade goes in this order, and stops at the first step that fails:

1. It checks the release's attestation `release.sigstore.json` beside `images.json` ([Signed releases](#signed-releases)), that the attestation
   names `images.json` and `SHA256SUMS`, and `images.json` against `SHA256SUMS`. A release without an attestation, or a file the attestation or
   the list does not name, stops the upgrade before anything changes.
2. It checks that the attestation names the digest of each image the release names, then pulls each image and checks that the machine holds it
   under that digest. An image the attestation does not name is never pulled, and an image under another digest stops the upgrade before anything
   changes. With a state container the host starts, this includes the release's PostgreSQL image `state` when it differs from the one
   `state.image` names.
3. It stops the container of every service, the console last. Every service keeps its state in the one state database, so they are all upgraded
   together.
4. It keeps the way back ([The way back](#the-way-back)).
5. It writes the release's images into `host.yaml`: the `image:` line of each service and the `runtime:` line. Every other line stays as the
   administrator wrote it.
6. With a state container the host starts, it moves the container to the release's PostgreSQL image when that image has the same major version
   ([The state container's image](#the-state-containers-image)).

7. It hands over to the release's host image, which reads `host.yaml`, makes each service's container from its new image, and each service migrates
   its state at its first start. When the release's host image is the one the host runs, the host starts the services itself. When the next host
   does not become ready within its limit, the handover is refused: the running host rolls the upgrade back with the way back and starts the
   services on their images of before.

#### The state container's image

Each release names the PostgreSQL image of the state container, `state` in `images.json`: PostgreSQL's own image as its tag was at the release,
with the minor release and the security fixes of that day. The upgrade reads the major version of both images from the variable `PG_MAJOR`, which
PostgreSQL's images set:

- The same major version, such as 17 and 17: the upgrade writes the release's image into the `image:` line of the `state` section, then starts the
  state container again on it. The container keeps its volume, so the database's files stay as they are. The upgrade prints the move as
  `state  <old image> -> <new image>`.
- Another major version, such as 17 and 18: the state container stays on its image, and `state.image` is left as it is. A server reads only the
  data files of its own major version, so moving the database takes a dump of it and a restore into a container of the new image, a step of its own.
  The upgrade says so and upgrades the services:

  ```
  The state container stays on ghcr.io/example/dbdatakit-state@sha256:2a3f..., PostgreSQL 17: the release's state image ghcr.io/example/dbdatakit-state@sha256:7c1d... is PostgreSQL 18, which does not read the data files of PostgreSQL 17. Moving the state database to it is a step of its own: a dump of the database and a restore into a container of the new image.
  ```

- An image that does not set `PG_MAJOR`: the state container stays on its image, and the upgrade says the same.

The way back holds the state container's old image, and a rollback starts the container on it again. The upgrade from the console shows the same
message on the Bindings page, under the outcome of the upgrade.

An external state server is the administrator's to upgrade; the upgrade never changes it.

The host service holds the file `/etc/dbdatakit/host.lock` while it runs, so an upgrade outside the host's container and a running host never work
at the same time. The machine's `dbdatakit` command runs the upgrade in the host's container, where the host does it. Run from the program outside
the container while the host runs, the command stops before it changes anything and says to use the machine's `dbdatakit` command.

The upgrade needs the `state` section in `host.yaml`, which names where the services keep their state. Without it the upgrade stops; change the
images in `host.yaml` by hand instead, with no way back.

### The way back

Before the new images first start, the upgrade keeps three things:

- The state database as it is:
  - A state container the host starts: a copy of the database, `dbdatakit_before_upgrade`, which the host makes as the container's superuser.
  - An external PostgreSQL server: the same copy of the database, made through an administrator's login.
  - An external SQL Server: a database snapshot, `<database>_before_upgrade`, made through an administrator's login. Its sparse files are beside
    the database's data files.
- A copy of each service's host folder, with the owner and mode of each file, in `/etc/dbdatakit/rollback/folders/`.
- The images each service ran, the state container's image, the host image the host ran and the one it moved to, and the release upgraded to
  with the commit it was built from, in `/etc/dbdatakit/rollback/rollback.json`, which only root can read.

The services' volumes are not copied. A rollback leaves in each volume what the new image wrote there.

On an external server, name an administrator's login with `--admin`. The host asks for its password, which is typed without
echo (a script pipes it in instead), and keeps it nowhere. On SQL Server the login needs to create a database and restore the state database, for example as a member of `dbcreator` that owns the
state database. On PostgreSQL it needs to create a database and own the state database, or be a superuser:

```
$ sudo dbdatakit upgrade --images /etc/dbdatakit/releases/2026.12.20.0900/images.json --admin dbadmin
Password of dbadmin:
```

Each statement of the way back, on every engine, runs for at most 30 minutes, which leaves room to copy, snapshot or revert a large state
database. A statement that waits for a lock another session of the server holds waits at most 60 seconds, then the upgrade or the rollback stops
with a message that names the statement. On PostgreSQL, in the state container or on an external server, the message is:

```
`ALTER DATABASE "dbdatakit" RENAME TO "dbdatakit_after_upgrade"` waited more than 60 seconds for a lock another session of the state server holds; end that session, then try again.
```

On SQL Server it says "another session of the SQL Server holds". Find the session in `pg_stat_activity` (PostgreSQL) or
`sys.dm_exec_requests` (SQL Server), end it, and run the command again.

A statement that runs past 30 minutes stops the same way, with a message such as
`` `CREATE DATABASE "dbdatakit_before_upgrade" TEMPLATE "dbdatakit"` did not finish within 30 minutes on the state server.`` Find what slows
the server, then run the command again.

`dbdatakit status` shows the way back the machine keeps:

```
upgrade    to release 2026.12.20.0900 on 2026-12-20 09:14 UTC, with its way back: `dbdatakit upgrade rollback` goes back, `dbdatakit upgrade finish` keeps it
```

The way back stays until one of these:

- `dbdatakit upgrade rollback` goes back to it.
- `dbdatakit upgrade finish` keeps the upgrade and drops the way back. Run it once the services work on their new images: on SQL Server, the
  snapshot slows each write to the state database and grows with each change.
- The next upgrade drops it before it keeps its own, since SQL Server reverts a database only to its one snapshot.

### Roll back

```
$ sudo dbdatakit upgrade rollback
...
Rolled back the upgrade to release 2026.12.20.0900: the state database dbdatakit and the host folders are as they were before it, and
/etc/dbdatakit/host.yaml names the images the services ran then.
```

The rollback stops every service. When the upgrade moved the state container to the release's PostgreSQL image, the rollback starts the container
on its old image again, on the same volume. Then it puts the state database back:

- PostgreSQL: the copy takes the database's place, with the database's owner and rights, and the database the new images changed is dropped.
- SQL Server: the database reverts to its snapshot, and the snapshot is dropped. A revert breaks the database's log backup chain, so take a full
  backup of it afterwards. SQL Server reverts a database only while it has one snapshot; the rollback names any other snapshot of it, to drop first.

Then it puts each host folder back as it was, writes the old images into `host.yaml`, the state container's among them, and removes
`/etc/dbdatakit/rollback`. When the upgrade moved the host to the release's host image, the rollback is the work of a handover back to the host
image of before, which then starts the services; otherwise the host starts them itself. Each service runs its old image on its old state. What the
services wrote after the upgrade is lost.

### Upgrade from the console

An administrator upgrades the machine from the console's Bindings page, in the section "What the host runs". The section shows the way back the
host keeps, with each image the upgrade changed, and offers three actions:

- **Upgrade**, with the release's version, such as `2026.12.20.0900`.
- **Roll back**, while the host keeps a way back.
- **Keep the upgrade**, which drops the way back, as `dbdatakit upgrade finish` does.

The console sends the host only the version. The host does the rest:

1. It fetches the release's `images.json`, `SHA256SUMS` and `release.sigstore.json` from the address `releases` in `host.yaml` names, by default the suite's GitHub
   releases: `https://github.com/DbDataSync/DbDataKit/releases/download/dbdatakit/v2026.12.20.0900/images.json`. It keeps them in
   `/etc/dbdatakit/releases/2026.12.20.0900/`, which only root can read.
2. It checks the attestation and `images.json` against `SHA256SUMS`, as `dbdatakit upgrade` does. A release without an attestation, a file the
   attestation or the list does not name, a file that names another version, a release older than [the one the machine
   runs](#the-release-a-machine-runs), or a release the services run already is refused at once, and the console shows the host's reason:

   ```
   The host service refused this container the upgrade to release 2026.12.20.0900: /etc/dbdatakit/releases/2026.12.20.0900.new/images.json has the
   SHA-256 4f1c..., and the release's SHA256SUMS lists 9a0b...: the file is not the release's. The host upgrades nothing.
   ```

3. It answers that it accepted the upgrade, with each service whose image changes, and goes on in the background. It pulls each new image and
   checks its digest while the services still run.
4. It pauses its watch of the containers, then stops every service, keeps the way back and writes the new images into `host.yaml`, as
   [`dbdatakit upgrade`](#upgrade-to-a-release) does, as the work of a handover to the release's host image.
5. The release's host image takes over, reads `host.yaml` and starts each service from its new image. The console is stopped for this too, so the
   page stops answering for a moment and then shows the outcome.

A rollback goes the same way: the host stops every service, puts the state database and the host folders back, writes the old images into
`host.yaml`, and hands back to the host image of before, which starts the services again. Keeping the upgrade drops the way back while the services
run.

The host runs one of these at a time. While one runs, the section says which and since when, and the host refuses another. The section shows how
the last one ended; the host that took over in a handover reads it from `/etc/dbdatakit/host-container/last-work.json`, which the host before it
left. The host's output has each step, as for `dbdatakit upgrade`.

Only the console's container may ask the host for an upgrade (the call `upgrade`, [The host API](#the-host-api)), and only an administrator of the
console may ask the console for one. The console's audit records each request as `host.upgrade`, `host.rollback` or `host.finish`.

The host refuses the console's request in these cases, and the section says why:

- The state database is on an external server. Its way back is made through an administrator's login, which the host keeps nowhere, so run
  `dbdatakit upgrade --admin <login>` on the machine.
- `host.yaml` has no `state` section. The host cannot keep the services' state, so change the images in `host.yaml` by hand.
- The release is older than the one the machine runs, or older than any release one of its services runs an image of. A release with a known flaw keeps its attestation, so a console that someone took over
  could otherwise ask a host to go back to it. The host knows the release it runs only from the releases it holds in `/etc/dbdatakit/releases/`
  ([The release a machine runs](#the-release-a-machine-runs)); when it holds none that names the machine's images, it takes the console's request.
  For example, a machine on `2026.12.21.0900` asked for `2026.12.20.0900` answers:

  ```
  release 2026.12.20.0900 is older than release 2026.12.21.0900, which the services run, and the host takes no older release from the console. ...
  ```

  **Roll back** still undoes an upgrade while its way back is kept, and an administrator on the machine can give `dbdatakit upgrade` an older
  release.

## Watching the containers

Every `watch_seconds`, the host looks at each container:

- It runs: nothing is done.
- It has stopped: the host starts it again at once. When it stops again soon after, the host waits before the next start, 5 seconds, then 10, 20 and
  on, doubling up to 5 minutes, so a service that fails at its start does not run in a tight loop. A container that has run for 5 minutes counts as
  well again.
- It is gone (someone removed it): the host makes it again from the settings.

A service that a `dbdatakit` command is working on is skipped until the command ends ([Commands that stop a service](#commands-that-stop-a-service)).

### Commands that stop a service

`dbdatakit key rotate`, `dbdatakit state reset`, `dbdatakit state password` and `dbdatakit state logins` run beside the host service, in a process
of their own. Some of them stop a service's container on purpose and start it again when they finish. Each holds the lock file
`/etc/dbdatakit/<service>.lock` (in the host's `folders`) while it works on that service. The host service's watch holds the same lock while it
looks at a service, so:

- While a command holds a service's lock, the watch does not start the service, and does not change its login or its store. The host writes:
  `Another dbdatakit command works on the runner (it holds /etc/dbdatakit/runner.lock); the host leaves it alone until that command ends.`
- A command that finds the lock held waits up to 2 minutes for the watch to finish with the service. When it is still held, the command stops and
  says to run it again.

Without the lock, the watch would start a service the rotation had just stopped, and give its login a new password while the rotation stopped it
again. The login would then take the new password and the store would keep the old one.

The lock ends when the process that holds it ends, so a command that is interrupted never leaves a service locked. The file itself stays.

The image's own health check reports whether the service answers; `dbdatakit status` shows its last result (`starting`, `healthy` or
`unhealthy`). The host restarts a container that stops. A container that keeps running while its health check fails is reported and keeps running.

## The host's record

The host writes each container's start, stop, restart after a crash and change of image to its record, each entry at a level:

| What happened | Level | Example |
| --- | --- | --- |
| The host started a service's container | information | `The host started the runner (ghcr.io/example/dbdatakit-runner@sha256:9c1e…) in the container dbdatakit-runner.` |
| The settings name another image, and the host replaced the container | information | `The host replaces the runner's container dbdatakit-runner: the settings changed (image ghcr.io/example/dbdatakit-runner@sha256:e4d2…).` |
| A container stopped, and the host starts it again | warning | `The runner's container dbdatakit-runner stopped (exit code 137); the host starts it again.` |
| A container could not be started | error | `The host could not start the runner: ...` |
| The host stopped the containers for an upgrade or a rollback | information | `The host stops the runner's container dbdatakit-runner.` |

Where the record goes:

- **On Linux**, in the log of the host's container, one line of JSON an entry with its level. `dbdatakit journal` reads it through the platform's
  API, with each entry's level as its priority ([The host's record in its own image](#the-hosts-record-in-its-own-image)):

  ```
  $ sudo dbdatakit journal --boot --no-follow
  {"MESSAGE":"DbDataKit.Host.ServiceHost[0] The runner's container dbdatakit-runner stopped (exit code 137); the host starts it again.","PRIORITY":"4","__CURSOR":"..."}
  ```

- **On Windows**, in the Application event log under the source `DbDataKit`. The service writes its own entries (the VM's start and shutdown,
  the front), and follows `dbdatakit journal` of the host in the VM through the keeper's channel and writes each of its entries there at its level, under
  the category `DbDataKit.Host.Vm`. When the service started the VM, it writes the VM's entries from its boot; when the VM ran already, the entries
  from then on. When the channel ends, the service follows the journal again 30 seconds later from the last entry it wrote.

  ```
  PS> Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = 'DbDataKit'; Level = 3 } -MaxEvents 10 | Format-Table TimeCreated, Message -Wrap
  ```

- **Elsewhere**, such as a host started by hand, on its standard output.

`dbdatakit logs <service>` prints the last lines of a service's own output (100 unless `--lines` says), and `dbdatakit logs state` those of the
state container. On Windows it is passed to the host in the VM.

## The configuration report

`dbdatakit config show` prints the host's report of the machine and of each service: the report the host API's call `config` gives the console,
which its Restore page shows on its Bootstrap tab ([The host API](#the-host-api)). The host reads it from `host.yaml` on the machine, so it answers
while the console is down. `config show <service>` prints the machine and that service, and `--json` prints the report as the call answers it.

```
$ sudo dbdatakit config show runner
machine
  settings file           /etc/dbdatakit/host.yaml
  platform                /var/run/docker.sock
  folders                 /etc/dbdatakit
  master key              /etc/dbdatakit/host-keys
  master key protection   file
  master key rotated      (none)
  network                 relay
  egress image            (none)
  runtime image           ghcr.io/example/dbdatakit-runtime@sha256:7d3e...
  state engine            postgres
  state connection        (none)
  state container         ghcr.io/example/postgres@sha256:41aa...
  way back folder         /etc/dbdatakit/rollback
  trusted commits         (none)
runner
  image                   ghcr.io/example/dbdatakit-runner@sha256:9c1e...
  host folder             /etc/dbdatakit/runner
  mounted at              /data
  volume                  dbdatakit-runner
  volume mounted at       /volume
  published ports         (none)
  outbound                (none)
```

On Windows, `config show` is passed to the host in the VM and reports its settings.

## The host API

Each service container reaches the host through an endpoint of its own: the Unix socket `/tmp/dbdatakit-host/host.sock` inside the container. The
host serves it this way:

1. Once the container runs, the host starts a relay process in it with Docker's exec: `dotnet /host/relay/dbdatakit-relay.dll
   /tmp/dbdatakit-host/host.sock`, as the container's own account. In the Runner's and the Workspace's containers the relay gets a second socket,
   `/tmp/dbdatakit-host/runs.sock`: the host opens a connection to it for each connection a sandboxed run makes ("Sandboxed runs"). The relay comes from the host's `relay` folder, which the release puts beside the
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
is at most 64 KB. Each request names the version of the API it is written for (`api`) and the call. The call `key` asks for the service's key:

```
{"api":2,"call":"key"}                         -> {"key":"q2Vb...="}
{"api":2,"call":"key","service":"runner"}      -> from the Gateway's container: {"error":"the endpoint of the gateway's container gives the
                                                  gateway's key only, never the runner's"}
```

A request for another service's key is refused and written to the host's output as a warning.

While a rotation of the master key is unfinished, the answer also has `other`, the second key the service's key ring may be wrapped with
([Rotating the master key](#rotating-the-master-key)):

```
{"api":2,"call":"key"}   -> during a rotation: {"key":"q2Vb...=","other":"Zt8x...="}
```

The call `state` asks for the state database the host's settings name ([The state database](#the-state-database)). The answer is `null` when they
name none:

```
{"api":2,"call":"state"}   -> {"state":{"engine":"postgres","connection":"Host=db.example.com;Port=5432;Database=dbdatakit"}}
```

The call `health` tells a container how its own service is: its image, its container's state, its health check's last result and why the host did
not start it, if it did not. The console's container is told of every service the host runs, and of the state database the host starts:

```
{"api":2,"call":"health"}   -> from the Runner's container: {"services":[{"service":"runner","image":"ghcr.io/example/dbdatakit-runner@sha256:9c1e...",
                               "state":"running","health":"healthy","problem":null}]}
```

The console's container is also told when the master key was last rotated (`null` when it never was), and the host's own links: its `policy`
and `renewal` at the console, and its vault node's `raft`, `snapshot` and `vault-rules` ([vaults.md](vaults.md#the-clusters-health-in-monitoring)), each as
`GET /api/v1/links` answers a link ([suite-trust.md](suite-trust.md#link-health)):

```
{"api":2,"call":"health"}   -> from the console's container: {"services":[...],"master_key":{"rotated":"2026-12-01T09:12:00+00:00"},
                               "links":[{"link":"raft","peer":"https://console-1.example.com:8200","last_success":"2026-12-24T10:00:00+00:00",...}]}
```

The console adds the host's links to its own `GET /api/v1/links`, each peer starting with `host:`.

The console shows the answer on its Bindings page, in the section "What the host runs": each service with its image's digest, its state and the result of
the checks the host makes before it starts the service: its image, its image's user and its host folder. The settings file is changed on the host's
machine, or by an upgrade the console asks for ([Upgrade from the console](#upgrade-from-the-console)). A service the host refused shows the host's reason:

```
Service    Image digest    State      Checks before its start
console    sha256:11aa...  running    passed
gateway    sha256:22bb...  refused    The gateway's host folder /var/lib/dbdatakit/services/gateway has mode 0777, which lets other accounts write in it; ...
runner     sha256:33cc...  unhealthy  passed
```

A console that runs outside the host service has no endpoint, and the section says so.

The call `logs` gives a container the last lines of its own output, as the container platform keeps it: 100 lines, or the number `lines` names, up
to 1000. An answer that would be longer than a line takes keeps the end of the output and says `"truncated":true`:

```
{"api":2,"call":"logs","lines":20}                  -> {"logs":"info: ...\n","truncated":false}
{"api":2,"call":"logs","service":"runner"}          -> from the Gateway's container: {"error":"the endpoint of the gateway's container gives the
                                                       gateway's own output only, never the runner's"}
```

The call `config` gives a container the host's report of the machine and of its own service: the host's suite name (`host`, null until it holds a
suite certificate), the host's settings file, the platform, the folders,
the master key's folder and protection, the network, the state database without a login, the way back folder and the trusted commits, and for the
service its image, its host folder and volume with where each is mounted, its published ports and its outbound list. The console's container is
told of every service. The host reads `host.yaml` again for each call, and the report holds no key or password. Each service adds it to its own
report of what restoring it depends on, which the console's Restore page shows
([configuration.md](configuration.md#the-consoles-restore-screens)):

```
{"api":2,"call":"config"}   -> from the Runner's container: {"machine":{"name":"srv-1","host":"spiffe://suite.example.com/host/h-4f2c","settings_file":"/etc/dbdatakit/host.yaml","platform":"docker",
                               "folders":"/etc/dbdatakit","master_key":{"folder":"/etc/dbdatakit/host-keys","protection":"file","rotated":null},
                               "network":"relay",...},"services":[{"service":"runner","image":"ghcr.io/example/dbdatakit-runner@sha256:9c1e...",
                               "host_folder":"/etc/dbdatakit/runner","data_mount":"/data","volume":"dbdatakit-runner","volume_mount":"/volume",
                               "publish":[],"outbound":[]}]}
```

The console's container searches the audit log of this machine's vault node with the call `vault-audit` ([vaults.md](vaults.md#searching-it)):

```
{"api":2,"call":"vault-audit","certificate":"rn1","limit":50}
    -> {"audit":{"zone":"main","node":"srv-1","entries":[{"time":"2026-12-29T05:00:00Z","name":"spiffe://suite.example.com/runner/eu/rn1",...}],"truncated":false}}
    -> from a host with no vault node: {"unavailable":"..."}
```

The Runner's and the Workspace's containers also ask for sandboxed runs with the calls `limits`, `share`, `run` and `unshare` ("Sandboxed runs").

The console's container asks for an upgrade, a rollback or a finish with the call `upgrade` ([Upgrade from the console](#upgrade-from-the-console)).
Without `action`, it asks where the upgrades stand:

```
{"api":2,"call":"upgrade","action":"release","version":"2026.12.20.0900"}
    -> {"accepted":{"action":"release","version":"2026.12.20.0900","changes":[{"service":"runner","from":"...@sha256:9c1e...","to":"...@sha256:e4d2..."}]}}
{"api":2,"call":"upgrade","action":"rollback"}   -> {"accepted":{"action":"rollback","version":"2026.12.20.0900"}}
{"api":2,"call":"upgrade"}
    -> {"upgrade":{"allowed":true,"why":null,"wayBack":{"release":"2026.12.20.0900","taken":"2026-12-20T09:14:00Z","before":{...},"after":{...},
       "state":"dbdatakit_before_upgrade"},"wayBackProblem":null,"running":null,"last":{"action":"release","version":"2026.12.20.0900",
       "finished":"2026-12-20T09:15:10Z","problem":null}}}
{"api":2,"call":"upgrade"}   -> from the Gateway's container: {"error":"the gateway's container may not ask the host for an upgrade; only the
                                console's may"}
```

### What each container may ask

The calls are the whole of what a container can ask the host. Each container may ask:

| Call | Version | Who may ask | What it gives |
| --- | --- | --- | --- |
| `key` | 1 | every service | its own service's key |
| `state` | 1 | every service | the state database the host's settings name |
| `limits`, `share`, `run` | 1 | the Runner and the Workspace | sandboxed runs, and folders kept for their own runs |
| `health` | 2 | every service | its own container's state; the console is told of every service |
| `logs` | 2 | every service | its own container's output |
| `config` | 2 | every service | the host's report of the machine and of its own service; the console is told of every service |
| `upgrade` | 2 | the console | an upgrade to a release, its rollback or its finish, which the host fetches, checks and runs |
| `outbound` | 2 | the console | a service's outbound list, which the egress sidecar applies |
| `signer` | 2 | the console | a connection to the signer, which holds the suite's keys ([The signer](#the-signer)) |
| `vault-audit` | 2 | the console | a search of the audit log of this machine's vault node, which holds no secret value ([vaults.md](vaults.md#searching-it)) |
| `unshare` | 2 | the Runner and the Workspace | the removal of a folder it shared, once no run of its own reads it |
| `policy` | 2 | every service but the console | the part of the suite's policy imported on the machine for a group of its own kind ([A machine that cannot reach the console](#a-machine-that-cannot-reach-the-console)) |

The signer's container may ask for `key` only, for its own key.

Only `upgrade` changes the containers the host runs, and it names a release's version only: the host fetches and checks the release itself. No
call starts, stops or restarts one container, and no container is given another's key or output. A container that asks for what it may not have is
refused, and the host writes a warning to its output:

```
{"api":2,"call":"run","request":{...}}   -> from the Gateway's container: {"error":"the gateway's container may not ask for sandboxed runs;
                                            only the Runner's and the Workspace's may"}
{"api":2,"call":"stop"}                  -> {"error":"the host API has no call 'stop'"}
```

### Versions of the host API

The host service is released apart from the images, so a machine can run images of one release with the host of the release before. The host
answers two versions of the API: its own and the one before it. The host speaks version 2; version 1 has the calls `key`, `state`, `limits`,
`share` and `run`, and version 2 adds `health`, `logs`, `config`, `upgrade`, `outbound`, `signer`, `vault-audit`, `unshare` and `policy`.

- An image of the same release as the host asks in version 2, and the host answers.
- An image of the release before asks in version 1, and the host answers it as version 1 did. A call of version 2 asked in version 1 is refused,
  naming its version.
- An image asks a host of the release before, which speaks version 1 only. The host refuses version 2, and the image asks again in version 1 on the
  same connection and keeps to it. Every call of version 1 works; `health`, `logs`, `config` and `upgrade` are refused, since that host does not have them.

A host refuses a version it does not speak, and names the versions it does:

```
{"api":3,"call":"key"}   -> {"error":"this host speaks versions 1 and 2 of the host API, and the request names 3","versions":[1,2]}
```

The host of version 1 answers `{"error":"this host speaks version 1 of the host API, and the request names 2"}`, which is how an image recognises it.

## Sandboxed runs

The Runner runs tasks written for hosted connections in a sandbox, and the Workspace runs its app builds there ([sandbox.md](sandbox.md)). In a
host container, a service finds `DBDATAKIT_HOST_ENDPOINT` set and asks the host for each run through its endpoint. The host starts the run in the
same container platform as the services. The container of a run has:

- no network: the container has only a loopback interface;
- the account 65534 (`nobody`), a read-only root and an in-memory `/tmp`;
- no capabilities, `no-new-privileges` and a small init as its first process;
- the limits on memory, CPUs, processes and time that the request asks for, within the same ceilings as the launcher's defaults (a time limit of
  one hour at most), which no setting of the host changes;
- a fresh volume of its own at `/work`, and each folder the service shared at `/input/<path>`, read only;
- the host's `relay` folder at `/host/relay`, read only, for the run's relay.

The run sees no file of the service's container, so it never sees the service's keytab, ticket cache or secret store. Its variables are the ones
the request names: no `KRB5*` variable and no `DBDATAKIT_HOST_ENDPOINT` reach it.

A run goes this way on one connection of the service's endpoint:

1. The service sends the request. The host checks it with the launcher's checks ([sandbox.md](sandbox.md#a-request)) and answers with the run's id:
   `{"api":1,"call":"run","request":{...}}` gets `{"run":"0ace31ed8e0fc6d6c22d55c908b40458"}`. A request the checks refuse gets `{"error":"..."}`.
2. The service writes the run's inputs into a folder of its own, then sends `{"start":true}` and the folder as a tar archive.
3. The host makes the run's volume and container, and starts the relay as the container's first process. It runs `tar -x` in the container, as
   the run's account, to put the inputs into `/work`. Then it runs the request's command in `/work`.
4. While the command runs, each connection the run makes to `/tmp/dbdatakit-relay/<name>` reaches the service: the host carries it into the
   service's container, to `runs.sock`, and the service joins it to the socket `<name>` of the run's folder. The Runner serves a task's hosted
   connections this way.
5. When the command ends, the host answers with its exit code and output. The service sends `{"outputs":true}`, and the host runs `tar -c` in the
   container and sends `/work` back. The service writes it into its folder. It takes only folders and regular files, and never writes outside
   the folder or through a link.
6. The host removes the run's container and volume when the service closes the connection. A service whose process ends closes it too, so a
   crashed service leaves no run behind.

At its time limit the host kills the run and answers that it timed out, and the service gets no outputs back.

A service shares the files its runs read, such as a package version or the Bun program of the app builds, with the call `share`. The host keeps
each shared folder in a volume of its own, filled once by a container that runs `tar -x` and then mounted read only into each run that names it. A
share belongs to the service that made it: the Runner's runs never see the Workspace's shares. A second `share` of the same path answers
`{"shared":true}` without taking any files, so every run reads the same files until the service removes the share or the host restarts.

A service removes a share it no longer needs with the call `unshare`; the Runner does so when it retires a package version
([integrations.md](integrations.md#how-a-package-runs)). The host removes the share's volume when no run of that service mounts it. Otherwise it
refuses, and the service asks again after the run ends. A service names only its own shares: the Workspace asking for the Runner's path removes
nothing, since that path is another volume, and is answered `"not_shared"`.

```
{"api":2,"call":"unshare","path":"runner/packages/9b2e..."}   -> {"unshare":"removed","message":"The folder 'runner/packages/9b2e...' is no
                                                                  longer shared for the runner's runs."}
{"api":2,"call":"unshare","path":"runner/packages/9b2e..."}   -> while a run reads it: {"unshare":"in_use","message":"A run of the runner
                                                                  reads the folder 'runner/packages/9b2e...'; it is removed once no run reads
                                                                  it, so ask again after the run ends."}
```

The host checks a share's files as the launcher checks a folder it seals ([sandbox.md](sandbox.md#sharing-files-with-runs)). It reads the service's
archive entry by entry and passes only folders and regular files on to `tar -x`. Folders, and files with an execute bit, get mode 0755; other files
get mode 0644. When the archive holds a link, a device, a pipe or a name outside the folder, the host refuses the share and removes the volume it
was filling:

```
{"api":1,"call":"share","path":"apps/bun/4f1c..."}   -> {"error":"The folder to share holds bun, which is a link or not a file or a folder; a
                                                         shared folder holds only files and folders."}
```

Two runs at once never see each other, also when they are runs of the same service:

- Each run has a container and a volume of its own. Its container mounts only its own volume, the shares its request names and the relay folder,
  so a run finds no folder of another run, as no caller can list the launcher's `runs` folder.
- A run's processes, `/tmp` and sockets belong to its container. The only socket a run finds is its relay's. The services' `host.sock` and
  `runs.sock` are not in its container.
- The host names the run on each connection it carries to the service. The service joins the connection to the socket in that run's folder, so a
  run reaches only its own caller, also when two runs name sockets of the same name.

The image of the runs is the one `runtime` names. It must have a folder `/work` that the account 65534 owns, which the release's runtime image
has. A new volume takes the owner of the image's folder it is mounted on, so an image without it fails each run with:

```
The host could not copy the run's files into its volume (tar exited with 2): tar: ...: Permission denied The runtime image ... must have a folder
/work that the account 65534:65534 owns.
```

### gVisor

When `serve` starts, the host asks the container platform which runtimes it has. Where gVisor's runtime `runsc` is registered, every container
the host makes for a run or a share runs on gVisor, which puts gVisor's own kernel between the run and the machine's kernel. Those containers start
with `label=disable`, since `runsc` refuses a container with an SELinux label ([sandbox.md](sandbox.md#selinux-and-gvisor)). gVisor is optional:

- `runsc` is registered: the runs use it, and the host's journal says `The host runs sandboxed runs on gVisor`.
- `runsc` is not registered: the runs use `runc`, and the host writes one warning at its start:

  ```
  The container platform at /var/run/docker.sock has no runtime runsc, so the host runs sandboxed runs on runc, without gVisor. To run them on
  gVisor, install it with install-gvisor.sh, which restarts the platform and the host with it (docs/host-service.md, "gVisor").
  ```

  In the keeper's VM the warning says instead to give the keeper gVisor's archive with `--gvisor` on the next `dbdatakit upgrade --release`
  ([vm-keeper.md](vm-keeper.md#gvisor)).

`dbdatakit status` says which of the two it is, in its line `runs`:

```
runs       sandboxed runs on gVisor (the runtime runsc)
runs       sandboxed runs on runc, without gVisor: the container platform at /var/run/docker.sock has no runtime runsc (docs/host-service.md, "gVisor")
```

On Windows, installed with Scoop, gVisor needs no step of its own: the Scoop package downloads gVisor's own archive and puts it beside the program,
and the keeper puts it on the VM's seed disk, whose script installs it and registers `runsc` before the host starts ([vm-keeper.md](vm-keeper.md#gvisor)).
On Linux, `dbdatakit vm create --gvisor <archive>` gives the keeper's VM gVisor.

To run the runs on gVisor on a Linux machine, install it there with `install-gvisor.sh` ([sandbox.md](sandbox.md#gvisor)). The script and the pin file it
reads are in the repository, beside the sandbox launcher; take them from the commit the release was built from, which `dbdatakit status` names:

```
$ commit=26d16513386ffaa790b1c32f927544f1322e4194
$ for f in install-gvisor.sh gvisor.pin; do curl -fsSLO "https://raw.githubusercontent.com/DbDataSync/DbDataKit/$commit/DbDataSandbox/src/DbDataSandbox/$f"; done
$ sudo bash install-gvisor.sh
```

The script registers `runsc` with Docker and restarts Docker. Docker then starts the host's container again, and the host finds `runsc` at its
start. The host does not register gVisor with rootful Podman.

Under gVisor, a container's process limit also counts gVisor's own processes. The host adds the launcher's allowance, `gvisor_processes` (256),
to the limit of each container, as the launcher does, so a run's limit means the same under `runc` and gVisor. The call `limits` answers with what
a request may ask for: with the defaults, 512 processes on `runc` and 256 on gVisor.

A run of the host reaches its service through the relay in its own container, so it needs nothing of the host's files or sockets under gVisor.
`install-gvisor.sh` still registers `runsc` with `--host-uds=open`, which a run of the sandbox launcher needs to reach the Runner's socket in its
folder.

## Other commands through the console

The host's own commands are `serve`, `check`, `status`, `key`, `settings`, `state`, `upgrade`, `release`, `join`, `vm`, `seed`, `container` and
`journal` ([vm-keeper.md](vm-keeper.md)). Any other command given to `dbdatakit` goes to a service:

- The first word names a service the machine runs (`console`, `gateway`, `runner` or `workspace`): the host runs that service's program with the other
  words in the service's running container, as the service's account. `sudo dbdatakit runner secret list` runs `dbdatakit-runner secret list` in the
  container `dbdatakit-runner`.
- Any other first word: the host runs `dbdatakit-console` with all the words in the console's running container, as the console's account.

The program's exit code is the command's exit code.

For example, `sudo dbdatakit instance list` runs `dbdatakit-console instance list` in the container `dbdatakit-console` and prints the servers the <!-- retired-name-ok -->
console lists, such as `runner  https://runner:7840  dbdatakit-runner 0.9.0  ready`. `--settings <file>` among the words names the host's settings
file and is not passed on.

The program's answer is text that the host prints, never a command that the host runs. Before printing it, the host removes every control character
except the newline and the tab, and the characters that reverse the direction of text, so an answer cannot move the terminal's cursor, change its
title or hide part of a line. The host prints at most 4,194,304 characters of each stream and says when it cut one.

A secret is never an argument. A `secret` command that takes a value (`set`, `protect`, `kerberos`, and the passphrase of `export`, `import`,
`key-backup` and `key-restore`) is asked by the host at the terminal, without echo, since the service's container has no terminal, and the answer is
piped into the service's command. For example, `sudo dbdatakit secret set dbdatakit:server:state:host` asks `Secret value:` and `Confirm <!-- retired-name-ok -->
value:` and stores the console's state password in its own store; `sudo dbdatakit runner secret set dbdatakit:server:state:host` does the same for
the Runner.

What is piped into the command reaches the program on its standard input instead, up to 1 MiB, so a script gives the value that way.
When standard input is a terminal, any other command gets nothing on it, and a command that asks a question cannot be answered.

The command fails, and the host says why, when:

- the host's settings do not list the service, or do not list `console` for a command of the console: this machine does not run it;
- the service's container is not running: start the host service, and see `dbdatakit status`;
- no container platform answers on the settings' `platform`.

The host's commands, these included, are for the machine's administrator. They read the host's settings and use the container platform's socket,
which only root can use, so they run with `sudo`.

### A service's own commands

The console, the Runner and the Workspace each answer a few commands of their own on a local channel: a Unix socket in the service's volume
(`/volume/run/local/channel.sock` in its container), which only the service's account can open. These are the commands a service needs before it can
reach the console, or when the console cannot be used:

- `secret set`, `secret list`, `secret delete` and `secret check`: the secrets of the service's own store, such as its state login's password
  (`dbdatakit:server:state:host`) and its TLS certificate's password. Every other secret is set from the console.
- `user invite` (the console only): an invitation link for a person, made by the operation `invite create`, as the Users page makes it.

The service's program, run with one of these commands, sends it on the channel to the service that is running, which makes the change and answers.
The service starts the channel before it opens its state, so `secret set` reaches a service that waits at its start for its state password. While
the service is starting, the command waits up to 10 seconds for the channel to answer.

```
$ echo -n 'the password' | sudo dbdatakit runner secret set dbdatakit:server:state:host
stored dbdatakit:server:state:host
```

The program can also open the service's files itself, when the service does not run, with `--recovery`:

- The service runs: a command with `--recovery` is refused, and says to run it without `--recovery`, or to stop the service first.
- The service does not run: a command without `--recovery` fails, says that nothing answered on the service's local channel, and names
  `--recovery`. With `--recovery` the program opens the store, or the state for `user invite`, itself.
- The other `secret` commands (`rotate-key`, `export`, `import`, `key-backup`, `key-restore`, `rewrap-keys`, `protect`, `kerberos`) always open the
  store's files, so they run only with `--recovery`, while the service is stopped.

```
$ echo -n 'the password' | sudo dbdatakit runner secret set dbdatakit:server:state:host --recovery
The runner is running, so --recovery would change its store under it: run `secret set` without --recovery, and the running runner does it.
```

The host itself uses `--recovery` when it changes a store in a container of the service's image that runs nothing of the service, as it does while it
rotates the master key or when a service keeps stopping at its state step. It calls a running service on its channel.

The channel never leaves the service's container. On Windows the host in the keeper's VM runs these commands as it does on Linux, so
`dbdatakit runner secret set ...` typed in PowerShell reaches the Runner in the VM.

## The key of each service

The host keeps one master key. Each service's key is derived from it (HKDF-SHA256 of the master key and the service's name), so it is the same at
every start, and one service's key tells nothing about another's.

The master key is a file only root can read, in the folder `/etc/dbdatakit/host-keys` (mode 0700). The host makes it at its first start. A folder or
file that other accounts can read stops the start, naming the file. With `master_key: tpm` the file is sealed to the machine's TPM ([The master
key sealed to the TPM](#the-master-key-sealed-to-the-tpm)).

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

### The master key sealed to the TPM

With `master_key: tpm` in the settings file, the host keeps its master key sealed to the machine's TPM 2.0 by `systemd-creds` (systemd 250 or
later). The file in `/etc/dbdatakit/host-keys` then holds the key encrypted with a key that only this machine's TPM gives out, so a copy of the
disk, or of that folder, does not open the services' volumes on another machine, nor [the host's suite key](#the-hosts-suite-key).

The host checks for the TPM at its start, at `dbdatakit check`, and before an export or import. `systemd-creds has-tpm2` must find the TPM's
driver, the kernel's support and its subsystem; a machine without them stops the host, naming the setting:

```
`host.yaml` in the settings folder of the host service (`dbdatakit`) on `db-01`: `master_key` is tpm, and this machine has no TPM 2.0 that systemd-creds can seal to (`systemd-creds has-tpm2`:
partial ...). Remove the line, or write `master_key: file`, to keep the key in a file only root can read.
```

The setting can change at any time. At its next start the host writes the key it has again under the protection the setting names: sealed when
the line says `tpm`, and back in a plain file when it says `file`. The key is the same, so the services' keys do not change. A copy of the disk
made while the key was a plain file still holds it plainly; to leave that copy without use, make a new master key on the sealed host and restore
the services' secrets under it.

The host opens the sealed key once, at the first request for a service's key, and keeps it in its memory until it stops. The containers' requests
then do not wait for the TPM.

A sealed key opens only on the machine that sealed it. To move it, export it as below: the export opens the key with the TPM and seals it under
the passphrase, and the import on the other machine seals it again under that machine's setting.

On Windows the host keeps the key under DPAPI for the machine, and `master_key: tpm` stops the host, naming the line.

### Rotating the master key

`dbdatakit key rotate` replaces the master key with a new one. Rotate it when a copy of the key may have left the machine (an old export, a disk
image taken while the key was a plain file), or on the schedule your security policy sets.

```
$ sudo dbdatakit key rotate
Made the master key 7d41e0c2a9f3 to take the place of 3f9c0a12be47.
console    key ring under the new key
runner     key ring under the new key
workspace  key ring under the new key
signer     key ring under the new key
signer-copies key ring under the new key
suite-key  key ring under the new key
vault-node key ring under the new key
The rotation finished, and the master key 3f9c0a12be47 is deleted. An export made before it no longer opens the services' key rings: export the key again with `dbdatakit key export <file>`.
```

The host does this for each service in turn:

1. It records the rotation in `/etc/dbdatakit/host-keys/rotation.json` and adds the new key beside the old one, under the protection the
   settings name (`master_key: tpm` seals it too).
2. It stops the service's container and runs `<program> secret rewrap-keys` in a container of the same image. That container's endpoint gives the
   key derived from the new master key, and the old one's as a second key, so the command opens each key file and writes it again under the new
   key.
3. It records the service as done, then starts its container again. From then on the service's endpoint gives the new key.

On the console's machine the host does the same for the signer after the services, with `dbdatakit signer rewrap-keys` in a container of the
signer's image, then seals each copy of the signer's records again under the new key ([Copies of the signer's records](#copies-of-the-signers-records)).

On every machine the host then wraps [its suite key](#the-hosts-suite-key) again under the new key, and the vault node's keys in its key folder: the zone's seal key (`vault-seal.json`),
the node's certificate key (`vault-node.json`), the reconciler's certificate key (`vault-reconciler.json`) and, on the zone's first node, the cluster's recovery key (`vault-recovery.json`)
([The vault node](#the-vault-node)). A host that runs no node keeps none of these files, and the step has nothing to do. Without it, the node could
not start once the old key is deleted, and a zone of one node would lose its seal key and its recovery key.

The rotation holds the service's lock from step 2 until the service runs again
([Commands that stop a service](#commands-that-stop-a-service)). The host service keeps running meanwhile, and its watch leaves that service alone,
so it never starts the stopped service or changes its state login during the rotation. A rotation never changes a state login's password: the
password stays in the service's store, encrypted by the store's own key, and only the key files are written again under the new master key.

When every service is done, the new key becomes the master key, the old one is deleted, and `dbdatakit status` shows the date. The host also gives
the date to the console in its answer about the services' health (`master_key` in [The host API](#the-host-api)). A service whose container has not been made yet is counted as done: its key
ring is made under the new key at its first start.

A rotation that stops halfway (the command is interrupted, a service's container fails to start, the machine stops) leaves every key ring
readable. While a rotation is unfinished, each service's endpoint gives two keys: a service not yet done gets the old key first and the new one
second, and a service done gets them the other way round. Each service starts and reads its secrets either way. `dbdatakit status` says the
rotation has not finished, and `dbdatakit key rotate` run again goes on with the services not yet done. `dbdatakit key import` is refused while a
rotation is unfinished, and two rotations never run at once.

Export the key again once the rotation finishes ([Moving the master key to another machine](#moving-the-master-key-to-another-machine)). An export
made before the rotation holds the old key, which no longer opens the services' key rings.

### Moving the master key to another machine

The services' volumes are of no use on a new machine without the master key they were made under. Export it, keep the file and its passphrase apart,
and import it on the machine that takes this host's place before its services start:

```
$ sudo dbdatakit key export /root/dbdatakit-master.yaml
Passphrase:
Confirm passphrase:
The host's master key is in /root/dbdatakit-master.yaml, sealed under the passphrase. ...

# on the new machine
$ sudo dbdatakit key import /root/dbdatakit-master.yaml < passphrase.txt
The host derives the services' keys from the master key 3f9c0a12be47 of /root/dbdatakit-master.yaml from its next start. Restart the host service.
```

At a terminal the command asks for the passphrase without showing what is typed; an export asks twice and does nothing when the two differ. With
standard input piped from a file or another program, as in the import above, the passphrase is its first line. Either way it is at least 12
characters. The file is the secret store's key backup
(`secret-key` in [formats.json](formats.json)): the key sealed with AES-256-GCM under a key derived from the passphrase, and nothing about the machine. An
import makes the imported key the one the services' keys come from; the master key the host had stays in its folder, so importing its own export
undoes the import. A host that already joined a console before the import can no longer open its suite key;
[The host's suite key](#the-hosts-suite-key) says what to do.

## The host in its own image

The host service runs from an image of its own, `dbdatakit-host`, in a container it makes for itself from `host.yaml`. The release pushes the
image beside the services' images, and its `images.json` names it as `host`, by its digest, under the release's attestation. `install.sh` on Linux
and the keeper's VM install the host from it; no program and no unit of the host is on the machine.

The image holds the program and its relay in `/opt/dbdatakit`, with `systemd-creds` and the TPM libraries that seal the master key
(`master_key: tpm`). It is built on ASP.NET Core's runtime image, the one the services' base image starts from, so one update of .NET reaches the
host and the services. It is not built on the services' base image: the host holds the platform's socket, so its image carries only what the host
needs, without DuckDB, Bun, the ODBC drivers or the Kerberos and LDAP tools. Its native parts and their licences are listed in
`dist/images/native-parts-host.txt`. Its entry point is the program, and its command is `serve`.

### Install from the image

`install.sh` installs the host this way ([Install it on Linux](#install-it-on-linux)); so does the seed of the keeper's VM. By hand, one `docker run`
of the image installs the host. The command needs the platform's socket and the host's folders, at the same paths as on the machine:

```
sudo docker run --rm --security-opt label=disable \
  --volume /var/run/docker.sock:/var/run/docker.sock --volume /etc/dbdatakit:/etc/dbdatakit \
  ghcr.io/dbdatasync/dbdatakit-host@sha256:... container install
```

`container install` reads `/etc/dbdatakit/host.yaml`, creates the host's container `dbdatakit` (the settings' `prefix`) from the image it runs in, starts
it, and waits until the host is ready. It prints how long that took. It refuses to run when the host's container is there already. `--image` names
another image, `--settings` another settings file, and `--wait` the seconds to wait (900 by default); `--wait 0` returns once the container is
started. Run through the machine's command before any host runs, it creates the host's container from the image the command names.

The host's container gets what the host needs, and nothing it does not:

- The platform's socket, at its own path, since the host starts the services' containers.
- The host's folders (`folders`, `/etc/dbdatakit` by default) at the same path inside and out, since the host hands these paths to the platform
  for the services' mounts. The settings file's folder is mounted too when it lies outside them.
- `/dev/tpmrm0`, when the master key is sealed to the TPM. `systemd-creds` seals with the TPM's key alone (`--with-key=tpm2`), so the
  container needs no file of the machine's systemd; the sealed key lies in `host-keys` in the host's folders. In a container,
  `systemd-creds has-tpm2` answers `partial`, with `-driver` and `-subsystem`, because systemd does not look at the kernel's TPM there; the host
  takes the device in its container as the driver and seals the key all the same.
- `/etc/dbdatakit-vm`, read-only, when the settings name the keeper's channel.
- The machine's network (`--network host`), so the services' published ports and the keeper's channel are the machine's.
- `--security-opt label=disable`: on a machine that enforces SELinux, a container with the default label may not connect to the platform's socket.
- The restart policy `unless-stopped` on Docker, and `always` on Podman (below).
- The variable `DBDATAKIT_HOST_CONTAINER` with the container's name, which tells the program it runs in its own container.
- A health check, `dbdatakit container health`, asked every second until the host is ready and every 30 seconds after.
- Docker's `json-file` log, at most five files of 10 MB.

The host's own container carries the label `dbdatakit.host.self`, and the containers it manages keep `dbdatakit.host`, so the host never takes its
own container for a service's.

### What the host in its container does differently

In its own container, `serve` does what `serve` run by hand does, with these differences:

- It waits for the lock `host.lock` in the host's folders, where `serve` run by hand stops when another host holds it. A host that takes over in a
  [handover](#a-handover) starts while the other one still holds it.
- It copies its relay from `/opt/dbdatakit/relay` to `relay` in the host's folders, and the services' containers mount that copy, a folder of the
  machine.
- Once every service it started runs and answers its health check, it is ready: it writes the record of its container (below), and
  `container health` answers 0, which the platform reports as `healthy`.
- It writes each entry of its log as one line of JSON with its level ([below](#the-hosts-record-in-its-own-image)).
- With a `channel` section in the settings, it listens on the keeper's channel ([below](#the-keepers-channel-in-the-hosts-container)).
- It takes a handover, an upgrade, a rollback, the finish of an upgrade and a new read of its settings (after `dbdatakit join`) through its control
  socket, `/run/dbdatakit-host/control.sock`, which only commands run in its container reach. The machine's `dbdatakit upgrade` and `dbdatakit
  join` ask it there.
- In the keeper's VM it applies a release the seed left at its start ([Upgrading the host's release](vm-keeper.md#upgrading-the-hosts-release)).

Each service's lock, `<folders>/<service>.lock` ([Commands that stop a service](#commands-that-stop-a-service)), works across containers, since
every container that runs the program mounts the host's folders at the same path: the host's container, a one-off container of the machine's
command, and the two hosts of a handover. In CI, a one-off container of the host image held the Runner's lock while the Runner was stopped, and the
host in its container left the Runner alone until the lock was let go.

### Kept running by the platform

No unit of ours and no compose file keeps the host running: the platform's restart policy does.

- The host's process ends: the platform starts its container again. In CI the host was ready again 6 s after its process was killed, with the services
  it adopted still running.
- Docker restarts, or the machine starts: Docker starts the container again (`unless-stopped`). In CI the services answered again 14 s after
  `systemctl restart docker`.
- An administrator stops the container (`docker stop dbdatakit`): it stays stopped, through a restart of Docker or of the machine, until
  `docker start dbdatakit`. The services' containers keep running meanwhile.

Rootful Podman has no daemon that outlives a restart. At the machine's start its unit `podman-restart.service` starts the containers whose policy is
`always`, and leaves those with `unless-stopped` stopped. So on Podman the host's container has the policy `always`, and the machine needs
`podman-restart.service` enabled: `sudo systemctl enable podman-restart.service`. Ubuntu's Podman 5.7 installs the unit disabled; check it with
`systemctl is-enabled podman-restart.service`. `install.sh` enables it on a machine with Podman. On Podman, a container an administrator stopped starts
again at the next start of the machine.

### The command on the machine

`dbdatakit container wrapper` prints the machine's `dbdatakit` command, a short bash script, which `install.sh` and the VM's seed write as
`/usr/local/bin/dbdatakit`. By hand:

```
sudo docker run --rm --volume /etc/dbdatakit:/etc/dbdatakit ghcr.io/dbdatasync/dbdatakit-host@sha256:... \
  container wrapper --image ghcr.io/dbdatasync/dbdatakit-host@sha256:... > /usr/local/bin/dbdatakit
sudo chmod 0755 /usr/local/bin/dbdatakit
sudo dbdatakit status
```

`--image` names the host image the command runs a one-off container of before any host has been ready, so the first `dbdatakit container install`
and `dbdatakit settings init` work through it too.

The script reads the record the host writes in `/etc/dbdatakit/host-container/` when it is ready: the container's name, the image it runs by its id,
and the options it runs with. Then:

- The host's container runs: the command runs in it (`docker exec`), so `dbdatakit status`, `dbdatakit logs runner` and every command the console
  answers work.
- No host runs: the command runs in a one-off container of the recorded image with the same options, removed when the command ends. The record names
  the image the host last ran ready, so a rollback still works when a new host's container fails at every start.

To choose the platform, it uses Podman when Podman's command is installed and Docker does not answer, else Docker. So on a machine that keeps
Docker's command with Docker stopped, the command reaches the host on Podman. The record is readable by root alone, so the command runs as root. The
program outside a container is not on the machine; run every command through this one. `dbdatakit journal` run outside the host's container says so.

### A handover

The host moves to another image by a handover, in which the running host starts the next host and gives the services to it:

```
sudo dbdatakit container handover --image ghcr.io/dbdatasync/dbdatakit-host@sha256:...
```

The command runs in the host's container and asks `serve` there, which prints each step:

1. The host pulls the image when it is not on the machine.
2. It takes each service's lock, waiting up to two minutes for a command that holds one, such as `key rotate`. While it holds them, it stops the
   services' containers, the console last, and keeps the way back. The state container and the egress sidecar keep running. When a lock is still
   held after two minutes, the handover ends there with nothing changed, and the command names the lock.
3. The way back is in `/etc/dbdatakit/host-container/way-back/`: a copy of `host.yaml` and of each service's host folder. The image of
   before stays named in the host's record.
4. It lets the lock go and starts the next host in a container under its second name: `dbdatakit-next` from `dbdatakit`, and `dbdatakit` from
   `dbdatakit-next`.
5. The next host takes the lock, starts the services, waits for them to answer, and becomes ready.
6. The host that handed over removes its own container. It removes it, where a stop would leave it to the restart policy.

When the next host is not ready within the limit (600 s by default, `--wait` sets it), the handover is refused: the running host removes the next
host's container, takes the lock back, puts `host.yaml` and the services' host folders back from the way back, and starts the services itself. The
command then exits with 1 and prints why, for example `the next host in dbdatakit was not ready within 45 s (other (exit code 1, started again 9
times))`.

The lock makes sure two hosts never manage the containers at once: the next host waits for it while the running host stops the services, and a
refused next host is removed before the running host takes the lock back. A host that waits for the lock is not ready, so the platform reports it
`starting`.

On the runner of CI, a handover to a second image took 11 s from the command to the next host's ready, with the console, the Gateway and the Runner.
A handover to an image whose host fails at its start was refused after its limit of 45 s, and the services answered again 11 s later.

### The host's record in its own image

The host in its container writes each entry to its standard output as one line of JSON, with its level:

```
{"EventId":0,"LogLevel":"Warning","Category":"DbDataKit.Host.ServiceHost","Message":"The runner's container dbdatakit-runner stopped (exit code 0); the host starts it again.","State":{...}}
```

The platform keeps these lines as the container's log, and `dbdatakit journal` reads them back through the platform's API. It prints each entry as
a line of the systemd journal's JSON, which the host on Windows reads over the keeper's channel and copies into the Application event log at each
entry's level:

```
$ sudo dbdatakit journal --since 2026-12-21T10:00:00Z --no-follow
{"MESSAGE":"DbDataKit.Host.ServiceHost[0] The runner's container dbdatakit-runner stopped (exit code 0); the host starts it again.","PRIORITY":"4","__CURSOR":"f4c0b2...@2026-12-21T10:00:03.123456789Z"}
```

- `--since <time>`: the entries from that time on.
- `--boot`: the entries since the machine started.
- `--after <cursor>`: the entries after that one. A cursor names the container, so after a handover a cursor of the host before gives every entry of
  the host that took over.
- Without `--no-follow`, the command then prints each new entry until it is stopped.

A line the program writes as plain text is an entry at the level of its stream: information on standard output, error on standard error.

### The keeper's channel in the host's container

In the keeper's VM, the host's container listens on the keeper's channel itself. The seed names the channel in the settings as the keeper sets it
up:

```
channel:
  listen: vsock          # QEMU; on Hyper-V: listen: tcp, from: 10.78.70.1
```

The host reads the channel's key from `/etc/dbdatakit-vm/channel.key`, mounted read-only, and runs each command the keeper sends with its own
program, in its container. `dbdatakit vm run --folder <vm> -- status` on the machine then reaches the host in its container. Docker's default
seccomp profile refuses a vsock socket, so with `listen: vsock` the host's container runs with `--security-opt seccomp=unconfined`. In a handover
the next host listens once the host before it has let the channel's port go; it tries again each second.

### SELinux and the host's container

On Fedora CoreOS with SELinux enforcing, CI ran a container of the host image with each label and checked two things: that it could ask the
platform's socket for the platform's version, and that it could write in `/etc/dbdatakit` and read the keeper's key in `/etc/dbdatakit-vm`.

| Label | The platform's socket | The host's folders and the keeper's key |
| --- | --- | --- |
| The default (`container_t`) | refused | refused |
| `label=type:container_engine_t` | refused | refused |
| `label=type:spc_t` | works | works |
| `label=disable` | works | works |

`container_t` and `container_engine_t` are confined types: the policy lets them use only files labelled for containers, and the socket, the
host's folders and the keeper's key are not. `spc_t`, the type of a super-privileged container, is the narrowest that works. `label=disable` runs
the container as `spc_t`, so the host's container takes `--security-opt label=disable`, which Docker and Podman both accept. A container that holds
the platform's socket can already start a privileged container, so `spc_t` gives the host no access it would not have through the socket.

## The host on Windows (wslc)

The default way to run the suite on Windows is the keeper's VM ([On Windows, in the VM keeper's VM](#on-windows-in-the-vm-keepers-vm)). The services'
containers can instead run in one wslc session, which this section describes: the host handles what wslc does badly. The host program for wslc is not
built. This section describes the parts built for it (the libraries `DbDataKit.Sandbox`, `DbDataKit.Sandbox.Wslc` and `DbDataKit.Host`, and the script
`dist/wsl-install.ps1`) and what the lab found on Windows Server 2025 with wslc 3.0.5 and 3.1.0 (`testenv/windows-domain/`).

### Installing WSL

`dist/wsl.json` names the WSL release the suite is tested on: its version, the MSI's file name and address, and the MSI's SHA-256. It is the one
place the version is written. The tested release is 3.0.5, the stable one; GitHub's `windows-2025` runners have it, so CI tests what the install puts on a machine. A newer release, a pre-release included, is adopted by changing `wsl.json` after the suite has been run on it. The install script `dist/wsl-install.ps1` and the host's start-up check both read it.

The script, run from an elevated prompt (Scoop's install runs it):

1. Turns on the Windows features `Microsoft-Windows-Subsystem-Linux` and `VirtualMachinePlatform`. They are off on a fresh Windows Server 2025, and
   with them off `wsl.exe` is a stub that answers "not installed" to every command.
2. Downloads the MSI from the address in `wsl.json` and checks its SHA-256. A file with another hash is not installed. It then installs the MSI,
   unless the installed WSL already has the tested version. A newer WSL is replaced too.
3. Exits with 3010 and a warning when Windows has to restart, and with 0 otherwise. It never restarts Windows.

The script uses neither `wsl --install` nor winget: on Windows Server 2025 the first finds the stub and the second cannot open its package index
(`0x8a15000f`).

At its start the host runs `wsl.exe --version` as a process with a 30-second limit (`WslStartCheck`) and compares the answer with `wsl.json`. The
installed WSL is the tested one: nothing is said. It is a later one: the host starts, and writes a warning that the suite was not run on it. It is
an earlier one, or `wsl.exe` is missing or does not answer: the host does not start the session, and says so with the install script's name.

### One owner calls wslc, one call at a time

The code that calls wslc is straight-line. One class, `WslcSessionOwner`, owns the session, its containers and the handlers and streams on them.
Every call into wslc is a request on one queue, and one loop takes the requests in order and runs each to its end. Nothing calls wslc from a thread of its
own, and no call is abandoned when it takes long: wslc's error after a long wait says why it failed, and the session a call left behind keeps its disk
open until Windows restarts. A watchdog reads only the name and start time of the call in progress; every 30 seconds it logs that the call has been
running for so long, and it tells the console that the host is blocked. It never calls wslc.

Commands of wslc itself (`wslc.exe`, `wsl.exe`) run as processes with a time limit, and are ended with their children when it passes (`WslcCommand`).
A hang there stops that process only.

### The order of a clean stop

The owner ends a session in this order (`WslcLinearStop`; the sandbox launcher's stop uses the same steps):

1. Remove the event handlers on every open container and process.
2. Stop each relay's channel from writing, then close its streams (standard input, output and error of each process), then dispose the channel. A
   Close frame is therefore never written into a closed pipe.
3. Stop each container with `SIGTERM` and five seconds, so a service finishes its writes to the state database.
4. Delete the containers. Networks and volumes stay.
5. `Terminate` the session, then release it.

Every step is logged with its time and, when it fails, wslc's error with its HRESULT and message, and a failing step does not stop the next one. In the
lab the first four steps took 0.3 to 0.6 s each and `Terminate` 0.6 to 1.3 s when it returned.

### What the lab measured

Windows Server 2025 under KVM (`testenv/windows-domain`), `srv1` restarted before each attempt. A session is "stuck" when the next process's session
does not start within 120 seconds, with `0x800700B7` (the name exists) or `0x80070020` (the disk is in use), and only a restart of Windows frees it.

| What ran before the stop | Stop | wslc 3.1.0, stuck | wslc 3.0.5, stuck |
| --- | --- | --- | --- |
| nothing | today's (the session released, not ended) | 0 of 5 | 0 of 5 |
| nothing | linear | 0 of 5 | 0 of 5 |
| 1 or 10 concurrent downloads | today's | 0 of 3 | not run |
| 50 concurrent downloads of 16 MiB, half through the front and half straight | today's | 7 of 7 | 4 of 5 |
| the same | linear | 7 of 7 | 5 of 5 |
| the same, the front's upstream connections closed first | linear | 7 of 7 | not run |
| the same, straight from the published port only | today's | 2 of 3 | not run |
| the SDK loaded an image after the session started | today's | 4 of 5 | 3 of 5 |
| the same | linear | 3 of 5 | 5 of 5 |

The standard cycle, which the host repeats at every restart of its process (start the session, start the two containers, one request through each,
stop gracefully, start again), ended 30 of 30 cycles on 3.0.5 with each stop, taking 15 to 21 s per cycle, and 50 of 50 cycles with each of four
stops on 3.1.0 in an earlier run. At the stop the host process had one established connection into the session's published ports in those cycles,
none in the runs that loaded an image, and 25 established and 25 closing (TimeWait) in the 50-download runs that did not end.

With wslc's own command line and stock software, no code of the suite: `wslc load` of an image then `wslc system session terminate` did not return in 180
seconds 5 of 5 times on 3.1.0 (once 900 s), 5 of 5 on 3.0.5, and 2 of 3 in a later run on 3.1.0; the same without the load returned in 0.7 s 3 of 3. A guest
`sync`, a listing, a wait of 2, 30 or 120 seconds, Windows Defender exclusions for the session's storage, and Defender's real-time protection off did not
change it. 50 concurrent `curl.exe` downloads from `python -m http.server` in a container left the end not returning 3 of 7 times on 3.1.0.

So the hang is in wslc and the host's own code does not cause it: the order of the stop, running the stop on another thread or not, and the front's
connections made no difference. Nothing the host can do avoids the two triggers, an image load into a session that is in use and many concurrent
connections to a published port. What exists is detection of the state and the message below.

### A persistent session

wslc's session manager takes two flags the public SDK never passes: `Persistent` (the session stays after its last reference is released) and
`OpenExisting` (open the session when its name is in use). Called through wslc's compatibility COM interface (`dbdatakit-spike session-flags`, which
needs `CoSetProxyBlanket` at the impersonation level first), on 3.1.0:

- A session made with `Persistent` stayed listed after its creator process was killed (3 of 3), and a new process reopened it with
  `Persistent|OpenExisting` in 2 to 3 ms (10 of 10).
- Every call into a session made that way answered `E_FAIL` (`0x80004005`, "Unspecified error") after about 2.5 seconds, from our own client and from
  `wslc --session <name> images` alike, with the VM running. Larger storage (256 GB), 4 GB of memory and a 120-second boot timeout changed nothing, so
  what a usable session needs from its creator is not known.
- The SDK's `Session` cannot adopt a session made another way, so a host that joined such a session would call the compatibility interface for every
  container, volume, network and process call.

Nothing in the suite uses persistent sessions.

### If a session will not start

The host reads the error of the start and retries with a wait that doubles from 5 seconds to a minute (`SessionStart`). A session whose name or disk is
still held answers `0x800700B7` or `0x80070020`. After six attempts the host writes this one message to its log, and tries once every ten minutes in
case someone freed the session:

```
The wslc session 'dbdatakit' did not start: 0x800700B7 Cannot create a file when that file already exists. The session that ran before it is still held: its virtual machine and its storage stay in use, and WSLService cannot stop. Windows must be restarted; then start the service. The host stopped retrying in a tight loop and tries again every 10 minutes. It does not restart Windows itself.
```

The text is defined once (`SessionRestartNotice`). Showing it on the console and in the event log is not built yet. The host never restarts Windows.

What frees a held session:

- A restart of Windows: 9 of 9 times (and the only thing that did).
- Nothing else worked in 9 of 9 stuck states: `wslc system session terminate` run as the service's account or as an administrator (it returns 0 and frees
  nothing), `hcsdiag` (it does not return), ending the VM worker `vmwp.exe` (Windows says there is no running instance) or the session's
  `wslcsession.exe`, stopping `WSLService` and ending its process (it restarts, the disk stays held), stopping `vmcompute` (it stays stopping), and
  starting the session under another name over the same storage (the disk is held).

Because each of those stops other WSL work on the machine and none worked, the host tries none of them but the first.

### Memory

wslc limits the memory of the whole session and never of a container. A container that uses more than the session has fills it, and every object of
the session then fails with `0x80010108`. In the lab a container held 5 GiB in a 4 GiB session without being stopped (2 of 2 runs on each version);
the session survived.

The host reads each container's memory in use through the platform (`IContainerMemory`) every watch. When the containers together use more than 90
percent of the session's memory in three looks in a row, the host stops the container that uses the most; the watch then starts it again like any
container that stopped (see [Watching the containers](#watching-the-containers)). A single look over the limit restarts nothing.

### Published ports

A port a container publishes in wslc listens on the host's loopback (`127.0.0.1`) only. Other machines reach a service through the Windows front
([the planned front](#planned-changes)), and the host never puts a port proxy (`netsh interface portproxy`) on a published port: with a proxy on a
published port the session does not start (`0x8007271D`), and every attempt leaves a `wslcsession` process behind (24 after 15 minutes in the lab).

### Host folders and volumes

A host folder mounted into a container is slow for many small files: 500 files of 1 KiB took 1.4 seconds to write in a host folder and 0.1 second on
a volume. The host keeps a service's files with many small files, its database and its caches, on a volume made with
`WslcCreateSessionVhdVolume`, owned by the image's user, and uses a host folder only for the files Windows has to see, such as the settings file.
Inside the container a host folder shows as owned by root with mode 777, and what the container writes there is owned on Windows by the service's
account.

## Planned changes

- **Planned:** a SQL Server container the host starts as the state database.
- **Planned, once wslc is stable:** the host service runs on Windows on wslc as well as in the keeper's VM, with [the Windows front](#the-windows-front) in front of it. There the containers end when the host's session ends, so the host starts them again at
  its start instead of adopting them. The host keeps its master key under DPAPI for the machine, and starts each container's relay with wslc's process
  calls.
- **Planned:** the host's backup command, which copies `host.yaml` beside the machine's part of the backup set, `/etc/dbdatakit/backups`. The
  host's keys (`host-keys/`) never go there as they are: the set holds each service's encrypted secret store, and the master key beside it would
  open every one. Only an export of the keys encrypted to the suite's recovery key may leave the machine.
- **Planned:** an upgrade on a machine whose `host.yaml` has no `state` section keeps its way back in the backup set: a snapshot of each service,
  taken with the services stopped, which `dbdatakit upgrade rollback` restores. Until then the host refuses that upgrade, and the way back of an
  upgrade holds the state and the host folders, not the services' volumes.
- **Planned:** sandboxed runs on wslc, once wslc is stable. On Windows they run in the keeper's VM today, on gVisor ([gVisor](#gvisor)).
- **Planned:** the gateway network on wslc once it is stable and the lab's checks ([On Windows (wslc)](#on-windows-wslc)) show how.
