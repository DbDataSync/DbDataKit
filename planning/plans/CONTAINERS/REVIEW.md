# CONTAINERS: review of the direction

Three reads of the plan [CONTAINERS](../CONTAINERS.md) and its [direction](DIRECTION.md), made on 2026-12-06, with the owner's answers of the same
day folded in:

- **A comparison with the current plans and direction** (the planning session): what the plan replaces, what it conflicts with, what it leaves out.
- **A security and isolation review**, made independently from the plan's files, the security docs and the code, without the session's conclusions.
- **Research on wslc as the production base on Windows**, made independently with web sources and the repository's own wslc code and CI.

Each finding below is marked **settled** (the owner answered it), **change** (a change to a task or to the direction, to be written into the
subjects once the owner agrees) or **open** (a question still to answer). The changes were applied to the subjects later the same day, with the
owner's second set of answers (Windows sign-in kept, through an HTTP.sys front on Windows; SMB and ODBC writes reduced; certificates an open
design); [PHASES.md](PHASES.md) lists what changed.

## Summary

- The direction holds up in all three reads: one image and one host program replace the MSI, the per-service installs and hosting, the Windows CI legs
  of the suites and the sandbox relay, which is the reduction in development, test and deployment complexity the owner wants.
- The security weak point is that today's separation between services rests on operating-system accounts (a virtual account per service on
  Windows, a system user per service on Linux) and keys protected per account. One image with one user, one master key and shared volumes would
  lose that. The owner's answer (service images built from one base, each with its own user and entry point) and a key per service restore it.
