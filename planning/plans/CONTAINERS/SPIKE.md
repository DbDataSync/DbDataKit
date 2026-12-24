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

The Shared CI job `kerberos-domain` (`shared-ci.yml`) runs the Kerberos checks S19 to S21 in the first service image against a domain: testenv's profile `samba-ad`, Samba 4 as an
Active Directory domain controller built from Ubuntu's own Samba packages (realm `DBKIT.TEST`, `docs/testing-environment.md`). It starts the DC and a PostgreSQL beside it that signs in
with GSSAPI only (`testenv/samba-ad/postgres-gss.sh`, a container of its own, so the `postgres` profile stays as other suites test it), then runs `linux-check.sh` against them, as the owner runs it against the test domain. A
person, `ana`, signs in from the container to the Negotiate endpoint with her own ticket. Its records are the artifact `spike-linux-results`. SQL
Server is not tried there: SQL Server on Linux signs in with Active Directory only after a keytab and `mssql-conf` setup of its own, which this
check does not need to prove the keytab and the ticket. A pull request runs that job when it changes the Kerberos code, testenv's `samba-ad` or the
spike's files. The Linux job of `sandbox-wslc.yml` runs S25 under Docker: `spike-probe host-check`, run on the runner itself, plays the host with Docker's command line (its record is the artifact `spike-s25-linux`). Both jobs of `sandbox-wslc.yml` run whenever the Sandbox wslc check is started by hand.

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

- **The host channel (S25), on wslc and under Docker.** In run
  [47711784303](https://github.com/DbDataSync/DbDataKit/actions/runs/47711784303) the check passed on the Windows runner, in a second wslc session
  started with host loopback off (record `S25.service.json` in `dbdatakit-spike-results`), and under Docker on the Linux runner (artifact
  `spike-s25-linux`). The same code ran on both: `HostChannel.cs` in the probe's folder, with wslc's API on Windows and Docker's command line
  on Linux. What held on both:
  - **A relay per container names the caller.** The service starts `spike-probe relay --socket /tmp/dbdatakit-host/host.sock` in each of two
    running service containers, through wslc's process calls (`docker exec -i` on Linux), and carries its frames over the process's standard
    input and output. A call from svc-a that claims to be svc-b in a header is answered as svc-a, and the other way round. 101 calls were asked and
    101 answered.
  - **Two networks in one session.** svc-a and svc-b on one network reach each other by name. svc-c on the second network does not resolve svc-a's
    name, and svc-a neither resolves svc-c's name nor connects to its address.
  - **A run reaches the Runner through the host.** The service makes a 256 MiB volume for the run, owned by the run image's user, and a volume for
    the package, which a container of the base image fills once. The run's container has no network and mounts its own volume and the package's
    volume read-only. Its first process is the relay. The service copies three input files (4 MiB) into the run's volume with `tar -x`, run as a
    process in the run's container. The run's command finds them and reads the package. Its write to the package is refused (read-only file
    system), and it reaches no address. Its calls to `/tmp/dbdatakit-relay/runner.sock` reach the Runner's socket inside svc-a, as svc-a's user
    10101. The service carries each connection into svc-a through a second relay there, `spike-probe relay --connect /tmp/runner/runner.sock`.
    The service then takes the outputs back with `tar -c` and receives both files.
  - **With host loopback off, a container does not reach the host.** The session's host name does not resolve, and 169.254.73.254 refuses the
    port of the host's loopback listener, which S13's session reaches.

  What each step took, on wslc and under Docker on Linux (milliseconds unless marked):

  | Step | wslc | Docker |
  | --- | --- | --- |
  | Start a relay process in a running container until it listens | 104 to 129 | 86 to 92 |
  | A call to the host through a container's relay: first, then the mean of 49 more on one connection | 62 to 67, then 1.5 to 2.1 | 39 to 103, then 0.4 |
  | 64 MiB from the host to a container through its relay | 85 MiB/s | 273 MiB/s |
  | 64 MiB over a Unix socket inside the container, with no relay | 533 MiB/s | 679 MiB/s |
  | Make and fill the package volume (a container of its own) | 937 | 304 |
  | Make the run's 256 MiB volume | 241 | 270 |
  | Start the run's container with the relay first, until it listens | 425 | 177 |
  | Copy the inputs in (3 files, 4 MiB) | 114 | 60 |
  | The run's command (a `dotnet` process start included) | 1981 | 701 |
  | A call from the run to the Runner: first, then the mean of 49 more | 94, then 2.8 | 69, then 1.1 |
  | 64 MiB from the Runner to the run through two relays and the host | 42 MiB/s | 154 MiB/s |
  | Hand the outputs back (2 files, 1 MiB) | 80 | 57 |
  | End the run: close the relay, remove its container and volume | 329 | 160 |
  | The whole run, from the package volume to its removal | 4134 | 1749 |
  | Start the second wslc session, load the images, end the session | 29, 9631, 417 | |

  Two runs before this one failed and showed limits of the code, not of wslc. In the first, the stand-in for the host's API threw an unexpected
  exception when a connection was read after it closed. `RelayChannel` then ended every connection of that container, and the next call hung. In
  the second, every step passed in 47 seconds, but ending the second session did not return and the next restart of WSLService (S05) hung. The
  stand-in now answers such a read with the end of the stream. The check now closes every stream of its processes, standard error included, and
  ends the session on a thread of its own with a time limit. The session then ended in 0.4 seconds. The run does not prove which of the two
  changes made the difference.

Not run in CI: S03 (a restart of the machine), S16, S18 (a second machine), S19 to S21 inside wslc and against Active Directory itself, S24 (the
soak).

## What the lab found (domain)

The spike ran in the test-domain lab (`testenv/windows-domain/`) on 2026-12-15: `srv1` (Windows Server 2025 Standard Evaluation 24H2, build 26100.32230,
6 processors, 14 GB, joined to `lab.test`, WSL 3.0.5 and wslc 3.0.5.0, SQL Server Express, IIS, Defender on with no exclusions, no Windows updates
installed) and `dc1` as the second machine, with the package of the run [49463112736](https://github.com/DbDataSync/DbDataKit/actions/runs/49463112736)
on `dev`. `results.zip` and the second machine's `remote-results.zip` are kept outside the repository. Not run: S23 (no Linux machine with Docker in the
domain), S18 (the published ports are not reachable), and the soak beyond five samples (0.1 hours; it needs days). The collect step left the second machine's records out of `results.zip` (the zip
was gone from `srv1` when it ran; the records are in `remote-results.zip`).

