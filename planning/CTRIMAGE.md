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
| CTRIMAGE-1 | The proving spike ([SPIKE.md](plans/CONTAINERS/SPIKE.md)), its run in a test domain: the spike package is built (`Shared/tests/DbDataKit.Containers.Spike`, its `package/README.md` has the owner's steps) and its checks that need no domain pass in the job `spike` of `sandbox-wslc.yml`, whose artifact `dbdatakit-spike` is the package; what CI found is in SPIKE.md. Left: the owner runs the package on a domain-joined Windows Server with a second machine (and optionally Linux), which runs S03, S16, S18, S24 for the first time and S19 to S21 against Active Directory, and a session writes the results into the direction file with `results.zip` and names the code worth keeping | none | S | the Kerberos checks S19 to S21 run in CI against testenv's Samba AD domain controller (the job `spike-images` of `sandbox-wslc.yml`) and pass; the owner's run in a test domain is recorded in the direction file with its results file |
| CTRIMAGE-2 | The images: a base image with every file of the four services and every native part they need (DuckDB, the Build library, Bun, Linux ODBC drivers, krb5, the knowledge module's embedding model, and Chromium and fonts if PAGEFORMAT-12 needs them in the Gateway or the Runner); one image per service built on it, each with its own unprivileged `USER` and entry point; a minimal runtime image for sandboxed runs with its own user and none of the services' programs. A CI check finds no setuid or setgid file in any image. The licence of each native part is checked and shipped in the image, as Bun's is. It replaces the per-service images and the planned images for the Runner and the Workspace | CTRIMAGE-1 | M | CI builds the images and the setuid check passes; `dist/compose/check.sh` starts the four service images, each running as its own user ID, and they join the console |
| CTRIMAGE-3 | Configuration and backups on a host folder; state files, git workspaces, packages, caches and the service's sockets on a volume per service; every path comes from configuration, so no service code depends on running in a container; each service's local admin channel is a socket inside its own container that no other container mounts. The development docs say Windows development runs in WSL with the checkout in the distro's file system | CTRIMAGE-2 | M | the image test starts each service with its host folder and volume, and checks that no container sees another's volume or admin channel; `scripts/dev-instance.sh start` still runs the four services as processes |
| CTRIMAGE-4 | SQLite removed as an engine of the suite's state library (`DbDataKit.State*`): SQL Server and PostgreSQL only. Sync's own run state (`DbDataSync.State`, which SAMPLEDATA-4 runs in a temporary folder) is not part of it and stays as it is; the development instance uses the cloud session's installed PostgreSQL (or a `testenv` container) and the quickstart a PostgreSQL container; a configuration that names SQLite fails at start, naming the setting | CLOUDDEV-8 | M | the State suites pass with the SQLite engine gone, and a test starts a service with `engine: sqlite` and checks the message |
| CTRIMAGE-5 | The old install paths removed: the MSI and its jobs, the per-service installs and the per-service Windows and systemd hosting of the four services, and the Windows CI runs of their suites. The code the direction lists under "Kept through the removals" stays. It lists the tasks and documents it voids and updates them | CTRHOST-1, CTRHOST-8, KERBEROS-3 | M | CI passes with those jobs gone, `scripts/checks.py` passes, and the kept code's tests still run |
| CTRIMAGE-6 | The programs renamed: the console's `dbdatakit` becomes `dbdatakit-console`, so the host service can take `dbdatakit`; `dbdatagateway`, `dbdatarunner` and `dbdataworkspace` become `dbdatakit-gateway`, `dbdatakit-runner` and `dbdatakit-workspace`. The release notes list the new names | CTRIMAGE-2 | M | the images start each service under its new name, and `scripts/checks.py` passes with no old program name left in the docs and scripts |
| CTRIMAGE-7 | The test-domain lab, on a Linux machine with KVM (the owner's Ubuntu 26.04): Packer builds a generalized Windows Server 2025 image (evaluation ISO, unattended install, virtio drivers, WinRM); a script makes a libvirt network and the VMs from it (`dc1`, the domain controller and DNS, which is also the spike's second machine; `srv1`, a domain member with WSL and wslc, SQL Server Developer and IIS with Windows sign-in); an Ansible playbook over WinRM promotes the domain, joins the member, makes the spike's service account with AES and its SPN, and installs what each VM needs; both VMs are snapshotted once built, so a run starts clean. It lives under `testenv/windows-domain/`, written so CI runners can be built from the same parts later (the CI subject's open design "Self-hosted runners from the test-domain lab"): the Packer template and the VM script take the VM's role and count as settings, and the playbook is split into roles (domain controller, domain member, WSL, SQL Server, IIS) that a runner's build can reuse | none | M | checked by hand, since no CI runner can run nested virtualization: the owner builds the lab from the README's steps on the Ubuntu machine, `spike.ps1 check` passes on `srv1`, and the steps and the result are in the README |

## Open designs

## Needs from other subjects

- CTRHOST-1: the host service starts the images on Linux, so the install tests use it.
- CLOUDDEV-8: the development instance on PostgreSQL, before CTRIMAGE-4.
- PAGEFORMAT-12: whether the export component's Chromium and fonts go in the base image, in place of its release zips, `-export` image and Windows
  leg.

## Proposed decisions

### CTRIMAGE-P5: the test domain controller is built from Ubuntu's Samba packages (default, awaiting the owner)

**Context.** testenv's profile `samba-ad` needs a Samba AD domain controller. Samba and the distributions publish no image of one; the images on
Docker Hub that run one are personal projects.

**Scenario.** The first `testenv/testenv.sh up samba-ad` builds `dbkit-test-samba-ad:4` from `ubuntu:24.04` with Ubuntu's own `samba-ad-dc`
packages, installed through `scripts/apt-install.sh` (CI's apt cache), and the container makes the realm `DBKIT.TEST` and its accounts at its first
start, in about half a minute. A cloud session where apt is refused inside Docker builds fills the saved packages with the machine's own apt first
(`testenv/samba-ad/fill-on-host.sh`).

**Options.**

1. As built (the default): Ubuntu's image and packages, built in CI with the apt cache.
2. A public image from Docker Hub that runs a Samba AD DC, pulled whole. Nothing to build, but the image is one person's project, and what it runs
   changes when they change it.

**Recommendation.** Option 1: everything in it comes from Ubuntu.

### CTRIMAGE-P6: PostgreSQL with GSSAPI is a container of its own beside the test domain (default, awaiting the owner)

**Context.** S20 signs in to PostgreSQL with the service account's ticket. testenv's `postgres` profile is the server every suite tests against.

**Scenario.** `testenv/samba-ad/postgres-gss.sh` starts a PostgreSQL 17, `pg.dbkit.test`, on the DC's network, with a keytab the DC exports for
`postgres/pg.dbkit.test` and a `pg_hba.conf` that lets `svc-dbdatakit` in with GSSAPI only. CI's spike job starts it after the DC.

**Options.**

1. As built (the default): a container of its own, started by a script beside the profile; the `postgres` profile is unchanged.
2. A testenv profile of its own (`samba-ad-postgres`), started with `up`. It would be listed with the other engines, for a server only Kerberos
   tests use.

**Recommendation.** Option 1, until a second user of it (KERBEROS-3) shows it should be a profile.

### CTRIMAGE-P7: a change to the test domain's files starts every suite's engine jobs (default, awaiting the owner)

**Context.** `scripts/affected.py` selects every suite's engine jobs for a change under `testenv/`, and the Sandbox wslc check for a change under
`testenv/samba-ad/`.

**Scenario.** A pull request that changes `testenv/samba-ad/start.sh` runs the engine jobs of every product, though none of them starts the test
domain, beside the spike's jobs that do.

**Options.**

1. As built (the default): `testenv/**` stays one rule.
2. `testenv/samba-ad/**` is taken out of the rule for `testenv/**`, so it selects only the Sandbox wslc check. A change to the rule is CI's work
   (`scripts/tests/test_affected.py` covers it).

**Recommendation.** Option 2 once KERBEROS-3 uses the profile too, as a task of CI.

## Shared areas touched

- `dist/`, `testenv/`, `scripts/dev-instance.sh`, `DbDataKit.State*`, `DbDataKit.Hosting*`, `.github/workflows/`, `Shared/tests/DbDataKit.Sandbox.WslcProbe`.