- Windows under wslc: the owner's own findings settle support, host networking and DNS. What is still to be checked is listed under
  [CTRIMAGE-1](#checks-for-ctrimage-1); the biggest items are runs sharing a volume (wslc has no volume subpaths), a session that lives for weeks
  under a service, and the lack of per-container memory limits.
- The plan touches subjects it does not list (CERTIFICATES, more of SANDBOX, CONNECTIONS, APPHOSTING, the dev path); they are listed under
  [Overlaps](#overlaps-with-other-subjects) for rewriting when the plan is accepted.

## The owner's answers (2026-12-06)

- **Freezing overlapping work:** not needed. If the plan is accepted, overlapping or superseded plans are deleted or rewritten then. The owner sets
  the priorities.
- **Goals:** less complexity to develop, test and deploy; more security and consistency.
- **wslc support:** the mode the suite will use is supported in production (the owner's research).
- **Separating services:** build one image with every file, and use it as the base of one image per service, each with its own user and entry point.
- **Certificates:** hit hard by the plan; stays low priority, and CERTIFICATES becomes an open design with its concepts and notes and no tasks.
- **Report-server catalogs:** NTLM from a Linux container is resolved if it becomes a problem; it is not expected to.
- **The development path:** most work is done in Claude cloud environments, which have PostgreSQL installed; starting it automatically is work on
  another, unmerged branch. Removing SQLite does not slow that path.
- **Keys:** whatever gives a good security result.
- **Host networking (CTRIMAGE-1):** works; containers reach the host by a specific host name; the usual port options are available, with Windows
  firewall rules made by hand. DNS resolves through the Windows host by default and reaches resources normally. All external traffic goes through the
  user-space network stack (Consommé), whose performance limits should be fine for these cases.
- **ODBC targets:** the suite may step back from Sync targets through Windows-only ODBC drivers; the proxy stays read-only.
- **Upgrades on SQL Server:** a database snapshot could replace a backup before an upgrade.
- **The order of deletions:** does not matter, as long as nothing needed later is deleted. Version control keeps the history, and carrying fewer
  paths and tests through a short transition is reasonable.

## Answers to the owner's questions

### Can the keytab made from a service account's password also serve Windows sign-in and LDAP?

Yes. KERBEROS-2 derives the account's AES keys from its password. The same keys can accept people's Kerberos tickets and sign in to LDAP:

- **Windows sign-in (Negotiate) for people**, at the console and the Gateway. A ticket a browser gets for `HTTP/<host name>` is encrypted with the
  key of the account that holds that SPN. When the SPN is registered on the service account (`setspn -S HTTP/gateway.example.com <account>`, done
  once by a domain administrator), the keytab only needs an entry under that principal name with the same keys and key version. On Linux, .NET
  accepts the ticket from the keytab (`KRB5_KTNAME`).
- **LDAP queries** sign in with a GSSAPI (Kerberos) bind using a ticket from the keytab.
- **Groups.** Today's Windows sign-in maps roles from group SIDs. On Linux, .NET does not expose the groups in the ticket, so they are read from
  LDAP (`tokenGroups`) with that bind. ASP.NET Core's Negotiate handler offers this on Linux.

What it adds to KERBEROS:

- an SPN entry per host name in the keytab;
- the account's `msDS-SupportedEncryptionTypes` allowing AES. Otherwise the domain may issue RC4 tickets, which an AES-only keytab cannot read.

What it does not give:

- NTLM. A browser that cannot get a Kerberos ticket (off the domain, or an address that is not in the intranet zone) fails where it falls back to
  NTLM today.
- Kerberos delegation for BI tools (constrained delegation, S4U), which stays later work, although MIT Kerberos supports it from a keytab.

This is a natural task for KERBEROS after KERBEROS-2. It replaces the Windows-only sign-in path and APPHOSTING-8's "Windows on Linux with a keytab".

### Is container security so weak that the shared VM on Windows must be refused?

No. A container with every capability dropped, an unprivileged user, no network and only its own folder is the boundary most of the industry uses,
and the suite uses it on Linux today. An escape needs a kernel bug or a privilege the suite does not give.

What the plan changes on Windows is the blast radius, not the strength of the boundary:

- Today an escape from a run lands in a VM that holds only runs.
- Under the plan it lands in the VM that also holds the services, with their keys in memory.

wslc also sets fewer options than Docker does: it cannot set a container's user or a read-only root, and it sets no `no-new-privileges`.

A proportionate stance:

- Accept the shared VM for the first release.
- Contain the radius with the measures below: a key per service, a run image with its own user, per-run folders, and no keytab or ticket cache in
  a run.
- Keep a second wslc session for runs as later hardening.
- Record this in the CTRSANDBOX subject as a proposed decision, so the trade-off is written down rather than implied.

CTRIMAGE-1 should also record which seccomp or AppArmor profile wslc applies to a container. The research did not find it documented.

## Fit with the current direction

The plan fits:

- **INSTALLER's goals** (start one way, fail in words) at a much lower cost. The per-service folder ownership, the ACL checks on Windows folders and
  the clean-break rows for Windows registrations mostly stop mattering.
- **SANDBOX.** The launcher becomes part of the host service, and the relay for runs goes.
- **Enforcement of outbound rules.** Network rules per container help SANDBOX's open design "Outbound rules applied by the operating system",
  TRUSTZONES-17 (outbound lists for the console and the Gateway) and WORKSPACEISOLATION's allow-list.
- **CI.** Dropping the Windows runs of the suites and the MSI jobs is a large saving for CIFLOW.
- **CLI's goal** of fewer programs for a person to run. It settles CLI's open design "One program for every service, or one per service" the other
  way: one program per service, and `dbdatakit` is the host service.

`docs/architecture.md` changes in several places. The waiting text CODECLEANUP-12 copies should cover each of these:

- "each service has its own … keys";
- "SQLite by default";
- the 32-bit ODBC worker as an allowed separate process;
- the Runner going through the Gateway for a driver only the Gateway has;
- the identity home on its own (`dbdatakit identity run`) under a program name the host service now takes.

## Security and isolation

How it is today, as verified in the code and docs:

- **Linux.** Each service has its own system user, a 0700 data folder and a hardened unit (`ProtectSystem=strict`, `NoNewPrivileges`). Each
  secret-store key is a 0600 file owned by that user.
- **Windows.** Each service runs as `NT SERVICE\<name>`, and its key is protected with DPAPI and an access list for that account.
- **The sandbox launcher** is root-equivalent and kept small. It tells callers apart by the peer user ID of its Unix socket (`SO_PEERCRED`), or by the
  pipe's access list and the caller's SID on Windows.
- **Runs** have user ID 65534, no network and only their own folder. On Windows the WSL VM holds only runs; the services run outside it.

The findings, most serious first:

1. **The per-service secret boundary collapses** with one master key, one user ID and a shared volume. **Change.**
   - The plan hands one master key to every container (DIRECTION, "Security") and makes the volume's directories for "the image user's UID".
   - A compromised Gateway would then hold the key that opens the Runner's DDL logins and the console's signing and group keys, given only the files.
   - CTRHOST-3: the host derives a key for each service from the master key and hands each container only its own, never in an environment variable.
     A test checks that the Gateway's container cannot open the Runner's store. Say how the master key is backed up and rotated.
   - CTRIMAGE-3: one volume per service, with a test.
   - With the owner's service images, each with its own user, file ownership also separates the services again.
2. **The host API has no way to tell its callers apart.** **Settled in part; change.**
   - Today's launcher identifies callers by user ID, and wslc runs a container as its image's user.
   - The owner's service images, each with its own user, give each service its own user ID again, on both platforms.
   - Two things remain for CTRHOST-5:
     - Give each container its own endpoint (a socket mounted only into that container), so the endpoint also names the caller.
     - Write a matrix of who may call what: every service may ask for its own key; only the Runner and the Workspace may ask for runs; no container may
       start, stop, upgrade or read the logs of another. A test checks that the Gateway's container is refused a run.
   - CTRIMAGE-3: each service's local admin channel (which trusts whoever the operating system lets connect, as an administrator) stays private to its
     container, with a test.
   - DIRECTION: say what authenticates services that talk over Unix sockets. Today it is HTTPS with pinned certificates and signed tokens.
3. **Runs share a volume, a user ID and an image with the services.** **Change.**
   - Today a run sees only its own folder.
   - SANDBOX chose not to use Docker's named volumes with a subpath (`planning/SANDBOX.md`, "The sandbox"), and CTRSANDBOX-2's shared run volume
     reverses that without saying so. wslc has no volume subpaths at all: a named volume is a whole virtual disk.
   - CTRSANDBOX-2: give each run its own volume (measure the cost of creating one on wslc), or keep run folders as host folders. Restate the
     launcher's rules for sealing shared folders for whichever is chosen. A test checks that run A sees neither run B nor any service's socket.
   - CTRIMAGE-2: runs use a minimal runtime image of their own, with its own user and none of the services' programs, krb5, git or Bun. A CI check
     finds no setuid or setgid file in any image; krb5 packages often ship `ksu`.
   - CTRSANDBOX-1: the Workspace is a caller of the launcher too (its app builds), not only the Runner.
4. **On Windows, an escape from a run reaches every service.** **Change:** a proposed decision in CTRSANDBOX, as described in
   [the answer above](#is-container-security-so-weak-that-the-shared-vm-on-windows-must-be-refused).
5. **The host service's authority grows.** **Change.**
   - It adds image pulls, backups of every state, the master key, state containers and forwarding other commands to the console.
   - If the console could name the image digest, a compromised console would become root on the host, with every key.
   - CTRHOST-4: the host checks the release's metadata and digest itself; the console may only ask for a release.
   - CTRHOST-5: the console's answers are data, never commands the host runs. Say who may run the host's command line.
   - CTRHOST-1: a state container the host starts gets a login per service (`docs/state-logins.md`).
6. **The hardening of service containers is unspecified.** **Change.**
   - CTRHOST-1 and CTRHOST-2 should give fixed container options, with tests: every capability dropped, a read-only root and `no-new-privileges`
     where the platform allows them, no platform socket, and only the container's own mounts.
   - The host checks the access list of each host folder before it mounts it, and the posture page shows the result. A service inside the container
     cannot judge Windows access lists.
   - The host service runs under a virtual account, not LocalSystem.
   - Only the pairs that call each other in `docs/architecture.md` ("Who calls whom") share a container network.
7. **The ODBC proxy.** **Settled in part; change.**
   - Settled: read-only, with no Sync targets through it.
   - Today the worker is a child process of the Gateway on loopback, guarded by a secret per launch. The proxy becomes a long-lived listener that
     holds every source's login.
   - ODBCPROXY-1:
     - TLS with a pinned certificate.
     - Callers hold a credential per group and per source, which the console signs but cannot use itself; the console holds no login to an external
       system.
     - Read-only enforced by refusing anything but one parsed `SELECT` and by ODBC's read-only access mode, with the source's login as the real
       boundary. A parser alone misses `{call}`, `SELECT INTO` and batches.
   - ODBCPROXY-3 and ODBCPROXY-4: logins are kept in the proxy's own secret store, each read is audited with the calling service and the run or
     person, and the proxy appears in the Runner's outbound list.
   - Reaching the proxy from a container uses wslc's host loopback setting, which makes every listener on the host's loopback reachable from bridged
     containers. CTRIMAGE-1 records what that exposes.
8. **The Kerberos keytab.** **Change.**
   - KERBEROS-2: name the store that holds the keytab (the Runner's or the Gateway's, never the console's or the Workspace's). Write its audit,
     which DIRECTION promises but no task builds. Write the keytab only to memory-backed storage (tmpfs). Give it an expiry (TRUSTZONES-12).
   - KERBEROS-3: the Runner runs `kinit` and gives a task only a ticket cache. A test checks that a sandboxed run gets no keytab, no ticket cache
     and no `KRB5*` variable.

**A problem that exists today, outside this plan:** on Linux all four service users share the primary group `dbdatakit` (`dist/install.sh`). Run
folders are group-writable (mode 2770), so they do not separate the Runner from the Workspace the way `docs/sandbox.md` says. Service images with
their own users would remove it.

Kept or strengthened by the plan:

- **Kept:** runs with no network and no capabilities, hosted connections, joins by token.
- **Strengthened:** the relay is removed, images are pinned by digest, the keytab is AES-only, and services on Windows gain container namespaces.

## wslc as the base on Windows

### What the research found

- **What it is:** the `wslc.exe` command line and the `Microsoft.WSL.Containers` API, shipped inside WSL. Preview came on 29 June 2026 (WSL 2.9.3)
  and general availability on 29 September 2026 (WSL 3.0.1). The latest release is 3.0.5, the version the repository pins.
- **Support:** the WSL FAQ (updated 30 July 2026) recommends the container API "to build production apps that use Linux runtimes". The owner's
  research confirms the mode the suite will use is supported in production.
  - `docs/sandbox.md` ("Windows (wslc)") and `planning/SANDBOX.md` still say Microsoft supports wslc for development workloads only. **Change:**
    correct them.
  - No lifecycle or servicing policy was found, and the 3.0.x releases still fix crashes and a deadlock. **Change:** say how the suite pins and
    stages WSL versions.
- **Editions:** a Microsoft maintainer wrote that wslc is supported on Windows Server 2022. WSL's nightly tests and the repository's CI run on Windows
  Server 2025.
- **Running as a service:** the repository's CI starts a session from a service, in session 0, under a local account and under a virtual account.
  Unchecked so far:
  - an automatic start after a reboot with nobody signed in;
  - what a WSL update, a restart of `WSLService` or `wsl --shutdown` does to a running session;
  - whether containers survive a restart of the host service itself. If they do not, every upgrade of the host service stops the four services.
- **Networking:** the owner's findings settle host networking, the host name for the host, port publishing with Windows firewall rules made by hand,
  DNS through the Windows host, and Consommé's performance. Still to measure:
  - the client address the console and the Gateway see. One report shows the bridge's gateway in its place. That matters for the audit and for any
    rate limit by address.
  - Flight SQL throughput from another machine.
- **Container limits** (from the 3.0.5 API header and wsl.dev):
  - no user, read-only root, memory, CPU or process limit for a container; a Microsoft engineer called this "a by-design limitation due to some
    security concerns";
  - no restart policy in the API (the command line gained one in 3.0.5);
  - all containers share the session's memory and CPUs.
- **Volumes:**
  - The API has no `CopyTo`, which DIRECTION, CTRIMAGE-1 and CTRHOST-2 rely on. `WslcCreateSessionVhdVolume` creates an ext4 volume owned by a
    chosen user and group (`VhdOwner`), which meets the same need. **Change:** replace `CopyTo` in all three.
  - No volume subpaths (see security finding 3).
- **Host loopback** (`WslcSetSessionSettingsHostLoopback`, WSL 3.0.5 and later) is what lets a container reach a service on the Windows host, such
  as the ODBC proxy. It failed on the first run of a session in a report closed in November 2026 with no fix version given. DIRECTION does not
  mention it.
- **Measured start times** (the repository's CI): 3.2 to 4.4 seconds for the VM, 0.4 to 1.5 seconds for each container.

### Alternatives, if wslc falls short

| Option | Fit |
| --- | --- |
| A Hyper-V Linux VM the host service manages, with Docker inside | The best fallback: user, limits, restart policies, subpaths and real client addresses; the suite ships and patches a VM image; needs the Hyper-V role |
| Docker Desktop | Not offered for Windows Server; per-user; paid licensing for larger companies (not re-checked) |
| Docker Engine on Windows Server | Windows containers only, so not our Linux image |
| Docker or Podman in a WSL distribution | No production support; per-user; started at each sign-in |
| Windows containers | Drops "the same Linux on both platforms" |
| Native Windows services | What ships today |

### Checks for CTRIMAGE-1

CTRIMAGE-1 checks the session folder and its account, volume ownership, a host folder, and sockets and networking between two containers. The
reviews add:

1. **Boot and restarts.** The host service set to start automatically, the machine restarted with nobody signed in. Then `wsl --shutdown`, a WSL
   update and a restart of `WSLService`: the session's end is seen and the session comes back.
2. **A restart of the host service.** Whether the containers survive it, and that a session holding only long-running containers is never idled out.
3. **A port from another machine.** The source address the container sees, and the throughput of a Flight SQL transfer.
4. **Kerberos inside wslc.** KERBEROS-1 repeated inside a wslc container on a domain-joined host, not only on Linux. This covers AD service
   records over DNS, and ports 88, 445 and 1433.
5. **Host loopback.** On a session's first start, and what else on the host's loopback a service container can reach.
6. **Volumes.** `WslcCreateSessionVhdVolume` with an owner, and that the data survives a session restart.
7. **Run isolation without subpaths.** The time to create and remove a volume for each run.
8. **Memory.** One container exhausting the session's memory: which container is stopped, and whether the memory returns to Windows.
9. **Container profile.** Which seccomp or AppArmor profile wslc applies.
10. **A soak.** Several days running.

Done when: these run in a job of `sandbox-wslc.yml` where CI can run them (boot, another machine and a domain cannot), and the rest is run by hand
with its result written into DIRECTION.

## Upgrades with a database snapshot

**Open.** A SQL Server database snapshot is a fast way back before an upgrade migrates the state: `CREATE DATABASE … AS SNAPSHOT OF`, then
`RESTORE DATABASE … FROM DATABASE_SNAPSHOT` to go back. Its limits for CTRHOST-4:

- **It covers a whole database.** When several services or groups keep their state as schemas of one database (`docs/state-logins.md`), going
  back rolls them all back. A snapshot is therefore safe only with a database per service, or with every service of that database upgraded together.
- **One snapshot per database** must exist when reverting.
- **Permissions.** It needs `CREATE DATABASE` on the server, and the snapshot's files sit on the same server.
- **The backup chain.** Reverting breaks the log backup chain, so a full backup is needed afterwards. A snapshot is not a backup against losing
  the disk.
- **PostgreSQL** has no equivalent; there a dump of the service's schemas, or a copy of the database (`CREATE DATABASE … TEMPLATE`), does the
  job.

CTRHOST-4 should use the snapshot where it applies and BACKUPRESTORE's backup set otherwise, rather than a third mechanism.

## Overlaps with other subjects

What the plan replaces or changes, to be deleted or rewritten when the plan is accepted:

- **INSTALLER:**
  - Replaced: INSTALLER-17 (Scoop), 19 (the clean-break rows for Windows registrations), 21 (state settings from MSI properties) and 22 (the
    Runner's MSI and Windows service). INSTALLER-26 becomes CTRIMAGE-2. INSTALLER-20 loses its "still install … from their own MSI". INSTALLER-28
    becomes upgrades by image.
  - Kept in some form: INSTALLER-7 (admin commands through the running service), INSTALLER-18 (Compose), INSTALLER-20 (deleting pairing by code)
    and INSTALLER-38.
- **SANDBOX:**
  - SANDBOX-23 becomes the one image.
  - SANDBOX-14 (how the launcher is installed) is replaced by the host service.
  - SANDBOX-29 is the same work as CTRSANDBOX-3 (gVisor with `--host-uds=open`).
  - SANDBOX-13 (removing a shared folder) and SANDBOX-30 (the time limit) move to the host service.
  - The decision against volumes with a subpath is reopened by CTRSANDBOX-2.
- **CERTIFICATES:** the AD CS enroller runs on a domain-joined Windows host for its own endpoint, which a Linux container is not. The owner's
  answer makes it an open design with no tasks. The Windows host service is a natural place to enroll, since it is domain-joined and can make the
  DCOM calls.
- **CONNECTIONS:**
  - The `smb` connection kind exists (`Shared/src/DbDataKit.Connections.Files/Smb.cs`), reaching a share by its UNC path as the Windows account.
    KERBEROS states "there is no SMB client". **Change:** KERBEROS-4 keeps the kind, its format and its failure classes (`SmbFailures`), and
    replaces the implementation with `libsmbclient`.
  - CONNECTIONS-3 (SMB proven on a Windows domain host) is voided.
- **APPHOSTING-8:** its Windows sign-in checks become the KERBEROS task above.
- **CLI:** its open design "One program for every service, or one per service" is settled by CTRIMAGE-6.
- **The state library:** SQLite goes (CTRIMAGE-4). `docs/cloud-dev.md` and `scripts/dev-instance.sh` move to PostgreSQL, with the branch that
  starts it in cloud sessions.
- **BACKUPRESTORE:** its backup set should include the volumes (git workspaces, packages) as well as the state, and CTRHOST-4 uses it.
- **CI:** the Windows runs of the suites, the MSI jobs and the SQLite engine runs go. Windows CI stays for the host service, the proxy and wslc.
- **`docs/ui-editors.md`:** CTRHOST adds the host service's own settings (which services a machine runs, the image digest), which need a row.
- **Licences:** an image published with the native parts (Microsoft's ODBC driver 18, any Oracle client, krb5, libsmbclient) needs each licence
  checked and shipped, as SANDBOX-32 does for Bun. CTRIMAGE-2 should say so.

### Code to keep through the deletions

The owner allows any order of deletion as long as nothing needed later is deleted. These are needed later:

- **The shared service code:** Windows service and systemd registration, `ServiceProvisioner`, the event-log source. The host service and the proxy
  use it.
- **DPAPI key protection** (`DbDataKit.Secrets.Windows`), for the master key.
- **The access-list code** of the startup library, for the host service's folders and the proxy.
- **The Gateway's 32-bit worker** (`DbDataGateway.Worker`): it becomes the proxy.
- **The AD CS enroller** (`DbDataKit.Hosting.Certificates.Windows`), for the certificates open design.
- **The sandbox launcher's request checks** (`SandboxRequestCheck`), unchanged inside the host service.
- **The Windows sign-in code** (`WindowsSignIn`, the Gateway's Negotiate path), until the keytab path replaces it.

## Sources

- Repository: `docs/architecture.md`, `docs/security.md`, `docs/sandbox.md`, `docs/install.md`, `docs/state-logins.md`, `planning/SANDBOX.md`,
  `planning/INSTALLER.md`, `planning/CERTIFICATES.md`, `planning/TRUSTZONES.md`, `planning/WORKSPACEISOLATION.md`, `planning/CLI.md`,
  `planning/BACKUPRESTORE.md`, `Shared/src/DbDataKit.Hosting.Local/README.md`, `Shared/src/DbDataKit.Secrets.Store/README.md`,
  `Shared/src/DbDataKit.Sandbox.Wslc`, `Shared/src/DbDataKit.Connections.Files/Smb.cs`, `dist/install.sh`, the wslc API header of
  `Microsoft.WSL.Containers` 3.0.5.
- [WSL containers generally available, Windows Developer Blog, 29 September 2026](https://blogs.windows.com/windowsdeveloper/2026/09/29/wsl-containers-now-generally-available/)
- [WSLC architecture deep dive, 29 September 2026](https://devblogs.microsoft.com/commandline/wslc-architecture-deep-dive/)
- [WSL FAQ, updated 30 July 2026](https://learn.microsoft.com/en-us/windows/wsl/faq)
- [WSL container overview](https://learn.microsoft.com/en-us/windows/wsl/wsl-container) and [settings](https://learn.microsoft.com/en-us/windows/wsl/wsl-container-settings)
- [Install WSL on Windows Server](https://learn.microsoft.com/en-us/windows/wsl/install-on-server)
- [WSL container API reference](https://wsl.dev/api-reference/), [WSL releases](https://github.com/microsoft/WSL/releases)
- microsoft/WSL issues [#41047](https://github.com/microsoft/WSL/issues/41047) (Server 2022), [#40954](https://github.com/microsoft/WSL/issues/40954)
  (gMSA), [#41691](https://github.com/microsoft/WSL/issues/41691) (0.0.0.0 relay), [#41554](https://github.com/microsoft/WSL/issues/41554) (client
  address), [#40965](https://github.com/microsoft/WSL/issues/40965) (throughput), [#40945](https://github.com/microsoft/WSL/issues/40945) (proxy
  variables), [#42011](https://github.com/microsoft/WSL/issues/42011) (host loopback), [#41545](https://github.com/microsoft/WSL/issues/41545)
  (container limits)