What held:

- **S01 to S03, S06 to S09, S13, S15, S17, S19, S25 passed.** The service starts at boot six seconds after Windows with nobody signed in and has its
  session and containers ready in 12 seconds (S03); the first start after the install took 29 seconds (S02). The ticket from the service account's
  keytab is AES-256 (S19). The second session with host loopback off keeps two container networks apart: a container on one network reaches none on the
  other, by name or by address (S25).
- **The front signs a person in through Windows (S16, from `dc1` as `LAB\spike-user`).** The front saw `LAB\spike-user` (`spike-user@lab.test`) with 9
  group SIDs and the client address `192.168.150.10`, and passed the same to the container. The check failed because it compares the scheme's label, which
  reads Negotiate for Kerberos and NTLM alike. A run with `klist` in the same logon session shows the service ticket `HTTP/srv1.lab.test @ LAB.TEST`
  (AES-256) next to the person's ticket-granting ticket: the person signed in with Kerberos, through the `HOST` SPN of `srv1`'s computer account. Through
  the front, a 1 GiB download ran at 126 MiB/s over HTTP/1.1 and 118 MiB/s over HTTPS with HTTP/2 (S17, from `dc1`).

What did not, or needs a decision:

- **A killed service process can leave the session stuck until Windows restarts (S04).** The first S04 after the install killed the process; the new one
  was refused the session name for 35 minutes (0x800700B7, attempt 409 and still going), WSLService stayed in `StopPending`, and the session's `vmwp`
  worker from before the kill was still alive. Restarting Windows freed it. The same check run again after the restart finished in a minute: the
  containers do not survive a restart or a kill (the new process finds them `Exited` and makes them again), the volume keeps its data, and the new
  session starts in 13 to 14 seconds. This agrees with CI's three of four runs; in the lab the stuck state needed a Windows restart.
- **`wsl --shutdown` does not end the session; restarting WSLService does (S05).** The service saw the end as the session's Terminated event, reason
  Unknown, and the session came back.
