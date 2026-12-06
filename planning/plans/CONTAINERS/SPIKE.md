# CONTAINERS: the proving spike

What has to be true for the plan [CONTAINERS](../CONTAINERS.md) to work, and the spike package that checks it: a standalone spike package the owner runs in a test
domain, which writes every result to one folder to send back. It is the task CTRIMAGE-1. Code from it that is worth keeping is adapted by the tasks
that need it (named under each part below), never shipped as it is.

## What the plan rests on

The plan is proved when each of these holds, or its failure has a recorded way around it:

1. **wslc runs the services as a Windows service would.** A session under a virtual account starts at boot with nobody signed in, survives a
   restart of the host service's process and is seen to end and comes back after `wsl --shutdown` or a restart of `WSLService`.
2. **Services are separated inside the VM.** Each service image's `USER` is the user its container runs as; a volume made with
   `WslcCreateSessionVhdVolume` is owned by that user and keeps its data across a session restart; one container cannot see another's volume.
3. **Runs are separated.** A run sees only its own folder: the cost of a volume per run, or a host folder per run with a socket that reaches the
   Runner's container, is measured and one is chosen.
4. **The Windows front works and is light.** HTTP.sys in the host service signs a person in with Windows (Kerberos, and NTLM where a browser falls
   back to it), sees the client's real address, and forwards to a container over loopback with a signed header; HTTP/2 and gRPC pass through; the
   throughput through the front is close to the direct path.
5. **Kerberos works inside a container.** A keytab made from a password (AES only) signs in to SQL Server, PostgreSQL, HTTP and LDAP; a service in
   a container accepts a person's ticket for an SPN and reads their groups from LDAP; inside wslc on a domain-joined host as well as under Docker on
   Linux.
6. **The VM's limits are known.** Which seccomp or AppArmor profile and capabilities a container gets; what happens when one container exhausts the
   session's memory and whether the memory returns to Windows; clock drift over days; several days of running.
