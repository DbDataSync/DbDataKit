# CTRIMAGE: the images of the four services

## Goal

The console, the Workspace, the Runner and the Gateway run from images built on one Linux base image, one image per service with its own user and
entry point, with configuration on a host folder and data on a volume per service, state on SQL Server or PostgreSQL, and the old install paths gone.
Before any of it is built, a spike proves the parts the design rests on, on Windows with wslc and in a test domain. The overall design is the plan
[CONTAINERS](plans/CONTAINERS.md) and its [direction](plans/CONTAINERS/DIRECTION.md).

## What exists today

- Docker Compose quickstart (`dist/compose`) with one image per service for the console and the Gateway.
- The sandbox runtime image and wslc support (`DbDataKit.Sandbox.Wslc`), with the probe `Shared/tests/DbDataKit.Sandbox.WslcProbe` (a session from a
  service, under a local and a virtual account, and the policy check), run in CI by `sandbox-wslc.yml` on Windows Server 2025.
- State engines: SQLite, SQL Server and PostgreSQL (`DbDataKit.State*`, about 90 files touch SQLite).
- Installs: MSI (`dist/msi.py`, `dist-msi-ci.yml`), `install.sh`, `install.ps1 -InstallService`, Scoop; Windows and systemd hosting per service.
- The development instance runs the four services as processes (`scripts/dev-instance.sh`), with SQLite state.

## Tasks

| Task | What | Depends on | Size | Done when |
| --- | --- | --- | --- | --- |
| CTRIMAGE-1 | The proving spike ([SPIKE.md](plans/CONTAINERS/SPIKE.md)): a spike package the owner runs on a domain-joined Windows Server with wslc and in a test domain, which runs every check of the spike in order and writes its results to one folder to send back: wslc under a service at boot, volumes owned by a service's user and a volume per run, the per-service images' users, containers' profile and memory, host loopback, the Windows front (HTTP.sys with Windows sign-in, client addresses and a forwarded request with a signed header, HTTP/2 and gRPC through it), and Kerberos inside a container (a keytab made from a password, SQL Server, PostgreSQL, HTTP and LDAP sign-in, and accepting a ticket for an SPN). The spike package's checks that need no domain also run in a job of `sandbox-wslc.yml`. The results go into the plan's direction file. Code worth keeping is named in the results, to be adapted by the tasks that need it | none | L | the CI job runs the spike package's checks that need no domain and passes; the owner's run in a test domain is recorded in the direction file with its results file |
| CTRIMAGE-2 | The images: a base image with every file of the four services and every native part they need (DuckDB, the Build library, Bun, Linux ODBC drivers, krb5, the knowledge module's embedding model, and Chromium and fonts if PAGEFORMAT-12 needs them in the Gateway or the Runner); one image per service built on it, each with its own unprivileged `USER` and entry point; a minimal runtime image for sandboxed runs with its own user and none of the services' programs. A CI check finds no setuid or setgid file in any image. The licence of each native part is checked and shipped in the image, as Bun's is. It replaces the per-service images and the planned images for the Runner and the Workspace | none | M | CI builds the images and the setuid check passes; `dist/compose/check.sh` starts the four service images, each running as its own user ID, and they join the console |
| CTRIMAGE-3 | Configuration and backups on a host folder; state files, git workspaces, packages, caches and the service's sockets on a volume per service; every path comes from configuration, so no service code depends on running in a container; each service's local admin channel is a socket inside its own container that no other container mounts. The development docs say Windows development runs in WSL with the checkout in the distro's file system | CTRIMAGE-2 | M | the image test starts each service with its host folder and volume, and checks that no container sees another's volume or admin channel; `scripts/dev-instance.sh start` still runs the four services as processes |
| CTRIMAGE-4 | SQLite removed as an engine of the suite's state library (`DbDataKit.State*`): SQL Server and PostgreSQL only. Sync's own run state (`DbDataSync.State`, which SAMPLEDATA-4 runs in a temporary folder) is not part of it and stays as it is; the development instance uses the cloud session's installed PostgreSQL (or a `testenv` container) and the quickstart a PostgreSQL container; a configuration that names SQLite fails at start, naming the setting | CLOUDDEV-8 | M | the State suites pass with the SQLite engine gone, and a test starts a service with `engine: sqlite` and checks the message |
| CTRIMAGE-5 | The old install paths removed: the MSI and its jobs, the per-service installs and the per-service Windows and systemd hosting of the four services, and the Windows CI runs of their suites. The code the direction lists under "Kept through the removals" stays, with its tests and the Windows CI jobs that run them (the Gateway's 32-bit worker, the SSAS executor and the `semantic-ssas` job), so the ODBC proxy (ODBCPROXY-4, ODBCPROXY-5) takes them over later and nothing is lost for good: 32-bit ODBC sources and SSAS have no path from the containers until then (owner, 2026-12-06: a gap in features is fine, losing one is not). It lists the tasks and documents it voids and updates them | CTRHOST-1, CTRHOST-8, KERBEROS-3 | M | CI passes with those jobs gone, `scripts/checks.py` passes, and the kept code's tests still run |
| CTRIMAGE-6 | The programs renamed: the console's `dbdatakit` becomes `dbdatakit-console`, so the host service can take `dbdatakit`; `dbdatagateway`, `dbdatarunner` and `dbdataworkspace` become `dbdatakit-gateway`, `dbdatakit-runner` and `dbdatakit-workspace`. The release notes list the new names | CTRIMAGE-2 | M | the images start each service under its new name, and `scripts/checks.py` passes with no old program name left in the docs and scripts |
| CTRIMAGE-7 | The test-domain lab, on a Linux machine with KVM (the owner's Ubuntu 26.04): Packer builds a generalized Windows Server 2025 image (evaluation ISO, unattended install, virtio drivers, WinRM); a script makes a libvirt network and the VMs from it (`dc1`, the domain controller and DNS, which is also the spike's second machine; `srv1`, a domain member with WSL and wslc, SQL Server Developer and IIS with Windows sign-in); an Ansible playbook over WinRM promotes the domain, joins the member, makes the spike's service account with AES and its SPN, and installs what each VM needs; both VMs are snapshotted once built, so a run starts clean. It lives under `testenv/windows-domain/`, written so CI runners can be built from the same parts later (the CI subject's open design "Self-hosted runners from the test-domain lab"): the Packer template and the VM script take the VM's role and count as settings, and the playbook is split into roles (domain controller, domain member, WSL, SQL Server, IIS) that a runner's build can reuse | none | M | checked by hand, since no CI runner can run nested virtualization: the owner builds the lab from the README's steps on the Ubuntu machine, `spike.ps1 check` passes on `srv1`, and the steps and the result are in the README |

## Open designs

## Needs from other subjects

- CTRHOST-1: the host service starts the images on Linux, so the install tests use it.
- CLOUDDEV-8: the development instance on PostgreSQL, before CTRIMAGE-4.
- PAGEFORMAT-12: whether the export component's Chromium and fonts go in the base image, in place of its release zips, `-export` image and Windows
  leg.

## Proposed decisions

## Shared areas touched

- `dist/`, `testenv/`, `scripts/dev-instance.sh`, `DbDataKit.State*`, `DbDataKit.Hosting*`, `.github/workflows/`, `Shared/tests/DbDataKit.Sandbox.WslcProbe`.