- **A container hogging memory (S12).** A container held 5120 MiB in a session limited to 4096 MB; the VM's memory rose from 727 MB to 4050 MB, the hog
  was still running two minutes later and was stopped, the session survived and both services answered afterwards. Windows saw the VM's process grow
  from 728 MB to 3435 MB and fall back to 790 MB a minute after.
- **Published ports listen on `127.0.0.1` only (S17, S18, S21 from `dc1`).** The ports wslc publishes (18490 to 18493) listen on the host's loopback;
  the firewall rules the spike makes allow them, yet `dc1` cannot connect (the front's ports 18480 and 18443 answer). S17, S18 and S21 from the second
  machine timed out for this reason. A service reached from other machines goes through the front.
- **A container reaches the host through the `spike-host` name, not through the host's own name (S13, S14, S20).** `spike-host` (169.254.73.254) reaches
  the host's loopback listeners and every address's listeners, SQL Server on 1433 and IIS on 80 among them (S13). From a container, `srv1.lab.test:1433`
  and `srv1.lab.test:80` fail with `Invalid argument` (S14), so S20's SQL Server and HTTP sign-ins failed for the same reason.
- **With SQL Server and IIS on another machine (`cli1`), S14 passes and S20 passes but for LDAP.** A container connects to `cli1.lab.test:1433` in 40 ms
  (S14). With the keytab's ticket, SQL Server accepts `LAB\svc-dbdatakit` and IIS answers 200 to a Negotiate sign-in (S20). The LDAP sign-in still fails
  with `A local error occurred`, and the records do not say why.
- **The container's Negotiate endpoint answers 500 to a person's ticket under wslc, and the cause is the LDAP group lookup (S21, S20).** The KDC issued
  `HTTP/spike-app.lab.test @ LAB.TEST` to `LAB\\spike-user` on `dc1`, so the SPN on the service account works. The request reached the endpoint through a
  temporary port proxy on `srv1` (the published port is loopback only) and got an empty 500. The same package under Docker on this machine, against
  the lab's own domain controller, passes S19 and S21: the person's ticket is accepted (200, `authenticationType: Kerberos`, `spike-user@LAB.TEST`),
  and the endpoint's log shows what fails in the 500 case: a `NullReferenceException` in ASP.NET's `LdapAdapter.RetrieveClaimsAsync`, the step
  that reads the person's groups from LDAP. That run names the domain controller as the LDAP server (`--ldap-server dc1.lab.test`); naming the domain
  (`--ldap-server lab.test`) makes the LDAP sign-in fail and the endpoint not start. The spike's settings have no LDAP server, so the wslc run most
  likely reads LDAP from the domain's name, which would explain both S20's `A local error occurred` and this 500. That is inferred: the settings and
  the package's code were not changed to test it. A reverse DNS zone for the lab's network did not change the result. The next step is a spike
  setting for the LDAP server, then S20 and S21 again in wslc.
- **A port proxy on a published port stops the session from starting.** The temporary proxy listened on `0.0.0.0:18492`, and while it was there the
  service could not start its session: every attempt failed with `0x8007271D` (a socket permission error) and left a `wslcsession` process behind (24
  after 15 minutes). Removing the proxy let the next attempt succeed. A forward from another port would not collide.
- **A run's socket (S10).** The Runner's container listens on a socket in a host folder, and a run's container through its own mount of the folder gets
  `Permission denied` on it. Volume work: a 256 MiB volume takes 228 ms to make (mean of 20) and 109 ms to remove; a run with a volume of its own took
  780 ms (mean of 3).
- **A container's rights (S11).** A service container runs as 10101:10100 with no capabilities, a seccomp filter and `no_new_privs` off; it cannot
  write the image's root, create a user namespace or mount, and AppArmor is not readable.

Tasks these touch: CTRHOST-2 (the stuck session after a kill, WSLService, the memory of a container), CTRHOST-8 (published ports on loopback only, so
the front is the way in), CTRSANDBOX-2 (the socket of a run), KERBEROS-3 and KERBEROS-5 (S16 and S20 left open).

## wslc 3.0.5 and 3.1.0 compared (lab)

On 2026-12-16 the lab repeated the checks that CI's known wslc problems come from, on wslc 3.0.5 and then on 3.1.0 (a pre-release published 2026-12-11;
`wsl.3.1.0.0.x64.msi` installed over 3.0.5 on `srv1`, the machine restarted, the same package installed). Each repetition started with a restart of
`srv1`; a check that did not finish in 7 minutes counts as hung. The spike, built against 3.0.5's SDK, installed and ran on 3.1.0 without a change. The
raw records and the harness are in the owner's lab folder (`results-2026-12-15/wslc-3.0.5-vs-3.1.0/`).