7. **A container reaches a Windows service on the host** (the ODBC proxy's path) through wslc's host loopback setting, and what else on the host's
   loopback it can then reach is recorded.

## What the owner needs

- A **test domain**, with rights to create a user account and register an SPN on it (`setspn`), or a domain administrator to do it once.
- A **domain-joined Windows Server 2025** (or 2022) with virtualization enabled and WSL 3.0.5 or later installed (`wsl --install --no-distribution`,
  then a restart), administrator rights, and access to `mcr.microsoft.com` and `ghcr.io` (or the images loaded from files).
- A **second domain-joined Windows machine** on the same network, with PowerShell and a browser, for the checks from another machine.
- A **service account** with a known password and AES enabled (`msDS-SupportedEncryptionTypes` = 24), for the Kerberos checks.
- Optional, each check is skipped when its setting is empty: a **SQL Server** with Windows authentication and a login for the service account; a
  **PostgreSQL** with GSSAPI; an **IIS site** with Windows authentication.
- Optional: a **Linux machine** with Docker, to run the container checks (5) under Docker against the same domain.

## The spike package

One zip, built by CI from the repository:

- `spike.ps1`: the only command the owner runs, as an administrator, in phases: `check` (prerequisites, nothing changed), `install` (the spike's
  service, its folders and firewall rules), `run` (every check that needs no restart), `after-reboot` (after the owner restarts the machine),
  `soak` (leaves the services running and records them), `collect` (gathers everything into `results.zip`) and `remove` (takes everything away).
- `spike.settings.psd1`: what the owner fills in: the domain, the service account (its password is asked for when needed and kept only in memory),
  the SPN's host name, the second machine's name, and the optional servers.
- `dbdatakit-spike.exe`: a self-contained Windows program that stands in for the host service: it runs as a Windows service under a virtual
  account, keeps the wslc session, makes the volumes and containers, and serves the Windows front (ASP.NET Core on HTTP.sys with Negotiate, and a
  reverse proxy to the containers). `spike.ps1` asks it for each check on its control port, `http://localhost:18481/spike-control/`, which
  answers this machine only and a caller with the token in `control.token` (readable by administrators and the service only); a password a check
  needs goes in the call's body, and the service passes it to the container's probe on standard input without storing it.
- `images/`: the spike's base image, two service images built on it with different users, and a run image, as Dockerfiles and as image files CI
  built, so a machine that cannot pull still runs the spike package. CI builds them with Docker on Linux and saves them to one file, which the
  spike's service loads into its session at its first start; rebuilding them needs the repository and Docker on Linux (`images/build-images.sh`).
- `spike-probe`: a small Linux .NET program in the images that runs each check inside a container (its own user, capabilities, profile, a socket
  server and client, an HTTP server that echoes the front's header, a memory hog, the Kerberos sign-ins and a Negotiate endpoint with a keytab).
- `remote-check.ps1`: run on the second machine; it signs in through the front with the signed-in Windows user, reads back the identity and address
  the container saw, and measures throughput through the front and directly.
- `linux-check.sh`: the container checks under Docker on Linux, against the same domain.

The package is built from `Shared/tests/DbDataKit.Containers.Spike` (the Windows program, and the scripts, settings and Dockerfiles in its
`package` folder) and `Shared/tests/DbDataKit.Containers.Spike.Probe` (the probe). The owner's steps, what each check needs and what `install`
changes on the machine are in `package/README.md`, which the zip carries.

## The checks

Each check writes one record to `results.json` (its id, what it checks, pass, fail, skipped with the reason, or a measurement) and its raw output
to a file of its own; `results.md` lists them for a person.

| Id | Checks | Needs the domain | Runs in CI |
| --- | --- | --- | --- |
| S01 | The machine: Windows version, WSL and wslc version, domain membership, virtualization, Defender | no | yes |
| S02 | A session from the spike's service under a virtual account, with its data folder's access list | no | yes |
| S03 | The service set to start automatically: after `after-reboot`, the session was started with nobody signed in, and how long it took | no | no (a restart) |
| S04 | The spike's service process restarted: whether the containers survived and the session came back | no | yes |
| S05 | `wsl --shutdown` and a restart of `WSLService`: the session's end is seen and it comes back | no | yes |
| S06 | Two service images with different users: each container runs as its image's user | no | yes |
| S07 | A volume per service made with `WslcCreateSessionVhdVolume` and an owner: owned by the image's user, its data kept across a session restart, not visible to the other container | no | yes |
| S08 | A host folder mounted for configuration: read and write from the container, the owner and mode seen inside, small-file speed | no | yes |
| S09 | Two containers over container networking by name, and over a Unix socket on a volume they share | no | yes |
| S10 | A folder per run: the time to make and remove a volume (twenty times), and a socket in a per-run host folder reaching another container | no | yes |
| S11 | A container's capabilities, seccomp and AppArmor state, `no_new_privs`, and whether it can write its root | no | yes |
| S12 | One container exhausting the session's memory: which process is stopped, the other container's state, and the session's memory seen by Windows before and after | no | yes |
| S13 | Host loopback: a container reaches a listener on the Windows host's 127.0.0.1 by wslc's host name; which other host ports it reaches | no | yes |
| S14 | Outbound: DNS (A and SRV records of the domain), and TCP to the domain controllers (88, 389), to SQL Server (1433) and to a web address, with the machine's proxy settings recorded | yes (in part) | in part |
| S15 | The front: HTTP.sys on a port of the machine forwards to a container; the header the container receives is signed and names the client address; a request to the container's loopback port with no valid header is marked unsigned | no | yes |
| S16 | The front with Windows sign-in, from the second machine: Kerberos with the signed-in user, the user principal name and group SIDs passed to the container; NTLM when the address is not in the intranet zone | yes | no |
| S17 | The front's throughput from the second machine: a 1 GB download and an HTTP/2 gRPC stream, through the front and to a published port directly | no | in part (from the same machine) |
| S18 | The client address a container sees on a port published directly by wslc, from the second machine | no | no |
| S19 | A keytab made from the service account's password in a container (AES only), `kinit -k`, and the ticket's encryption type | yes | under Docker, against Samba AD |
| S20 | With that ticket, from .NET in the container: SQL Server with integrated security, PostgreSQL with GSSAPI, `HttpClient` Negotiate to the IIS site, an LDAP GSSAPI bind reading a user's `tokenGroups` | yes | in part: under Docker, against Samba AD, with PostgreSQL, HTTP Negotiate and LDAP (not SQL Server) |
| S21 | A Negotiate endpoint in a container accepting a person's ticket for `HTTP/<name>` registered on the service account, from the keytab, with the groups read from LDAP | yes | under Docker, against Samba AD |
| S23 | S19 to S21 repeated under Docker on Linux (`linux-check.sh`) | yes | against Samba AD |
| S24 | The soak: the containers' health every minute, the clock difference between the container and Windows, and the session's memory, for as long as the owner leaves it | no | no |
| S25 | The host channel, in a second wslc session with host loopback off: the host starts a relay process in each of two service containers, serving a Unix socket there, and serves their calls, telling them apart by the relay that carried each call; two container networks in the session, each reaching only its own containers; a run on its own volume, with no network, reaching the Runner's socket inside the Runner's container through relays the host carries, with inputs the host copied into its volume, the package's files on a read-only volume the host made, and its outputs handed back; each step timed | no | yes, and under Docker on Linux (`spike-probe host-check`) |

S17's gRPC stream is gRPC's framing over HTTP/2 with `grpc-status` in the trailers, without generated code: it shows what gRPC needs of the path
(HTTP/2 end to end, streaming, trailers). Flight SQL through the front is tried by CTRHOST-8 in its own tests.

SSAS is not a check of the spike: the ODBC proxy reads it with ADOMD.NET, and ODBCPROXY-5 tests that itself.

## How CI runs it

A job of `sandbox-wslc.yml` on Windows Server 2025 builds the spike package and runs `spike.ps1 run -NoDomain`, which runs every check marked "yes" above and
skips the rest naming why. The same job publishes the spike package's zip as an artifact, which is what the owner downloads.

The images are built by a job on Linux with Docker (`spike-images`), saved to one file, and loaded into the wslc session by the spike's service; the
Windows job (`spike`) makes the package, runs `spike.ps1 install`, `run`, `collect` and `remove` with `-NoDomain`, and publishes the package
(`dbdatakit-spike`) and the results (`dbdatakit-spike-results`).

The Linux job also runs the Kerberos checks S19 to S21 in the first service image against a domain: testenv's profile `samba-ad`, Samba 4 as an
Active Directory domain controller built from Ubuntu's own Samba packages (realm `DBKIT.TEST`, `docs/testing-environment.md`). It starts the DC and a PostgreSQL beside it that signs in
with GSSAPI only (`testenv/samba-ad/postgres-gss.sh`, a container of its own, so the `postgres` profile stays as other suites test it), then runs `linux-check.sh` against them, as the owner runs it against the test domain. A
person, `ana`, signs in from the container to the Negotiate endpoint with her own ticket. Its records are the artifact `spike-linux-results`. SQL
Server is not tried there: SQL Server on Linux signs in with Active Directory only after a keytab and `mssql-conf` setup of its own, which this
check does not need to prove the keytab and the ticket. Both jobs run whenever the Sandbox wslc check runs, for a change to the sandbox's
files or the spike's.

## What CI found (no domain)

The spike's job ran on GitHub's Windows Server 2025 runner (WSL 3.0.5, 16 GB, 4 processors, not joined to a domain); the last run is
[47647828276](https://github.com/DbDataSync/DbDataKit/actions/runs/47647828276), whose artifact `dbdatakit-spike-results` holds the records. What
held in every run, and what it measured:

- **The service and its session (S02).** The service under `NT SERVICE\DbDataKitSpike`, in Windows session 0, starts its wslc session with storage
  in its own data folder; loading the four images from the package's file takes 8 seconds, the first start with both containers 16 to 20 seconds,
  later starts 4 to 7 seconds.
- **Users and volumes (S06, S07).** Each container runs as its image's `USER` (10101, 10102). `WslcCreateSessionVhdVolume` with an owner makes an
  ext4 volume owned by that user and group (mode 755); the other service's user cannot write it when it is mounted into its container by mistake;
  the data is kept across a session restart.
- **A restart of the service's process (S04).** The containers do not survive it: the new process finds them `Exited` and makes them again; the
  volumes keep their data. After a graceful restart the service is ready again in about 8 seconds. After the process is killed, the old session can
  keep its name: in three of four runs a new session of that name was refused (`0x800700B7`, already exists) for two minutes or more.
  `wsl --shutdown` did not free it; in the two runs that went on to restart WSLService, that freed it. In the fourth run the name was free within
  11 seconds.
- **WSL's own restarts (S05).** `wsl --shutdown` does not end the service's wslc session. A restart of WSLService does: the session's `Terminated`
  event arrives within about a second (reason `Shutdown`), or, in one run, the end was only seen by a call that failed, and the first start after it
  blocked for two minutes on COM activation (`0x80080005`). The session and its containers were back after 8 to 130 seconds.
- **A host folder (S08).** A host folder appears inside as `virtiofs`, every file owned by root with mode 777; what the container writes is owned on
  Windows by the service's account. 500 files of 1 KiB take about 1 second to write in a host folder and 0.1 second on a volume; reading them, 0.35
  against 0.007 seconds.
- **Containers together (S09).** Two containers on a session network reach each other by name, and over a Unix socket on a volume they share
  (mode 0770, group 10100).
- **Per-run folders (S10).** A 256 MiB volume takes about 0.27 seconds to make and 0.1 second to remove, and a run with its own volume about 0.7
  seconds. A run reaches no socket in its host folder: connecting to the Runner's socket there is refused (permission denied), though the Runner's
  container listens on it. A run sees no Windows folder but its own.
- **The container's profile (S11).** With every capability dropped a service has none, its root is not writable by its user, seccomp is in filter
  mode, `no_new_privs` is not set, no AppArmor label can be read, and the cgroup sets no memory or process limit. wslc's default for a container that
  drops nothing is Docker's usual set of 14 capabilities. The base image holds 13 setuid or setgid files (`su`, `mount`, `chfn` and others).
- **Memory (S12).** In a 4 GiB session a container took 5 GiB and was not stopped within two minutes; both services kept answering. Windows shows
  the session's memory as the process `vmmemdbdatakit-spike`, which grew to about 3.4 GB and fell back under 0.8 GB a minute after the container
  was removed.
- **Host loopback (S13).** A container reaches the host's loopback by the name given to the session (`spike-host`, 169.254.73.254), already on the
  session's first start. It reaches every TCP listener of the host, those bound to 127.0.0.1 only among them (29 of 29 tried, RDP, SMB, WinRM and
  the spike's control port included).
- **Outbound (S14).** DNS resolves through a resolver inside the session (127.0.0.11); a container connects to an outside address over HTTPS; the
  runner's machine has no proxy.
- **The front (S15, S17 on the same machine).** HTTP.sys forwards to the container with the signed header naming the client; a request straight to
  the published port is unsigned, and a forged header is refused; a header a client sends through the front is replaced. Signed in with Windows on
  the same machine, the container is told the user and 13 SIDs. A container sees every request on a published port as coming from wslc's gateway
  (169.254.73.254), not from the client. Through the front, a 256 MiB download ran at 170 to 350 MiB/s (HTTP/1.1 and HTTP/2) and a gRPC-framed HTTP/2
  stream with its trailers at about 80 MiB/s.

- **Kerberos in a container against Samba AD (S19 to S21 under Docker, S23).** In run
  [47690602165](https://github.com/DbDataSync/DbDataKit/actions/runs/47690602165), artifact `spike-linux-results`: the keytab made from the service
  account's password with Active Directory's salt (`DBKIT.TESTsvc-dbdatakit`) and its key version (2, read with `kvno` of the SPN) gives an
  AES-256 ticket with `kinit -k`; with it the container signs in to PostgreSQL with GSSAPI, to the Negotiate endpoint over HTTP, and binds to
  LDAP with GSSAPI, reading a person's `tokenGroups`. The Negotiate endpoint accepts the person `ana`'s ticket for `HTTP/app.dbkit.test` from the
  keytab and reads her group from LDAP. ASP.NET Core's Negotiate handler fails with a server error (`NullReferenceException` in
  `LdapAdapter.RetrieveClaimsAsync`) for an account that is in no group but its primary one; the test domain puts the service account in a group,
  and KERBEROS-5 has to handle such an account.

Not run in CI: S03 (a restart of the machine), S16, S18 (a second machine), S19 to S21 inside wslc and against Active Directory itself, S24 (the
soak).

## What the results decide

- The choice between a volume and a host folder per run (CTRSANDBOX-2).
- Whether the front carries the Gateway's Flight SQL, or Flight SQL is published directly (CTRHOST-8).
- Whether the session must be restarted or recreated by the host service after a WSL update, and how the host service learns of it (CTRHOST-2).
- How much memory the session needs for the four services and the runs, and whether a container's memory has to be watched by the host service.
- Kerberos and Windows sign-in on Linux (KERBEROS-2, KERBEROS-3, KERBEROS-5).

The session that receives `results.zip` writes the results into [DIRECTION.md](DIRECTION.md) and changes the tasks they decide.

## Code worth keeping

- The front (HTTP.sys, Negotiate, the reverse proxy, the signed header) is the start of CTRHOST-8.
- The session, volume and container code is the start of CTRHOST-2, beside `DbDataKit.Sandbox.Wslc`.
- The probe's Kerberos and Negotiate code is the start of KERBEROS-3 and KERBEROS-5; its keytab writer (AES keys from a password, MIT's keytab
  format, checked against RFC 3961 and 3962 and MIT's ktutil in `DbDataKit.Containers.Spike.Tests`) is the start of KERBEROS-2.
- The Dockerfiles are the start of CTRIMAGE-2.