| Check | 3.0.5 | 3.1.0 |
| --- | --- | --- |
| S04 alone (restart, then kill the service's process) | 5 of 5 recover; the new session starts in 11 to 15 s | 5 of 5 recover; 10 to 15 s |
| S04 after S02 to S17 have run (as in CI) | **5 of 5 hung**: about 57 attempts in 7 minutes, no session | **4 of 5 hung**; the fifth recovered after 90 s |
| S05, `wsl --shutdown` | the session kept running, 3 of 3 (the script waited 62 s each time) | the same, 3 of 3 |
| S05, restart of WSLService | back in 18 s, then 120 s twice | back in 18 to 25 s, 3 of 3 |
| S12, a container holding 5 GiB in a 4 GiB session | held 5120 MiB and was not stopped, 2 of 2; the session survived | the same, 2 of 2 |
| S25, ending the second session | did not return within 60 s once in 3 | did not return within 60 s twice in 3 |

- **The CI problems reproduce here.** The stuck session name after a kill (S04) is the strongest: it needs the checks before it to have used the session,
  and happened every time on 3.0.5. The two-minute block when WSLService restarts (S05; CI's COM activation delay) happened twice in three. The second
  session's end not returning (S25) happened once in three.
- **3.1.0 helps with the restart of WSLService (S05).** The two-minute block did not occur in three runs (one run on 3.1.0 skipped the restart because
  the spike's guard saw a session left by earlier hung runs in `sessions-left.json`, which survives a restart of Windows; the runs counted above started
  with that file moved aside).
- **3.1.0 does not fix the stuck session after a kill (S04), the session end that does not return (S25), `wsl --shutdown` leaving the session
  running, or a container taking more memory than the session has.** Three repetitions or five are too few to say that the S25 rate rose.
- The S04 runs that hang leave the old session's `vmwp.exe` alive and WSLService unable to stop; a restart of Windows frees it, as on 3.0.5.
- **A soak on 3.1.0 ran 4.8 hours before it was stopped for other lab work (S24).** 291 samples, one a minute, with no S04: none went unanswered, the
  session stayed at generation 1 with both containers running, the VM's memory stayed between 634 and 720 MB, and the clock difference between the
  containers and the host stayed between -348 and -153 ms. A 24-hour soak was planned and has not been done.

## What this means for the host service (from the lab)

What the host service has to deal with on Windows Server 2025, from the lab's runs on wslc 3.0.5 and 3.1.0. These are findings; the tasks they touch are
named at the end of "What the lab found (domain)".

- **A killed service process can leave its session stuck until Windows restarts.** After the process is killed in a session that has been in use, the
  new process is refused the session name (`0x800700B7`) and retries without end: about 57 attempts in 7 minutes, then the same until someone stops
  it. The old session's `vmwp.exe` stays alive, and WSLService can stay in `StopPending` when asked to stop. Waiting did not free the name, and
  restarting WSLService did not, because it did not stop. A restart of Windows freed it. Other remedies (ending `vmwp.exe`, stopping WSLService by
  force) were not tried. CTRHOST-2's plan to wait for the name and then restart WSLService does not recover this case. On wslc 3.0.5 the case came up
  in 5 of 5 runs after the checks S02 to S17, and in 4 of 5 on 3.1.0.
- **WSL is installed from its MSI on Windows Server 2025.** On a fresh Server 2025 `wsl.exe` is a stub, and `wsl.exe --install --no-distribution` answers
  "The Windows Subsystem for Linux is not installed." Both Windows features, `Microsoft-Windows-Subsystem-Linux` and `VirtualMachinePlatform`, are
  off until something enables them, and WSL itself comes from the MSI of github.com/microsoft/WSL (`wsl.3.0.5.0.x64.msi`, 368 MB; `wsl.3.1.0.0.x64.msi`
  installs over 3.0.5 and needs a restart). `winget` fails to open its package index on this build (`0x8a15000f`). The host service's install has to do
  these steps itself.
- **The ports wslc publishes are reachable from the host's loopback only,** and a `netsh interface portproxy` rule on one of them stops the service's
  session from starting (`0x8007271D`, a failed attempt leaves a `wslcsession` process each time). Other machines reach a service through the front.
- **A container reaches the host through the session's host name (`spike-host`), not through the host's own name.** Services of the suite that run on the
  same machine as the host service (SQL Server for the state, a Gateway's data source) are reached through that name, or have to be on another machine.
- **A host folder is slow for small files.** 500 files of 1 KiB took 1411 ms to write and 542 ms to read in a mounted host folder, against 115 ms and
  8 ms on a volume (S08); every file shows as owner root with mode 777, and Windows sees what the container writes as owned by the service's account.
- **The Negotiate endpoint's `NullReferenceException`.** ASP.NET Core's Negotiate handler throws in `LdapAdapter.RetrieveClaimsAsync` when the LDAP lookup
  of the person's groups fails or finds nothing to read, and answers 500 with no body. The owner reports it as a known problem of recent ASP.NET Core
  releases that needs a custom shim in the suite's own code or a patch from Microsoft. In the lab it showed under wslc and, for the service account's
  own sign-in, under Docker. Reading LDAP from the domain's name instead of a domain controller's name is the lab's untested explanation of the wslc case.
- **Repeating a check.** `testenv/windows-domain/spike-tools/` has the scripts that repeat a check with a restart of `srv1` between runs (the lab's
  README, "Repeat a check"). S04 hangs only after the checks that use the session have run, so it has to be repeated with them.

## What the results decide

- The choice between a volume and a host folder per run (CTRSANDBOX-2).
- Whether the front carries the Gateway's Flight SQL, or Flight SQL is published directly (CTRHOST-8).
- Whether the session must be restarted or recreated by the host service after a WSL update, and how the host service learns of it (CTRHOST-2).
- How much memory the session needs for the four services and the runs, and whether a container's memory has to be watched by the host service.
- Kerberos and Windows sign-in on Linux (KERBEROS-2, KERBEROS-3, KERBEROS-5).
- The host API's transport, and how the host carries a run's channel and its files (CTRHOST-3, CTRSANDBOX-1, CTRSANDBOX-2).

The session that receives `results.zip` writes the results into [DIRECTION.md](DIRECTION.md) and changes the tasks they decide.

## Code worth keeping

- The front (HTTP.sys, Negotiate, the reverse proxy, the signed header) is the start of CTRHOST-8.
- The session, volume and container code is the start of CTRHOST-2, beside `DbDataKit.Sandbox.Wslc`.
- The probe's Kerberos and Negotiate code is the start of KERBEROS-3 and KERBEROS-5; its keytab writer (AES keys from a password, MIT's keytab
  format, checked against RFC 3961 and 3962 and MIT's ktutil in `DbDataKit.Containers.Spike.Tests`) is the start of KERBEROS-2.
- The Dockerfiles are the start of CTRIMAGE-2.
- The host channel (S25) is the start of CTRHOST-3 and CTRSANDBOX-1: the relay in a service container
  (`spike-probe relay --socket`, which is `ContainerRelay` of `DbDataKit.Sandbox.Relay`), the host's side of it (`HostChannelCheck.StartRelayAsync`
  with `RelayChannel`, and `WslcHostContainers.StartProcessAsync` for wslc's process streams), and how the host joins a run's connection to a
  connection it opens into the Runner's container (`HostChannelCheck.RunAsync`). Two things the tasks have to change. First, `RelayChannel`
  numbers connections from 1 on both sides, so one channel carries connections opened from one end only. The spike starts a second relay in the
  Runner's container for the connections the host carries in. Second, a connection that fails with an exception `RelayChannel` does not expect ends
  every connection of the channel, so the host's own connections must end with the end of the stream. The broker of a run's files
  (`tar` through processes in the run's container, a container that fills the package volume once) is the start of CTRSANDBOX-1 and CTRSANDBOX-2.
